/* Auto-generated from OpenAPI spec — do not edit manually */

export interface components {
  schemas: {
    "LoginPageDto": {
      page: string;
      error: string;
    };
  };
}

export interface paths {
  "/login": {
    get: {
      responses: {
        "200": components["schemas"]["LoginPageDto"];
      };
    };
  };
}

export type LoginPageDto = components["schemas"]["LoginPageDto"];
