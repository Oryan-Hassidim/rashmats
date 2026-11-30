module SqliteDb

open System
open System.Data.Common
open System.IO
open System.Threading.Tasks
open Microsoft.Data.Sqlite
open Microsoft.Extensions.Configuration
open Auth
open FSharp.UMX

// ============================================================================
// Pure Domain Mapping & Validation (Impure-Pure-Impure core)
// ============================================================================

type RawMembershipRow = {
    OrgId: string
    OrgSlug: string
    OrgName: string
    OrgIsActive: int64
    HolderId: string
    HolderIsActive: int64
    Role: int64
}

type RawUserRow = {
    Id: string
    Email: string
    FullName: string
    IsSuperAdmin: int64
}

module private Pure =
    let tryTrimmed (value: string | null) : string option =
        value
        |> Option.ofObj
        |> Option.map _.Trim()
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

    let toTenantRole = function
        | 1L -> Some Member
        | 2L -> Some Admin
        | _ -> None

    let toOrgMembership (row: RawMembershipRow) : OrgMembership option =
        match tryParseId<org> row.OrgId, tryParseId<holder> row.HolderId, toTenantRole row.Role with
        | Some orgId, Some holderId, Some role ->
            Some {
                OrgId = orgId
                OrgSlug = row.OrgSlug
                OrgName = row.OrgName
                OrgIsActive = row.OrgIsActive = 1L
                HolderId = holderId
                HolderIsActive = row.HolderIsActive = 1L
                Role = role
            }
        | _ -> None

    let validateActiveMemberships (email: string) (memberships: OrgMembership list) : Result<OrgMembership list, AuthError> =
        if List.isEmpty memberships then
            Error(EmailNotWhitelisted email)
        elif not (memberships |> List.exists (fun m -> m.OrgIsActive && m.HolderIsActive)) then
            Error OrganizationInactive
        else
            Ok memberships

    let toUserAuthContext (rawUser: RawUserRow) (rawMemberships: RawMembershipRow list) : Result<UserAuthContext, AuthError> =
        let memberships = rawMemberships |> List.choose toOrgMembership
        match tryParseId<user> rawUser.Id, EmailAddress.create rawUser.Email, FullName.create rawUser.FullName with
        | Some userId, Ok email, Ok fullName ->
            validateActiveMemberships (EmailAddress.value email) memberships
            |> Result.map (fun valid -> {
                UserId = userId
                Email = email
                FullName = fullName
                IsSuperAdmin = rawUser.IsSuperAdmin = 1L
                Memberships = valid
            })
        | _ -> Error MissingPrincipal

    let isSeededSuperAdmin (config: IConfiguration) (email: string) : bool =
        config.GetSection("Authentication:SeedWhitelist").GetChildren()
        |> Seq.exists (fun child ->
            match tryTrimmed child["Email"], Boolean.TryParse(child["IsSuperAdmin"]) with
            | Some seedEmail, (true, true) -> String.Equals(seedEmail, email, StringComparison.OrdinalIgnoreCase)
            | _ -> false)

// ============================================================================
// Impure SQLite Helpers
// ============================================================================

let private openConnection (connectionString: string) : SqliteConnection =
    let conn = new SqliteConnection(connectionString)
    conn.Open()
    use pragmaCmd = conn.CreateCommand()
    pragmaCmd.CommandText <- "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;"
    pragmaCmd.ExecuteNonQuery() |> ignore
    conn

let private execNonQuery (conn: SqliteConnection) (tx: SqliteTransaction | null) (sql: string) (parameters: (string * objnull) list) =
    use cmd = conn.CreateCommand()
    cmd.Transaction <- tx
    cmd.CommandText <- sql
    for name, value in parameters do
        cmd.Parameters.AddWithValue(name, value) |> ignore
    cmd.ExecuteNonQuery() |> ignore

