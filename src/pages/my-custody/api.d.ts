/* Auto-generated from OpenAPI spec — do not edit manually */

export interface components {
  schemas: {
    "MyCustodySummaryDto": {
      screen: string;
      organization: string;
      role: string;
      user: string;
    };
  };
}

export interface paths {
  "/my-custody": {
    get: {
      responses: {
        "200": components["schemas"]["MyCustodySummaryDto"];
      };
    };
  };
}

export type MyCustodySummaryDto = components["schemas"]["MyCustodySummaryDto"];
