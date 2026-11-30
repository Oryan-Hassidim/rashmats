/* Auto-generated from OpenAPI spec — do not edit manually */

export interface components {
  schemas: {
    "RelocateSummaryDto": {
      screen: string;
      organization: string;
      role: string;
      user: string;
    };
  };
}

export interface paths {
  "/items/relocate": {
    get: {
      responses: {
        "200": components["schemas"]["RelocateSummaryDto"];
      };
    };
  };
}

export type RelocateSummaryDto = components["schemas"]["RelocateSummaryDto"];
