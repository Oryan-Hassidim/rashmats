module Contracts

[<CLIMutable>]
type SwitchOrgRequest = {
    org_id: string option
    org_slug: string option
}

type UserSummaryDto = {
    id: string
    email: string
    full_name: string
    is_super_admin: bool
}

type OrgMembershipDto = {
    id: string
    slug: string
    name: string
    holder_id: string
    role: string
    role_code: int
}

type MeResponseDto = {
    user: UserSummaryDto
    active_organization: OrgMembershipDto
    available_organizations: OrgMembershipDto list
}

type SwitchOrgResponseDto = {
    active_org_id: string
    active_org_slug: string
    role: string
    role_code: int
}

type ErrorResponseDto = {
    code: string
}

type RouteSummaryDto = {
    screen: string
    organization: string
    role: string
    user: string
}

type NavItemDto = {
    key: string
    label: string
    href: string
    section: string
}

type NavbarDto = {
    user: UserSummaryDto
    active_organization: OrgMembershipDto
    available_organizations: OrgMembershipDto list
    nav_items: NavItemDto list
}
