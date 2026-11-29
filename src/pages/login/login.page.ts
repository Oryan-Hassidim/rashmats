import { customElement, FASTElement, html, when } from "@microsoft/fast-element";
import { BACKEND_AUTH_ORIGIN } from "../../shared/api/config.ts";
import { LoginPageViewModel } from "./login.vm.ts";

const googleLoginUrl = `${BACKEND_AUTH_ORIGIN}/auth/login/google?return_to=${encodeURIComponent("/pages/my-custody/")}`;

const template = html<LoginPage>`
  <main>
    <section>
      <header>
        <h1>Rashmatz</h1>
      </header>
      ${when(
        (x) => x.vm.errorMessage.length > 0,
        html<LoginPage>`<p role="alert">${(x) => x.vm.errorMessage}</p>`,
      )}
      <a href="${googleLoginUrl}">Sign in with Google</a>
    </section>
  </main>
`;

@customElement({
  name: "login-page",
  template,
  shadowOptions: null,
})
export class LoginPage extends FASTElement {
  readonly vm = new LoginPageViewModel();

  override connectedCallback(): void {
    super.connectedCallback();
    this.vm.init();
  }
}
