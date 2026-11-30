import { customElement, FASTElement, html, ViewTemplate } from "@microsoft/fast-element";
import "../../shared/components/app-navbar.ts";
import { MyCustodyPageViewModel } from "./my-custody.vm.ts";

const template :ViewTemplate<MyCustodyPage> = html`
  <app-navbar></app-navbar>
  <main>
    <header>
      <h1>My Custody</h1>
    </header>
    <nav aria-label="Custody view">
      <button type="button" @click="${(x) => x.vm.selectTab("serialized")}">
        Serialized
      </button>
      <button type="button" @click="${(x) => x.vm.selectTab("quantitative")}">
        Quantitative
      </button>
    </nav>
    <section>
      <p>Active tab: ${(x) => x.vm.activeTab}</p>
    </section>
  </main>
`;

@customElement({
  name: "my-custody-page",
  template,
  shadowOptions: null,
})
export class MyCustodyPage extends FASTElement {
  readonly vm = new MyCustodyPageViewModel();
}
