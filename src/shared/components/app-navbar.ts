import { customElement, FASTElement, html, observable, repeat, when } from "@microsoft/fast-element";
import { BACKEND_AUTH_ORIGIN } from "../api/config.ts";
import { httpClient } from "../api/http-client.ts";
import type {
  NavbarDto,
  NavItemDto,
  OrgMembershipDto,
  SwitchOrgRequest,
  SwitchOrgResponseDto,
} from "../api/schema.d.ts";
import "./app-navbar.css";

const LOGO_PATH = "/logo.svg";
const LOGOUT_URL = `${BACKEND_AUTH_ORIGIN}/auth/logout`;

export class AppNavbarViewModel {
  @observable data: NavbarDto | null = null;
  @observable isSwitchingOrg = false;

  async init(initialData: NavbarDto | null): Promise<void> {
    if (initialData) {
      this.data = initialData;
      return;
    }

    const res = await httpClient.get<NavbarDto>("/api/navbar");
    if (!res.ok) {
      console.warn("[app-navbar] Failed to load navbar:", res.error);
      if (res.error.status === 401) {
        window.location.replace("/login/");
      } else if (res.error.status === 403) {
        window.location.replace(`/login/?error=${encodeURIComponent(res.error.code)}`);
      }
      return;
    }

    this.data = res.data;
  }

  isCurrentPage(href: string): "page" | null {
    const current = window.location.pathname.replace(/\/+$/, "") || "/";
    const target = href.replace(/\/+$/, "") || "/";
    return current === target ? "page" : null;
  }

  async switchOrganization(orgId: string): Promise<void> {
    if (!this.data || !orgId || orgId === this.data.active_organization.id || this.isSwitchingOrg) {
      return;
    }

    this.isSwitchingOrg = true;
    const payload: SwitchOrgRequest = { org_id: orgId, org_slug: null };
    const res = await httpClient.post<SwitchOrgResponseDto>("/auth/active-org", payload);
    this.isSwitchingOrg = false;

    if (res.ok) {
      window.location.reload();
    }
  }
}

const template = html<AppNavbar>`
  <header dir="rtl">
    <a class="brand" href="/my-custody/">
      <img src="${LOGO_PATH}" alt="רשמ״ץ" />
    </a>

    ${when(
      (x) => x.vm.data !== null,
      html<AppNavbar>`
        <nav aria-label="ניווט ראשי">
          <ul>
            ${repeat(
              (x) => x.vm.data?.nav_items ?? [],
              html<NavItemDto, AppNavbar>`
                <li>
                  <a
                    href="${(item) => item.href}"
                    aria-current="${(item, ctx) => ctx.parent.vm.isCurrentPage(item.href)}"
                  >
                    ${(item) => item.label}
                  </a>
                </li>
              `,
            )}
          </ul>
        </nav>

        <div class="actions">
          ${when(
            (x) => (x.vm.data?.available_organizations.length ?? 0) > 0,
            html<AppNavbar>`
              <select
                aria-label="בחירת ארגון"
                :value="${(x) => x.vm.data?.active_organization.id ?? ""}"
                ?disabled="${(x) => x.vm.isSwitchingOrg}"
                @change="${(x, c) =>
                  x.vm.switchOrganization((c.event.target as HTMLSelectElement).value)}"
              >
                ${repeat(
                  (x) => x.vm.data?.available_organizations ?? [],
                  html<OrgMembershipDto>`
                    <option value="${(org) => org.id}">
                      ${(org) => `${org.name} (${org.role})`}
                    </option>
                  `,
                )}
              </select>
            `,
          )}
          <span>${(x) => x.vm.data?.user.full_name ?? ""}</span>
          <a href="${LOGOUT_URL}">התנתקות</a>
        </div>
      `,
    )}
  </header>
`;

@customElement({
  name: "app-navbar",
  template,
  shadowOptions: null,
})
export class AppNavbar extends FASTElement {
  @observable data: NavbarDto | null = null;
  readonly vm = new AppNavbarViewModel();

  dataChanged(_oldValue: NavbarDto | null, newValue: NavbarDto | null): void {
    if (newValue) {
      this.vm.data = newValue;
    }
  }

  override connectedCallback(): void {
    super.connectedCallback();
    void this.vm.init(this.data);
  }
}
