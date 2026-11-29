import { API_BASE_URL } from "./config.ts";

export interface ApiError {
  status: number;
  code: string;
  message: string;
  isNetworkError: boolean;
}

export type Result<T, E = ApiError> =
  | { ok: true; data: T }
  | { ok: false; error: E };

function resolveUrl(url: string): string {
  if (API_BASE_URL && url.startsWith("/")) {
    return `${API_BASE_URL}${url}`;
  }
  return url;
}

async function request<T>(
  url: string,
  init: RequestInit = {},
): Promise<Result<T, ApiError>> {
  try {
    const response = await fetch(resolveUrl(url), {
      ...init,
      credentials: "include",
    });

    if (!response.ok) {
      return {
        ok: false,
        error: {
          status: response.status,
          code: `HTTP_${response.status}`,
          message: response.statusText || "Request failed",
          isNetworkError: false,
        },
      };
    }

    const data = (await response.json()) as T;
    return { ok: true, data };
  } catch (err) {
    return {
      ok: false,
      error: {
        status: 0,
        code: "NETWORK_ERROR",
        message: err instanceof Error ? err.message : "Network request failed",
        isNetworkError: true,
      },
    };
  }
}

export const httpClient = {
  get: <T>(url: string): Promise<Result<T, ApiError>> =>
    request<T>(url, { method: "GET" }),
  post: <T>(url: string, body?: unknown): Promise<Result<T, ApiError>> =>
    request<T>(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      ...(body !== undefined ? { body: JSON.stringify(body) } : {}),
    }),
  put: <T>(url: string, body?: unknown): Promise<Result<T, ApiError>> =>
    request<T>(url, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      ...(body !== undefined ? { body: JSON.stringify(body) } : {}),
    }),
  delete: <T>(url: string): Promise<Result<T, ApiError>> =>
    request<T>(url, { method: "DELETE" }),
};
