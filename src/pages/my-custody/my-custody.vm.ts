import { observable } from "@microsoft/fast-element";

export class MyCustodyPageViewModel {
  @observable activeTab: "serialized" | "quantitative" = "serialized";

  selectTab(tab: "serialized" | "quantitative"): void {
    this.activeTab = tab;
  }
}
