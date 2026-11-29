const envBaseUrl = (import.meta.env["VITE_API_BASE_URL"] as string | undefined) ?? "";

/**
 * Base URL for `fetch` API requests:
 * - In dev: empty string so requests go through Vite's same-origin proxy (`/api`, `/auth`).
 * - In prod: `VITE_API_BASE_URL` (e.g. `https://api-rashmats.oryan.top`).
 */
export const API_BASE_URL = envBaseUrl.replace(/\/+$/, "");

/**
 * Origin for full-page OAuth browser redirects (`/auth/login/google`, `/auth/logout`):
 * - In dev: hits `http://localhost:5000` directly so Google's `redirect_uri` stays `http://localhost:5000/signin-google`.
 * - In prod: uses `VITE_API_BASE_URL` (`https://api-rashmats.oryan.top`).
 */
export const BACKEND_AUTH_ORIGIN =
  API_BASE_URL || (import.meta.env.DEV ? "http://localhost:5000" : "");
