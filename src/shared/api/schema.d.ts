/* Auto-generated from OpenAPI spec — do not edit manually */

export interface components {
  schemas: {
    "ErrorResponseDto": {
      code: string;
    };
    "FSharpOptionOfstring": string;
    "MeResponseDto": {
      user: components["schemas"]["UserSummaryDto"];
      active_organization: components["schemas"]["OrgMembershipDto"];
      available_organizations: (components["schemas"]["OrgMembershipDto"])[];
    };
    "NavItemDto": {
      key: string;
      label: string;
      href: string;
      section: string;
    };
    "NavbarDto": {
      user: components["schemas"]["UserSummaryDto"];
      active_organization: components["schemas"]["OrgMembershipDto"];
      available_organizations: (components["schemas"]["OrgMembershipDto"])[];
      nav_items: (components["schemas"]["NavItemDto"])[];
    };
    "OrgMembershipDto": {
      id: string;
      slug: string;
      name: string;
      holder_id: string;
      role: string;
      role_code: number | string;
    };
    "RouteSummaryDto": {
      screen: string;
      organization: string;
      role: string;
      user: string;
    };
    "SwitchOrgRequest": {
      org_id?: null | components["schemas"]["FSharpOptionOfstring"] | undefined;
      org_slug?: null | components["schemas"]["FSharpOptionOfstring"] | undefined;
    };
    "SwitchOrgResponseDto": {
      active_org_id: string;
      active_org_slug: string;
      role: string;
      role_code: number | string;
    };
    "Unit": Record<string, never>;
    "UserSummaryDto": {
      id: string;
      email: string;
      full_name: string;
      is_super_admin: boolean;
    };
  };
}

export interface paths {
  "/auth/me": {
    get: {
      responses: {
        "200": components["schemas"]["MeResponseDto"];
        "401": components["schemas"]["Unit"];
      };
    };
  };
  "/auth/active-org": {
    post: {
      requestBody: components["schemas"]["SwitchOrgRequest"];
      responses: {
        "200": components["schemas"]["SwitchOrgResponseDto"];
        "401": components["schemas"]["Unit"];
        "403": components["schemas"]["ErrorResponseDto"];
      };
    };
  };
  "/": {
    get: {
      responses: {
        "200": string;
      };
    };
  };
  "/my-transfers": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/audit/scan": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/admin/dashboard": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/transfers/new": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/transfers/history": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/admin/inventory": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/admin/holders": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/admin/audits": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/super-admin/organizations": {
    get: {
      responses: {
        "200": components["schemas"]["RouteSummaryDto"];
      };
    };
  };
  "/api/navbar": {
    get: {
      responses: {
        "200": components["schemas"]["NavbarDto"];
      };
    };
  };
}

export type ErrorResponseDto = components["schemas"]["ErrorResponseDto"];
export type FSharpOptionOfstring = components["schemas"]["FSharpOptionOfstring"];
export type MeResponseDto = components["schemas"]["MeResponseDto"];
export type NavItemDto = components["schemas"]["NavItemDto"];
export type NavbarDto = components["schemas"]["NavbarDto"];
export type OrgMembershipDto = components["schemas"]["OrgMembershipDto"];
export type RouteSummaryDto = components["schemas"]["RouteSummaryDto"];
export type SwitchOrgRequest = components["schemas"]["SwitchOrgRequest"];
export type SwitchOrgResponseDto = components["schemas"]["SwitchOrgResponseDto"];
export type Unit = components["schemas"]["Unit"];
export type UserSummaryDto = components["schemas"]["UserSummaryDto"];
