module Auth

open System
open System.Security.Claims
open System.Threading.Tasks
open Microsoft.AspNetCore.Authentication
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.Authentication.Google
open Microsoft.AspNetCore.Authentication.OAuth
open Microsoft.AspNetCore.Authorization
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Http
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open Oxpecker
open Oxpecker.OpenApi
open Contracts
open FSharp.UMX // keep last: its % operator must shadow F# quotation splicing

// ============================================================================
// Domain Model (illegal states are unrepresentable)
// ============================================================================

type AuthError =
    | MissingPrincipal
    | MissingIdentity
    | MissingClaim of claimType: string
    | InvalidClaim of claimType: string * reason: string
    | EmailNotWhitelisted of email: string
    | OrganizationInactive

module AuthError =
    let code = function
        | MissingPrincipal -> "MISSING_PRINCIPAL"
        | MissingIdentity -> "MISSING_IDENTITY"
        | MissingClaim _ -> "MISSING_CLAIM"
        | InvalidClaim _ -> "INVALID_CLAIM"
        | EmailNotWhitelisted _ -> "EMAIL_NOT_WHITELISTED"
        | OrganizationInactive -> "ORGANIZATION_INACTIVE"

    let describe = function
        | MissingPrincipal -> "Authentication ticket did not contain a ClaimsPrincipal."
        | MissingIdentity -> "Authentication ticket did not contain a ClaimsIdentity."
        | MissingClaim claimType -> $"Missing required claim '{claimType}'."
        | InvalidClaim (claimType, reason) -> $"Invalid claim '{claimType}': {reason}"
        | EmailNotWhitelisted email -> $"Email '{email}' is not whitelisted in any active organization."
        | OrganizationInactive -> "The organization is inactive."

[<Measure>] type user
[<Measure>] type org
[<Measure>] type holder

type UserId = Guid<user>
type OrgId = Guid<org>
type HolderId = Guid<holder>

let tryParseId<[<Measure>] 'm> (raw: string) : Guid<'m> option =
    match Guid.TryParse(raw) with
    | true, guid -> Some %guid
    | false, _ -> None

