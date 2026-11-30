open System
open System.IO
open System.Net.Http
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Cors.Infrastructure
open Microsoft.AspNetCore.Hosting.Server
open Microsoft.AspNetCore.Hosting.Server.Features
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.HttpOverrides
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Logging
open Oxpecker
open Oxpecker.OpenApi
open Contracts
open Login.Contracts
open MyCustody.Contracts
open Relocate.Contracts

let private withTenant (render: Auth.AuthorizedTenantContext -> 'Dto) : EndpointHandler =
    fun ctx ->
        match Auth.tryGetTenantContext ctx with
        | None ->
            ctx.SetStatusCode StatusCodes.Status401Unauthorized
            System.Threading.Tasks.Task.CompletedTask
        | Some tenant ->
            ctx.WriteJson(render tenant)

let private routeSummary (label: string) : EndpointHandler =
    withTenant (fun tenant -> {
        screen = label
        organization = tenant.ActiveOrgSlug
        role = Auth.TenantRole.toString tenant.Role
        user = Auth.EmailAddress.value tenant.Email
    })

let private myCustodyHandler : EndpointHandler =
    withTenant (fun tenant -> {
        MyCustodySummaryDto.screen = "my-custody"
        organization = tenant.ActiveOrgSlug
        role = Auth.TenantRole.toString tenant.Role
        user = Auth.EmailAddress.value tenant.Email
    })

let private relocateHandler : EndpointHandler =
    withTenant (fun tenant -> {
        RelocateSummaryDto.screen = "items-relocate"
        organization = tenant.ActiveOrgSlug
        role = Auth.TenantRole.toString tenant.Role
        user = Auth.EmailAddress.value tenant.Email
    })

let private loginHandler : EndpointHandler =
    fun ctx ->
        let errorCode = ctx.TryGetQueryValue "error" |> Option.defaultValue ""
        ctx.WriteJson { LoginPageDto.page = "login"; error = errorCode }

let private memberNavItems : NavItemDto list = [
    { key = "my-custody"; label = "הציוד שלי"; href = "/my-custody/"; section = "member" }
    { key = "my-transfers"; label = "ההעברות שלי"; href = "/my-transfers/"; section = "member" }
    { key = "audit-scan"; label = "סריקת ביקורת"; href = "/audit/scan/"; section = "member" }
]

let private adminNavItems : NavItemDto list = [
    { key = "admin-dashboard"; label = "לוח בקרה"; href = "/admin/dashboard/"; section = "admin" }
    { key = "transfers-new"; label = "העברה חדשה"; href = "/transfers/new/"; section = "admin" }
    { key = "transfers-history"; label = "היסטוריית העברות"; href = "/transfers/history/"; section = "admin" }
    { key = "admin-inventory"; label = "מלאי"; href = "/admin/inventory/"; section = "admin" }
    { key = "admin-holders"; label = "מחזיקים"; href = "/admin/holders/"; section = "admin" }
    { key = "admin-audits"; label = "ביקורות"; href = "/admin/audits/"; section = "admin" }
    { key = "relocate"; label = "שינוע מהיר"; href = "/relocate/"; section = "admin" }
]

let private superAdminNavItems : NavItemDto list = [
    { key = "super-admin-orgs"; label = "ניהול ארגונים"; href = "/super-admin/organizations/"; section = "super_admin" }
]

let private buildNavbarDto (tenant: Auth.AuthorizedTenantContext) : NavbarDto =
    let me = Auth.toMeResponse tenant
    let navItems = [
        yield! memberNavItems
        if Auth.TenantRole.satisfies Auth.Admin tenant.Role then
            yield! adminNavItems
        if tenant.IsSuperAdmin then
            yield! superAdminNavItems
    ]
    {
        user = me.user
        active_organization = me.active_organization
        available_organizations = me.available_organizations
        nav_items = navItems
    }

let private navbarHandler : EndpointHandler =
    withTenant buildNavbarDto

let private memberRoute (path: string) (label: string) =
    route path (routeSummary label)
    |> Auth.requireMember
    |> configureEndpoint _.WithTags("shared")
    |> addOpenApiSimple<unit, RouteSummaryDto>

let private adminRoute (path: string) (label: string) =
    route path (routeSummary label)
    |> Auth.requireAdmin
    |> configureEndpoint _.WithTags("shared")
    |> addOpenApiSimple<unit, RouteSummaryDto>

let endpoints (config: IConfiguration) = [
    yield! Auth.authEndpoints config

    GET [
        // Public routes
        route "/" <| text "Rashmatz API"
        |> configureEndpoint _.WithTags("shared")
        |> addOpenApiSimple<unit, string>

        route "/login" loginHandler
        |> configureEndpoint _.WithTags("login")
        |> addOpenApiSimple<unit, LoginPageDto>

        // Member & Admin routes
        route "/my-custody" myCustodyHandler
        |> Auth.requireMember
        |> configureEndpoint _.WithTags("my-custody")
        |> addOpenApiSimple<unit, MyCustodySummaryDto>

        memberRoute "/my-transfers" "my-transfers"
        memberRoute "/audit/scan" "audit-scan"

        // Admin-only routes
        adminRoute "/admin/dashboard" "admin-dashboard"
        adminRoute "/transfers/new" "transfers-new"
        adminRoute "/transfers/history" "transfers-history"
        adminRoute "/admin/inventory" "admin-inventory"
        adminRoute "/admin/holders" "admin-holders"
        adminRoute "/admin/audits" "admin-audits"

        route "/items/relocate" relocateHandler
        |> Auth.requireAdmin
        |> configureEndpoint _.WithTags("relocate")
        |> addOpenApiSimple<unit, RelocateSummaryDto>

        // Super-Admin routes
        route "/super-admin/organizations" (routeSummary "super-admin-organizations")
        |> Auth.requireSuperAdmin
        |> configureEndpoint _.WithTags("shared")
        |> addOpenApiSimple<unit, RouteSummaryDto>

        // Shared API endpoints
        route "/api/navbar" navbarHandler
        |> Auth.requireMember
        |> configureEndpoint _.WithTags("shared")
        |> addOpenApiSimple<unit, NavbarDto>
    ]
]

let private configureCors (config: IConfiguration) (options: CorsOptions) =
    let frontendOrigin =
        config["Authentication:FrontendBaseUrl"]
        |> Option.ofObj
        |> Option.map _.Trim().TrimEnd('/')
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

    options.AddDefaultPolicy(fun policy ->
        match frontendOrigin with
        | Some origin -> policy.WithOrigins(origin).AllowAnyHeader().AllowAnyMethod().AllowCredentials() |> ignore
        | None -> ())

let private tryGetExportOpenApiPath (args: string array) =
    args
    |> Array.tryFindIndex ((=) "--export-openapi")
    |> Option.bind (fun idx -> Array.tryItem (idx + 1) args)

let private exportOpenApiSpec (app: WebApplication) (outPath: string) =
    task {
        do! app.StartAsync()
        let addressesFeature =
            app.Services
                .GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()
            |> Option.ofObj
            |> Option.defaultWith (fun () -> failwith "IServerAddressesFeature not available")
        let baseUrl = addressesFeature.Addresses |> Seq.head
        use http = new HttpClient()
        let! json = http.GetStringAsync($"{baseUrl}/openapi/v1.json")
        match Path.GetDirectoryName(outPath) |> Option.ofObj with
        | Some dir when not (String.IsNullOrEmpty dir) -> Directory.CreateDirectory(dir) |> ignore
        | _ -> ()
        do! File.WriteAllTextAsync(outPath, json)
        do! app.StopAsync()
    }
    |> Async.AwaitTask
    |> Async.RunSynchronously

let private resolveConnectionString (config: IConfiguration) =
    config.GetConnectionString("Default")
    |> Option.ofObj
    |> Option.filter (String.IsNullOrWhiteSpace >> not)
    |> Option.defaultValue "Data Source=db/rashmatz.db"

[<EntryPoint>]
let main args =
    let builder = WebApplication.CreateBuilder(args)
    builder.Configuration
        .AddJsonFile("appsettings.local.json", optional = true, reloadOnChange = true)
        .AddUserSecrets<Auth.TenantRole>(optional = true)
        .AddEnvironmentVariables()
    |> ignore
    let connectionString = resolveConnectionString builder.Configuration
    let schemaPath = Path.Combine(builder.Environment.ContentRootPath, "shared", "schema.sql")
    SqliteDb.initializeDatabase connectionString schemaPath builder.Configuration

    builder.Logging.AddSimpleConsole(fun options ->
        options.TimestampFormat <- "[yyyy-MM-dd HH:mm:ss.fff] "
        options.SingleLine <- true)
    |> ignore

    builder.Services
        .AddCors(configureCors builder.Configuration)
        .AddRouting()
        .AddOpenApi()
        .AddOxpecker()
    |> Auth.configureAuth
        builder.Configuration
        builder.Environment
        (SqliteDb.upsertGoogleUser connectionString builder.Configuration)
        (SqliteDb.resolveUserAuthContext connectionString)
    |> ignore

    let app = builder.Build()
    let exportPath = tryGetExportOpenApiPath args

    if exportPath.IsSome then
        app.Urls.Clear()
        app.Urls.Add("http://127.0.0.1:0")

    let forwardedHeaders =
        ForwardedHeadersOptions(
            ForwardedHeaders = (ForwardedHeaders.XForwardedFor ||| ForwardedHeaders.XForwardedProto)
        )

    app.UseForwardedHeaders(forwardedHeaders)
        .UseRouting()
        .UseCors()
        .UseAuthentication()
        .UseAuthorization()
        .Use(Default.exceptionMiddleware)
        .UseOxpecker(endpoints builder.Configuration)
        |> ignore

    app.MapOpenApi() |> ignore
    app.Run(Default.notFoundHandler)

    match exportPath with
    | Some outPath ->
        exportOpenApiSpec app outPath
        0
    | None ->
        app.Run()
        0