let private readAll (conn: SqliteConnection) (sql: string) (parameters: (string * objnull) list) (map: SqliteDataReader -> 'T) : Task<'T list> =
    task {
        use cmd = conn.CreateCommand()
        cmd.CommandText <- sql
        for name, value in parameters do
            cmd.Parameters.AddWithValue(name, value) |> ignore
        use! reader = cmd.ExecuteReaderAsync()
        let results = ResizeArray<'T>()
        while! reader.ReadAsync() do
            results.Add(map reader)
        return Seq.toList results
    }

let private readMembershipRow (r: SqliteDataReader) : RawMembershipRow = {
    OrgId = r.GetString(0)
    OrgSlug = r.GetString(1)
    OrgName = r.GetString(2)
    OrgIsActive = r.GetInt64(3)
    HolderId = r.GetString(4)
    HolderIsActive = r.GetInt64(5)
    Role = r.GetInt64(6)
}

let private readMembershipsByEmailAsync (conn: SqliteConnection) (email: string) : Task<RawMembershipRow list> =
    readAll
        conn
        """
        SELECT o.id, o.slug, o.name, o.is_active, ch.id, ch.is_active, ch.role
        FROM custody_holders ch
        INNER JOIN organizations o ON o.id = ch.organization_id
        WHERE ch.invited_email = @email COLLATE NOCASE
          AND ch.role IN (1, 2)
        """
        [ "@email", box email ]
        readMembershipRow

let private readMembershipsByUserIdAsync (conn: SqliteConnection) (userId: string) : Task<RawMembershipRow list> =
    readAll
        conn
        """
        SELECT o.id, o.slug, o.name, o.is_active, ch.id, ch.is_active, ch.role
        FROM custody_holders ch
        INNER JOIN organizations o ON o.id = ch.organization_id
        WHERE ch.user_id = @userId
          AND ch.role IN (1, 2)
        """
        [ "@userId", box userId ]
        readMembershipRow

let private readUserByIdAsync (conn: SqliteConnection) (userId: string) : Task<RawUserRow option> =
    task {
        let! rows =
            readAll
                conn
                "SELECT id, email, full_name, is_super_admin FROM users WHERE id = @id LIMIT 1"
                [ "@id", box userId ]
                (fun r -> {
                    Id = r.GetString(0)
                    Email = r.GetString(1)
                    FullName = r.GetString(2)
                    IsSuperAdmin = r.GetInt64(3)
                })
        return List.tryHead rows
    }

// ============================================================================
// Database Initialization & Seeding
// ============================================================================

let private ensureDbDirectory (connectionString: string) =
    let csb = SqliteConnectionStringBuilder(connectionString)
    match Pure.tryTrimmed csb.DataSource with
    | Some ds when ds <> ":memory:" ->
        match Path.GetDirectoryName(ds) |> Option.ofObj with
        | Some dir when not (String.IsNullOrEmpty dir) -> Directory.CreateDirectory(dir) |> ignore
        | _ -> ()
    | _ -> ()

let private seedOrg (conn: SqliteConnection) (tx: SqliteTransaction) (id: string) (slug: string) (name: string) (isActive: int) =
    execNonQuery
        conn
        tx
        """
        INSERT INTO organizations (id, name, slug, is_active)
        VALUES (@id, @name, @slug, @isActive)
        ON CONFLICT(slug) DO NOTHING
        """
        [ "@id", box id; "@name", box name; "@slug", box slug; "@isActive", box isActive ]

let private findOrgIdBySlug (conn: SqliteConnection) (tx: SqliteTransaction) (slug: string) : string option =
    use cmd = conn.CreateCommand()
    cmd.Transaction <- tx
    cmd.CommandText <- "SELECT id FROM organizations WHERE slug = @slug COLLATE NOCASE LIMIT 1"
    cmd.Parameters.AddWithValue("@slug", slug) |> ignore
    match cmd.ExecuteScalar() with
    | :? string as id -> Some id
    | _ -> None

let private seedHolder (conn: SqliteConnection) (tx: SqliteTransaction) (orgId: string) (email: string) (fullName: string) (role: TenantRole) =
    let normalizedEmail = email.Trim().ToLowerInvariant()
    use checkCmd = conn.CreateCommand()
    checkCmd.Transaction <- tx
    checkCmd.CommandText <-
        """
        SELECT 1 FROM custody_holders
        WHERE organization_id = @orgId AND invited_email = @email COLLATE NOCASE
        LIMIT 1
        """
    checkCmd.Parameters.AddWithValue("@orgId", orgId) |> ignore
    checkCmd.Parameters.AddWithValue("@email", normalizedEmail) |> ignore
    if isNull (checkCmd.ExecuteScalar()) then
        execNonQuery
            conn
            tx
            """
            INSERT INTO custody_holders (id, organization_id, holder_type, role, is_active, name, invited_email)
            VALUES (@id, @orgId, 1, @role, 1, @name, @email)
            """
            [
                "@id", box (Guid.CreateVersion7().ToString("D"))
                "@orgId", box orgId
                "@role", box (TenantRole.toCode role)
                "@name", box fullName
                "@email", box normalizedEmail
            ]

let private seedDefaults (conn: SqliteConnection) (tx: SqliteTransaction) (config: IConfiguration) =
    let hqId = "11111111-1111-4111-8111-111111111111"
    let fieldId = "22222222-2222-4222-8222-222222222222"
    let archivedId = "33333333-3333-4333-8333-333333333333"

    seedOrg conn tx hqId "rashmatz-hq" "Rashmatz HQ" 1
    seedOrg conn tx fieldId "field-ops" "Field Operations" 1
    seedOrg conn tx archivedId "archived-org" "Archived Unit" 0

    seedHolder conn tx hqId "admin@rashmatz.org" "HQ Admin" Admin
    seedHolder conn tx fieldId "admin@rashmatz.org" "HQ Admin" Member
    seedHolder conn tx hqId "soldier@rashmatz.org" "Field Member" Member
    seedHolder conn tx hqId "member@rashmatz.org" "Standard Member" Member
    seedHolder conn tx archivedId "inactive@rashmatz.org" "Archived Member" Member

    for child in config.GetSection("Authentication:SeedWhitelist").GetChildren() do
        match Pure.tryTrimmed child["Email"] with
        | None -> ()
        | Some email ->
            let slug = Pure.tryTrimmed child["OrgSlug"] |> Option.defaultValue "rashmatz-hq"
            let newOrgId = Guid.CreateVersion7().ToString("D")
            seedOrg conn tx newOrgId slug slug 1
            let orgId = findOrgIdBySlug conn tx slug |> Option.defaultValue hqId
            let role = Pure.tryTrimmed child["Role"] |> Option.bind TenantRole.tryParse |> Option.defaultValue Member
            let fullName = Pure.tryTrimmed child["FullName"] |> Option.defaultValue email
            seedHolder conn tx orgId email fullName role

let initializeDatabase (connectionString: string) (schemaPath: string) (config: IConfiguration) : unit =
    ensureDbDirectory connectionString
    use conn = openConnection connectionString
    let schemaSql = File.ReadAllText(schemaPath)
    execNonQuery conn null schemaSql []
    use tx = conn.BeginTransaction()
    seedDefaults conn tx config
    tx.Commit()

// ============================================================================
// Functional Ports (UpsertGoogleUser & ResolveUserAuthContext)
// ============================================================================

let upsertGoogleUser (connectionString: string) (config: IConfiguration) : UpsertGoogleUser =
    fun userInfo ->
        task {
            use conn = openConnection connectionString
            let email = EmailAddress.value userInfo.Email
            let! rawMemberships = readMembershipsByEmailAsync conn email
            let memberships = rawMemberships |> List.choose Pure.toOrgMembership

            match Pure.validateActiveMemberships email memberships with
            | Error err -> return Error err
            | Ok _ ->
                let googleSub = GoogleSub.value userInfo.GoogleSub
                let fullName = FullName.value userInfo.FullName
                let newUserId = Guid.CreateVersion7().ToString("D")
                let isSuper = if Pure.isSeededSuperAdmin config email then 1 else 0

                use tx = conn.BeginTransaction()
                use upsertCmd = conn.CreateCommand()
                upsertCmd.Transaction <- tx
                upsertCmd.CommandText <-
                    """
                    INSERT INTO users (id, google_id, email, full_name, is_super_admin)
                    VALUES (@id, @googleId, @email, @fullName, @isSuper)
                    ON CONFLICT(google_id) DO UPDATE SET
                        email = excluded.email,
                        full_name = excluded.full_name
                    RETURNING id
                    """
                upsertCmd.Parameters.AddWithValue("@id", newUserId) |> ignore
                upsertCmd.Parameters.AddWithValue("@googleId", googleSub) |> ignore
                upsertCmd.Parameters.AddWithValue("@email", email) |> ignore
                upsertCmd.Parameters.AddWithValue("@fullName", fullName) |> ignore
                upsertCmd.Parameters.AddWithValue("@isSuper", isSuper) |> ignore

                let! storedIdObj = upsertCmd.ExecuteScalarAsync()
                let storedId = string storedIdObj

                execNonQuery
                    conn
                    tx
                    """
                    UPDATE custody_holders
                    SET user_id = @userId
                    WHERE invited_email = @email COLLATE NOCASE
                      AND user_id IS NULL
                    """
                    [ "@userId", box storedId; "@email", box email ]

                do! tx.CommitAsync()

                return
                    match tryParseId<user> storedId with
                    | Some userId -> Ok userId
                    | None -> Error MissingPrincipal
        }

let resolveUserAuthContext (connectionString: string) : ResolveUserAuthContext =
    fun userId ->
        task {
            use conn = openConnection connectionString
            let idStr = idToString userId
            match! readUserByIdAsync conn idStr with
            | None -> return Error MissingPrincipal
            | Some rawUser ->
                let! rawMemberships = readMembershipsByUserIdAsync conn idStr
                return Pure.toUserAuthContext rawUser rawMemberships
        }
