import type { Node as PageNode } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { dayName, overdue } from "../days";
import { momentNow } from "./schema";
import type { PageHost } from "./sitting";
import { pictureSource } from "./urls";

// How the page editor draws what the page's own markup can't: pictures from where they may come from,
// and checklist lines with their box and their day.

/** A picture: from beside the page, or written into it. One on the web is never fetched. */
export class PictureView implements NodeView {
  dom: HTMLElement;
  constructor(node: PageNode, host: PageHost, page: string) {
    const src = node.attrs.src as string;
    const alt = node.attrs.alt as string;
    const source = pictureSource(page, src);
    const placeholder = (why: string) => {
      const box = document.createElement("span");
      box.className = "page-picture-missing";
      box.textContent = alt ? `${why}: ${alt}` : why;
      return box;
    };
    if (source?.kind === "path" || source?.kind === "embedded") {
      // Held in a box of its own, so a picture that can't be found can be said to be, in the same place.
      const frame = document.createElement("span");
      frame.className = "page-picture";
      const image = document.createElement("img");
      image.alt = alt;
      image.src = source.kind === "path" ? host.picture(page, src, source.path) : source.src;
      image.addEventListener("error", () => image.replaceWith(placeholder("Picture not found")), { once: true });
      frame.append(image);
      this.dom = frame;
    } else this.dom = placeholder("Picture from another website");
  }
  ignoreMutation(): boolean {
    return true;
  }
}

/** A checklist line whose day is being picked: where it is in the page as it is then, its day, and the button pressed. */
export interface Picking {
  at: () => number | undefined;
  day: string | null;
  anchor: HTMLElement;
}

const CALENDAR =
  '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" ' +
  'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M8 2v4"/><path d="M16 2v4"/>' +
  '<rect width="18" height="18" x="3" y="4" rx="2"/><path d="M3 10h18"/></svg>';

/**
 * A list item, with a box in front when it's on a checklist, ticked or not by clicking it while editing;
 * and after its words its day, or a button to give it one.
 */
export class ItemView implements NodeView {
  dom: HTMLLIElement;
  contentDOM: HTMLElement;
  private box: HTMLInputElement | null = null;
  private day: HTMLElement | null = null;
  constructor(
    private node: PageNode,
    private view: EditorView,
    private getPos: () => number | undefined,
    /** Opens the days to pick from, where the line can have one. */
    private pick: ((picking: Picking) => void) | null,
  ) {
    this.dom = document.createElement("li");
    if (node.attrs.checked === null) {
      this.contentDOM = this.dom;
      return;
    }
    const box = document.createElement("input");
    box.type = "checkbox";
    box.contentEditable = "false";
    box.setAttribute("aria-label", "Done");
    box.addEventListener("change", () => {
      const at = this.getPos();
      if (at === undefined || !this.view.editable) {
        box.checked = this.node.attrs.checked as boolean;
        return;
      }
      const done = box.checked ? momentNow() : null;
      this.view.dispatch(this.view.state.tr.setNodeMarkup(at, undefined, { ...this.node.attrs, checked: box.checked, done }));
    });
    this.box = box;
    this.contentDOM = document.createElement("div");
    this.dom.append(box, this.contentDOM);
    this.draw();
  }

  private draw() {
    if (!this.box) return;
    const done = this.node.attrs.checked as boolean;
    this.box.checked = done;
    this.box.disabled = !this.view.editable;
    // One class at a time: the editor puts its own on the line too.
    this.dom.classList.add("page-task");
    this.dom.classList.toggle("done", done);

    const day = this.node.attrs.day as string | null;
    const pick = this.view.editable ? this.pick : null;
    this.day?.remove();
    this.day = null;
    // Nothing to add to a line that's done already.
    if (day === null && (!pick || done)) return;
    const chip = document.createElement(pick ? "button" : "span");
    chip.contentEditable = "false";
    chip.className = day === null ? "page-day none" : `day-chip page-day${!done && overdue(day) ? " overdue" : ""}`;
    chip.innerHTML = CALENDAR;
    if (day !== null) chip.append(dayName(day));
    if (pick && chip instanceof HTMLButtonElement) {
      chip.type = "button";
      chip.title = day === null ? "Add a day" : "Change the day";
      // Keeps the cursor where it is in the page.
      chip.addEventListener("mousedown", (event) => event.preventDefault());
      chip.addEventListener("click", () => pick({ at: this.getPos, day: this.node.attrs.day as string | null, anchor: chip }));
    }
    this.day = chip;
    this.name();
    this.contentDOM.after(chip);
  }

  /** Says which line its day's button is for. */
  private name() {
    if (!(this.day instanceof HTMLButtonElement)) return;
    const day = this.node.attrs.day as string | null;
    const words = this.node.firstChild?.textContent.trim() ?? "";
    this.day.setAttribute("aria-label", [day === null ? "Add a day" : `Change the day, ${dayName(day)}`, words].filter(Boolean).join(": "));
  }

  update(node: PageNode): boolean {
    if (node.type !== this.node.type || (node.attrs.checked === null) !== (this.node.attrs.checked === null)) return false;
    const same = node.sameMarkup(this.node);
    this.node = node;
    if (same) this.name();
    else this.draw();
    return true;
  }
  stopEvent(event: Event): boolean {
    return event.target === this.box || (this.day?.contains(event.target as Node) ?? false);
  }
  ignoreMutation(mutation: ViewMutationRecord): boolean {
    if (!this.box) return false;
    // What's drawn around the line's words is this view's own doing.
    return mutation.target === this.box || mutation.target === this.dom || (this.day?.contains(mutation.target) ?? false);
  }
}
