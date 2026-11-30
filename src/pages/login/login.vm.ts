import { observable } from "@microsoft/fast-element";

export class LoginPageViewModel {
  @observable errorMessage = "";

  init(): void {
    const params = new URLSearchParams(window.location.search);
    const error = params.get("error");
    if (error) {
      console.warn("[login] Auth error:", error);
      this.errorMessage = error;
    }
  }
}
