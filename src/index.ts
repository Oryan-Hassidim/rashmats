import { httpClient } from "./shared/api/http-client.ts";
import type { MeResponseDto } from "./shared/api/schema.d.ts";

async function redirectByAuthState(): Promise<void> {
  const res = await httpClient.get<MeResponseDto>("/auth/me");
  window.location.replace(res.ok ? "/my-custody/" : "/login/");
}

void redirectByAuthState();
