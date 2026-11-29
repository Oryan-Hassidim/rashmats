import { observable } from "@microsoft/fast-element";

export class RelocatePageViewModel {
  @observable barcode = "";

  setBarcode(value: string): void {
    this.barcode = value;
  }
}
