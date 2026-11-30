import { customElement, FASTElement, html } from "@microsoft/fast-element";
import "../../shared/components/app-navbar.ts";
import { RelocatePageViewModel } from "./relocate.vm.ts";

const template = html<RelocatePage>`
  <app-navbar></app-navbar>
  <main>
    <header>
      <h1>Quick Relocate</h1>
    </header>
    <search>
      <label>
        Barcode
        <input
          type="text"
          :value="${(x) => x.vm.barcode}"
          @input="${(x, c) =>
            x.vm.setBarcode((c.event.target as HTMLInputElement).value)}"
        />
      </label>
    </search>
  </main>
`;

@customElement({
  name: "relocate-page",
  template,
  shadowOptions: null,
})
export class RelocatePage extends FASTElement {
  readonly vm = new RelocatePageViewModel();
}