let idToString (id: Guid<'m>) : string = (%id: Guid).ToString("D")

type GoogleSub = private GoogleSub of string

module GoogleSub =
    let create (raw: string) =
        if String.IsNullOrWhiteSpace raw then
            Error(InvalidClaim(ClaimTypes.NameIdentifier, "Subject cannot be empty."))
        else
            Ok(GoogleSub(raw.Trim()))

    let value (GoogleSub sub) = sub

type EmailAddress = private EmailAddress of string

module EmailAddress =
    let private isValidMailAddress (trimmed: string) (addr: System.Net.Mail.MailAddress | null) =
        match addr with
        | null -> false
        | a -> a.Address = trimmed && a.Host.Contains('.')

    let create (raw: string) =
        let trimmed = raw.Trim()
        match System.Net.Mail.MailAddress.TryCreate(trimmed) with
        | true, addr when isValidMailAddress trimmed addr ->
            Ok(EmailAddress(trimmed.ToLowerInvariant()))
        | _ ->
            Error(InvalidClaim(ClaimTypes.Email, "Value is not a valid email address."))

    let value (EmailAddress email) = email

type FullName = private FullName of string

module FullName =
    let create (raw: string) =
        if String.IsNullOrWhiteSpace raw then
            Error(InvalidClaim(ClaimTypes.Name, "Name cannot be empty."))
        else
            Ok(FullName(raw.Trim()))

    let value (FullName name) = name

/// Roles that grant system access within an organization (1 = Member, 2 = Admin).
/// Role 0 (no system access) is intentionally unrepresentable here.
type TenantRole =
    | Member
    | Admin

module TenantRole =
    let tryParse (raw: string) : TenantRole option =
        if String.IsNullOrWhiteSpace raw then None
        else
            match raw.Trim().ToLowerInvariant() with
            | "member" | "1" -> Some Member
            | "admin" | "2" -> Some Admin
            | _ -> None

    let toString = function
        | Member -> "Member"
        | Admin -> "Admin"

    let toCode = function
        | Member -> 1
        | Admin -> 2

    /// Admins inherit all Member permissions.
    let satisfies (required: TenantRole) (actual: TenantRole) : bool =
        match required, actual with
        | Member, Member
        | Member, Admin
        | Admin, Admin -> true
        | Admin, Member -> false

type OrgMembership = {
    OrgId: OrgId
    OrgSlug: string
    OrgName: string
    OrgIsActive: bool
    HolderId: HolderId
    HolderIsActive: bool
    Role: TenantRole
}

type UserAuthContext = {
    UserId: UserId
    Email: EmailAddress
    FullName: FullName
    IsSuperAdmin: bool
    Memberships: OrgMembership list
}

type AuthorizedTenantContext = {
    UserId: UserId
    Email: EmailAddress
    FullName: FullName
    IsSuperAdmin: bool
    ActiveOrgId: OrgId
    ActiveOrgSlug: string
    ActiveOrgName: string
    HolderId: HolderId
    Role: TenantRole
    AvailableOrgs: OrgMembership list
}

type GoogleUserInfo = {
    GoogleSub: GoogleSub
    Email: EmailAddress
    FullName: FullName
}

/// Functional port for persisting or updating an authenticated Google user.
type UpsertGoogleUser = GoogleUserInfo -> Task<Result<UserId, AuthError>>

/// Functional port for loading a user's active tenant memberships and roles.
type ResolveUserAuthContext = UserId -> Task<Result<UserAuthContext, AuthError>>

// ============================================================================
// Constants & Policies
// ============================================================================

[<Literal>]
let AppUserIdClaim = "app_user_id"

[<Literal>]
let ActiveOrgIdCookieName = "active_org_id"

[<Literal>]
let ActiveOrgSlugCookieName = "active_org_slug"

[<Literal>]
let ActiveOrgIdHeaderName = "X-Org-Id"

[<Literal>]
let ActiveOrgSlugHeaderName = "X-Org-Slug"

[<Literal>]
let private AuthErrorPropertyKey = "rashmatz_auth_error_code"

[<Literal>]
let private UserAuthCacheItemKey = "rashmatz_user_auth_context"

[<Literal>]
let private TenantContextItemKey = "rashmatz_authorized_tenant_context"

module Policies =
    [<Literal>]
    let Member = "Rashmatz.Member"

    [<Literal>]
    let Admin = "Rashmatz.Admin"

    [<Literal>]
    let SuperAdmin = "Rashmatz.SuperAdmin"

// ============================================================================
// Small Functional Helpers
// ============================================================================

module private Option =
    let ofNonEmpty (value: string | null) : string option =
        value
        |> Option.ofObj
        |> Option.map _.Trim()
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

module private Result =
    let requireSome error = function
        | Some value -> Ok value
        | None -> Error error

type private ResultBuilder() =
    member _.Return x = Ok x
    member _.Bind (x, f) = Result.bind f x

let private result = ResultBuilder()

let private optionalConfig (config: IConfiguration) (key: string) : string option =
    Option.ofNonEmpty config[key]

let private requireConfig (config: IConfiguration) (key: string) : string =
    optionalConfig config key
    |> Option.defaultWith (fun () -> invalidOp $"Missing required configuration value: '{key}'.")

let private isSafeInternalPath (path: string) : bool =
    not (String.IsNullOrWhiteSpace path)
    && path.StartsWith '/'
    && not (path.StartsWith "//")
    && not (path.StartsWith "/\\")

let private buildRedirectUrl (config: IConfiguration) (relativePath: string) : string =
    match optionalConfig config "Authentication:FrontendBaseUrl" with
    | None -> relativePath
    | Some baseUrl -> baseUrl.TrimEnd '/' + relativePath

// ============================================================================
// Google OAuth Ticket Validation (Railway Oriented)
// ============================================================================

let private tryGetClaim (principal: ClaimsPrincipal) (claimType: string) : Result<string, AuthError> =
    principal.FindFirstValue(claimType)
    |> Option.ofNonEmpty
    |> Result.requireSome (MissingClaim claimType)

let private extractIdentity (principal: ClaimsPrincipal) : Result<ClaimsIdentity, AuthError> =
    match principal.Identity with
    | :? ClaimsIdentity as identity -> Ok identity
    | _ -> Error MissingIdentity

let private extractGoogleUser (principal: ClaimsPrincipal) : Result<GoogleUserInfo, AuthError> =
    result {
        let! rawSub = tryGetClaim principal ClaimTypes.NameIdentifier
        let! googleSub = GoogleSub.create rawSub
        let! rawEmail = tryGetClaim principal ClaimTypes.Email
        let! email = EmailAddress.create rawEmail

        let rawName =
            principal.FindFirstValue(ClaimTypes.Name)
            |> Option.ofNonEmpty
            |> Option.defaultWith (fun () -> EmailAddress.value email)

        let! fullName = FullName.create rawName
        return { GoogleSub = googleSub; Email = email; FullName = fullName }
    }

let private extractTicketInfo (principalOpt: ClaimsPrincipal option) =
    result {
        let! principal = principalOpt |> Result.requireSome MissingPrincipal
        let! identity = extractIdentity principal
        let! userInfo = extractGoogleUser principal
        return identity, userInfo
    }

let private getAuthLogger (services: IServiceProvider) =
    services.GetRequiredService<ILoggerFactory>().CreateLogger("Rashmatz.Auth")

let private failTicket (ctx: OAuthCreatingTicketContext) (err: AuthError) =
    let logger = getAuthLogger ctx.HttpContext.RequestServices
    logger.LogWarning("OAuth ticket failed: {Code} - {Description}", AuthError.code err, AuthError.describe err)
    ctx.Properties.Items[AuthErrorPropertyKey] <- AuthError.code err
    ctx.Fail(AuthError.describe err)

let private handleCreatingTicket (upsertGoogleUser: UpsertGoogleUser) (ctx: OAuthCreatingTicketContext) : Task =
    task {
        let logger = getAuthLogger ctx.HttpContext.RequestServices
        match extractTicketInfo (Option.ofObj ctx.Principal) with
        | Error err -> failTicket ctx err
        | Ok (identity, userInfo) ->
            match! upsertGoogleUser userInfo with
            | Error err -> failTicket ctx err
            | Ok userId ->
                logger.LogInformation("Google sign-in succeeded for {Email} (UserId={UserId})", EmailAddress.value userInfo.Email, idToString userId)
                identity.AddClaim(Claim(AppUserIdClaim, idToString userId))
    }

let private readRemoteFailureCode (ctx: RemoteFailureContext) : string =
    Option.ofObj ctx.Properties
    |> Option.bind (fun props ->
        match props.Items.TryGetValue AuthErrorPropertyKey with
        | true, code -> Option.ofNonEmpty code
        | _ -> None)
    |> Option.defaultValue "AUTH_FAILED"

// ============================================================================
// Active Tenant & Role Authorization
// ============================================================================

type TenantRoleRequirement(minimumRole: TenantRole) =
    interface IAuthorizationRequirement
    member _.MinimumRole = minimumRole

let private tryGetHeader (ctx: HttpContext) (headerName: string) : string option =
    match ctx.Request.Headers.TryGetValue headerName with
    | true, values when values.Count > 0 -> Option.ofNonEmpty values[0]
    | _ -> None

let private tryGetCookie (ctx: HttpContext) (cookieName: string) : string option =
    match ctx.Request.Cookies.TryGetValue cookieName with
    | true, value -> Option.ofNonEmpty value
    | _ -> None

let private isActiveMembership (m: OrgMembership) = m.OrgIsActive && m.HolderIsActive

let private findRequestedMembership
    (requestedOrgId: OrgId option)
    (requestedSlug: string option)
    (activeMemberships: OrgMembership list)
    : OrgMembership option =
    match requestedOrgId, requestedSlug with
    | Some orgId, _ ->
        activeMemberships |> List.tryFind (fun m -> m.OrgId = orgId)
    | None, Some slug ->
        activeMemberships |> List.tryFind (fun m -> String.Equals(m.OrgSlug, slug, StringComparison.OrdinalIgnoreCase))
    | None, None ->
        activeMemberships |> List.tryHead

let private resolveActiveMembership (ctx: HttpContext) (memberships: OrgMembership list) =
    let active = memberships |> List.filter isActiveMembership
    let headerOrgId = tryGetHeader ctx ActiveOrgIdHeaderName |> Option.bind tryParseId<org>
    let headerSlug = tryGetHeader ctx ActiveOrgSlugHeaderName

    match headerOrgId, headerSlug with
    | Some _, _
    | _, Some _ -> findRequestedMembership headerOrgId headerSlug active
    | None, None ->
        let cookieOrgId = tryGetCookie ctx ActiveOrgIdCookieName |> Option.bind tryParseId<org>
        let cookieSlug = tryGetCookie ctx ActiveOrgSlugCookieName
        findRequestedMembership cookieOrgId cookieSlug active
        |> Option.orElseWith (fun () -> List.tryHead active)

let private toAuthorizedTenant
    (userAuth: UserAuthContext)
    (membership: OrgMembership)
    (activeMemberships: OrgMembership list)
    : AuthorizedTenantContext = {
        UserId = userAuth.UserId
        Email = userAuth.Email
        FullName = userAuth.FullName
        IsSuperAdmin = userAuth.IsSuperAdmin
        ActiveOrgId = membership.OrgId
        ActiveOrgSlug = membership.OrgSlug
        ActiveOrgName = membership.OrgName
        HolderId = membership.HolderId
        Role = membership.Role
        AvailableOrgs = activeMemberships
    }

let private getOrLoadUserAuthContext
    (httpCtx: HttpContext)
    (resolveUserAuthContext: ResolveUserAuthContext)
    (userId: UserId)
    : Task<Result<UserAuthContext, AuthError>> =
    match httpCtx.Items.TryGetValue(UserAuthCacheItemKey) with
    | true, (:? UserAuthContext as cached) -> Task.FromResult(Ok cached)
    | _ ->
        task {
            let! res = resolveUserAuthContext userId
            res |> Result.iter (fun userAuth -> httpCtx.Items[UserAuthCacheItemKey] <- userAuth)
            return res
        }

let private tryAuthenticatedUserId (principal: ClaimsPrincipal) : UserId option =
    match Option.ofObj principal.Identity with
    | Some identity when identity.IsAuthenticated ->
        principal.FindFirstValue(AppUserIdClaim)
        |> Option.ofNonEmpty
        |> Option.bind tryParseId<user>
    | _ -> None

let private resolveHttpContext (context: AuthorizationHandlerContext) (accessor: IHttpContextAccessor) =
    match context.Resource with
    | :? HttpContext as h -> Some h
    | _ -> Option.ofObj accessor.HttpContext

type TenantRoleHandler
    (resolveUserAuthContext: ResolveUserAuthContext, httpContextAccessor: IHttpContextAccessor, logger: ILogger<TenantRoleHandler>) =
    inherit AuthorizationHandler<TenantRoleRequirement>()

    override _.HandleRequirementAsync(context, requirement) =
        task {
            match resolveHttpContext context httpContextAccessor, tryAuthenticatedUserId context.User with
            | None, _ ->
                logger.LogWarning("TenantRoleHandler: HttpContext unavailable")
            | Some _, None ->
                logger.LogWarning("TenantRoleHandler: User not authenticated or missing '{Claim}' claim", AppUserIdClaim)
            | Some httpCtx, Some userId ->
                match! getOrLoadUserAuthContext httpCtx resolveUserAuthContext userId with
                | Error err ->
                    logger.LogWarning("TenantRoleHandler: ResolveUserAuthContext failed for {UserId}: {Code} - {Description}", idToString userId, AuthError.code err, AuthError.describe err)
                | Ok userAuth ->
                    let activeOrgs = userAuth.Memberships |> List.filter isActiveMembership
                    match resolveActiveMembership httpCtx userAuth.Memberships with
                    | Some membership when TenantRole.satisfies requirement.MinimumRole membership.Role ->
                        httpCtx.Items[TenantContextItemKey] <- toAuthorizedTenant userAuth membership activeOrgs
                        context.Succeed(requirement)
                    | Some membership ->
                        logger.LogWarning("TenantRoleHandler: Role {ActualRole} does not satisfy {RequiredRole} for {UserId} in org {OrgSlug}", membership.Role, requirement.MinimumRole, idToString userId, membership.OrgSlug)
                    | None ->
                        logger.LogWarning("TenantRoleHandler: No active membership found for {UserId}", idToString userId)
        }

let tryGetTenantContext (ctx: HttpContext) : AuthorizedTenantContext option =
    match ctx.Items.TryGetValue(TenantContextItemKey) with
    | true, (:? AuthorizedTenantContext as tenantCtx) -> Some tenantCtx
    | _ -> None

let requireMember (endpoint: Endpoint) : Endpoint =
    endpoint |> configureEndpoint _.RequireAuthorization(Policies.Member)

let requireAdmin (endpoint: Endpoint) : Endpoint =
    endpoint |> configureEndpoint _.RequireAuthorization(Policies.Admin)

let requireSuperAdmin (endpoint: Endpoint) : Endpoint =
    endpoint |> configureEndpoint _.RequireAuthorization(Policies.SuperAdmin)

// ============================================================================
// ASP.NET Core Auth Configuration
// ============================================================================

let private addRolePolicy (name: string) (role: TenantRole) (options: AuthorizationOptions) =
    options.AddPolicy(name, fun policy ->
        policy.RequireAuthenticatedUser() |> ignore
        policy.AddRequirements(TenantRoleRequirement(role)) |> ignore)

let private addSuperAdminPolicy (options: AuthorizationOptions) =
    options.AddPolicy(Policies.SuperAdmin, fun policy ->
        policy.RequireAuthenticatedUser() |> ignore
        policy.AddRequirements(TenantRoleRequirement(Member)) |> ignore
        policy.RequireAssertion(fun ctx ->
            match ctx.Resource with
            | :? HttpContext as httpCtx ->
                tryGetTenantContext httpCtx
                |> Option.exists _.IsSuperAdmin
            | _ -> false)
        |> ignore)

let private configureCookieOptions (isDev: bool) (options: CookieAuthenticationOptions) =
    options.Cookie.Name <- "auth_session"
    options.Cookie.HttpOnly <- true
    options.Cookie.SecurePolicy <- if isDev then CookieSecurePolicy.SameAsRequest else CookieSecurePolicy.Always
    options.Cookie.SameSite <- if isDev then SameSiteMode.Lax else SameSiteMode.None

    options.Events.OnRedirectToLogin <- fun ctx ->
        getAuthLogger(ctx.HttpContext.RequestServices).LogWarning("401 Unauthorized on {Method} {Path}", ctx.Request.Method, ctx.Request.Path)
        ctx.Response.StatusCode <- StatusCodes.Status401Unauthorized
        Task.CompletedTask
    options.Events.OnRedirectToAccessDenied <- fun ctx ->
        getAuthLogger(ctx.HttpContext.RequestServices).LogWarning("403 Forbidden on {Method} {Path}", ctx.Request.Method, ctx.Request.Path)
        ctx.Response.StatusCode <- StatusCodes.Status403Forbidden
        Task.CompletedTask

let private configureGoogleOptions
    (config: IConfiguration)
    (isDev: bool)
    (upsertGoogleUser: UpsertGoogleUser)
    (options: GoogleOptions) =
    options.ClientId <- requireConfig config "Authentication:Google:ClientId"
    options.ClientSecret <- requireConfig config "Authentication:Google:ClientSecret"
    options.CallbackPath <- PathString("/signin-google")

    if isDev then
        options.CorrelationCookie.SecurePolicy <- CookieSecurePolicy.SameAsRequest
        options.CorrelationCookie.SameSite <- SameSiteMode.Lax

    options.Events.OnCreatingTicket <- fun ctx -> handleCreatingTicket upsertGoogleUser ctx
    options.Events.OnRemoteFailure <- fun ctx ->
        ctx.HandleResponse()
        let errorCode = readRemoteFailureCode ctx
        let failureMsg = match ctx.Failure with | null -> "unknown" | ex -> ex.Message
        getAuthLogger(ctx.HttpContext.RequestServices).LogWarning("Google OAuth OnRemoteFailure: {Code} ({Message})", errorCode, failureMsg)
        ctx.Response.Redirect(buildRedirectUrl config $"/login/?error={Uri.EscapeDataString(errorCode)}")
        Task.CompletedTask

let configureAuth
    (config: IConfiguration)
    (env: IHostEnvironment)
    (upsertGoogleUser: UpsertGoogleUser)
    (resolveUserAuthContext: ResolveUserAuthContext)
    (services: IServiceCollection)
    : IServiceCollection =
    let isDev = env.IsDevelopment()

    services.AddHttpContextAccessor() |> ignore
    services.AddSingleton<ResolveUserAuthContext>(resolveUserAuthContext) |> ignore
    services.AddScoped<IAuthorizationHandler, TenantRoleHandler>() |> ignore

    services.AddAuthorization(fun options ->
        addRolePolicy Policies.Member Member options
        addRolePolicy Policies.Admin Admin options
        addSuperAdminPolicy options)
    |> ignore

    services
        .AddAuthentication(fun options ->
            options.DefaultScheme <- CookieAuthenticationDefaults.AuthenticationScheme
            options.DefaultChallengeScheme <- CookieAuthenticationDefaults.AuthenticationScheme)
        .AddCookie(configureCookieOptions isDev)
        .AddGoogle(configureGoogleOptions config isDev upsertGoogleUser)
    |> ignore

    services

// ============================================================================
// DTO Mapping & Auth Endpoints
// ============================================================================

let private toOrgMembershipDto (m: OrgMembership) : OrgMembershipDto = {
    id = idToString m.OrgId
    slug = m.OrgSlug
    name = m.OrgName
    holder_id = idToString m.HolderId
    role = TenantRole.toString m.Role
    role_code = TenantRole.toCode m.Role
}

let toMeResponse (tenantCtx: AuthorizedTenantContext) : MeResponseDto = {
    user = {
        id = idToString tenantCtx.UserId
        email = EmailAddress.value tenantCtx.Email
        full_name = FullName.value tenantCtx.FullName
        is_super_admin = tenantCtx.IsSuperAdmin
    }
    active_organization = {
        id = idToString tenantCtx.ActiveOrgId
        slug = tenantCtx.ActiveOrgSlug
        name = tenantCtx.ActiveOrgName
        holder_id = idToString tenantCtx.HolderId
        role = TenantRole.toString tenantCtx.Role
        role_code = TenantRole.toCode tenantCtx.Role
    }
    available_organizations = tenantCtx.AvailableOrgs |> List.map toOrgMembershipDto
}

let private toSwitchOrgResponse (target: OrgMembership) : SwitchOrgResponseDto = {
    active_org_id = idToString target.OrgId
    active_org_slug = target.OrgSlug
    role = TenantRole.toString target.Role
    role_code = TenantRole.toCode target.Role
}

let private resolveTargetOrg (body: SwitchOrgRequest) (orgs: OrgMembership list) : OrgMembership option =
    match body.org_id |> Option.bind tryParseId<org>, body.org_slug with
    | Some id, _ -> orgs |> List.tryFind (fun m -> m.OrgId = id)
    | None, Some slug when not (String.IsNullOrWhiteSpace slug) ->
        orgs |> List.tryFind (fun m -> String.Equals(m.OrgSlug, slug.Trim(), StringComparison.OrdinalIgnoreCase))
    | _ -> None

let private writeActiveOrgCookies (ctx: HttpContext) (target: OrgMembership) =
    let isDev = ctx.GetWebHostEnvironment().IsDevelopment()
    let opts =
        CookieOptions(
            HttpOnly = false,
            Secure = not isDev,
            SameSite = (if isDev then SameSiteMode.Lax else SameSiteMode.None),
            Path = "/"
        )
    ctx.Response.Cookies.Append(ActiveOrgIdCookieName, idToString target.OrgId, opts)
    ctx.Response.Cookies.Append(ActiveOrgSlugCookieName, target.OrgSlug, opts)

let private meHandler : EndpointHandler =
    fun ctx ->
        match tryGetTenantContext ctx with
        | None ->
            ctx.SetStatusCode StatusCodes.Status401Unauthorized
            Task.CompletedTask
        | Some tenantCtx ->
            ctx.WriteJson(toMeResponse tenantCtx)

let private switchOrgHandler : EndpointHandler =
    fun ctx ->
        task {
            let logger = getAuthLogger ctx.RequestServices
            match tryGetTenantContext ctx with
            | None ->
                logger.LogWarning("Switch org denied: missing tenant context (401)")
                ctx.SetStatusCode StatusCodes.Status401Unauthorized
            | Some tenantCtx ->
                let! body = ctx.BindJson<SwitchOrgRequest>()
                match resolveTargetOrg body tenantCtx.AvailableOrgs with
                | None ->
                    logger.LogWarning(
                        "Switch org denied for {UserId}: requested org_id={OrgId}, org_slug={OrgSlug}",
                        idToString tenantCtx.UserId,
                        body.org_id |> Option.defaultValue "",
                        body.org_slug |> Option.defaultValue ""
                    )
                    ctx.SetStatusCode StatusCodes.Status403Forbidden
                    do! ctx.WriteJson { code = "ORGANIZATION_ACCESS_DENIED" }
                | Some target ->
                    writeActiveOrgCookies ctx target
                    logger.LogInformation(
                        "User {UserId} switched active organization to {OrgSlug} ({OrgId})",
                        idToString tenantCtx.UserId,
                        target.OrgSlug,
                        idToString target.OrgId
                    )
                    do! ctx.WriteJson(toSwitchOrgResponse target)
        }

let private loginGoogleHandler (config: IConfiguration) : EndpointHandler =
    fun ctx ->
        let returnTo =
            ctx.TryGetQueryValue "return_to"
            |> Option.filter isSafeInternalPath
            |> Option.defaultValue "/my-custody/"
        getAuthLogger(ctx.RequestServices).LogInformation("Starting Google OAuth challenge (return_to={ReturnTo})", returnTo)
        let props = AuthenticationProperties(RedirectUri = buildRedirectUrl config returnTo)
        ctx.ChallengeAsync(GoogleDefaults.AuthenticationScheme, props)

let private logoutHandler (config: IConfiguration) : EndpointHandler =
    fun ctx ->
        task {
            let userId =
                ctx.User.FindFirstValue(AppUserIdClaim)
                |> Option.ofNonEmpty
                |> Option.defaultValue "anonymous"
            getAuthLogger(ctx.RequestServices).LogInformation("User logged out (UserId={UserId})", userId)
            do! ctx.SignOutAsync CookieAuthenticationDefaults.AuthenticationScheme
            ctx.Response.Cookies.Delete ActiveOrgIdCookieName
            ctx.Response.Cookies.Delete ActiveOrgSlugCookieName
            ctx.Response.Redirect(buildRedirectUrl config "/login/")
        }

let authEndpoints (config: IConfiguration) : Endpoint list = [
    GET [
        route "/auth/login/google" (loginGoogleHandler config)
        route "/auth/logout" (logoutHandler config)
        route "/auth/me" meHandler
        |> requireMember
        |> configureEndpoint _.WithTags("shared")
        |> addOpenApi (
            OpenApiConfig(
                responseBodies = [|
                    ResponseBody(typeof<MeResponseDto>)
                    ResponseBody(typeof<unit>, statusCode = 401)
                |]
            )
        )
    ]
    POST [
        route "/auth/active-org" switchOrgHandler
        |> requireMember
        |> configureEndpoint _.WithTags("shared")
        |> addOpenApi (
            OpenApiConfig(
                requestBody = RequestBody(typeof<SwitchOrgRequest>),
                responseBodies = [|
                    ResponseBody(typeof<SwitchOrgResponseDto>)
                    ResponseBody(typeof<ErrorResponseDto>, statusCode = 403)
                    ResponseBody(typeof<unit>, statusCode = 401)
                |]
            )
        )
    ]
]
