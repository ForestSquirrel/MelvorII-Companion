// SPDX-License-Identifier: MIT
import type { HelpSide } from "./helpText";

export interface Rect {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface LayoutTarget {
  key: string;
  rect: Rect;
  side?: HelpSide;
  /** The bubble's measured size. */
  size: { w: number; h: number };
}

export interface Placed {
  key: string;
  box: Rect;
  /** Where the arrow sits: on the bubble's edge facing the target (none when the bubble had to go inside it). */
  side: HelpSide | "inside";
  /** The arrow's offset along that edge, from the bubble's left (top/bottom) or top (left/right). */
  arrow: number;
}

const GAP = 12; // bubble ↔ target, room for the arrow
const MARGIN = 8; // bubble ↔ window edge
const ARROW_INSET = 16;
const ORDER: HelpSide[] = ["bottom", "top", "right", "left"];

export function overlaps(a: Rect, b: Rect): boolean {
  return Math.min(a.x + a.w, b.x + b.w) > Math.max(a.x, b.x) && Math.min(a.y + a.h, b.y + b.h) > Math.max(a.y, b.y);
}

const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, Math.max(lo, v)));

/** Bubble positions beside a target: on one side, centred on the target or aligned with either end, kept in the window. */
function candidates(t: LayoutTarget, view: { w: number; h: number }): { box: Rect; side: HelpSide | "inside"; rank: number }[] {
  const { rect: r, size } = t;
  const sides = t.side ? [t.side, ...ORDER.filter((s) => s !== t.side)] : ORDER;
  const out: { box: Rect; side: HelpSide | "inside"; rank: number }[] = [];
  const maxX = view.w - size.w - MARGIN;
  const maxY = view.h - size.h - MARGIN;
  sides.forEach((side, i) => {
    if (side === "bottom" || side === "top") {
      const y = side === "bottom" ? r.y + r.h + GAP : r.y - GAP - size.h;
      if (y < MARGIN || y > maxY) return;
      const xs = [r.x + r.w / 2 - size.w / 2, r.x, r.x + r.w - size.w];
      xs.forEach((x, j) => out.push({ box: { x: clamp(x, MARGIN, maxX), y, ...size }, side, rank: i * 3 + j }));
    } else {
      const x = side === "right" ? r.x + r.w + GAP : r.x - GAP - size.w;
      if (x < MARGIN || x > maxX) return;
      const ys = [r.y + r.h / 2 - size.h / 2, r.y, r.y + r.h - size.h];
      ys.forEach((y, j) => out.push({ box: { x, y: clamp(y, MARGIN, maxY), ...size }, side, rank: i * 3 + j }));
    }
  });
  // A target too big to put the bubble beside (a whole panel): inside its top-left corner.
  out.push({ box: { x: clamp(r.x + GAP, MARGIN, maxX), y: clamp(r.y + GAP, MARGIN, maxY), ...size }, side: "inside", rank: 100 });
  return out;
}

/**
 * One bubble beside one target: its preferred side, else the first side that fits in the window (`view`), centred on
 * the target or aligned with either end; inside the target's corner when nothing fits beside it.
 */
export function placeOne(t: LayoutTarget, view: { w: number; h: number }): Placed {
  const best = candidates(t, view).sort((a, b) => a.rank - b.rank)[0];
  const r = t.rect;
  const arrow =
    best.side === "top" || best.side === "bottom"
      ? clamp(r.x + r.w / 2 - best.box.x, ARROW_INSET, best.box.w - ARROW_INSET)
      : clamp(r.y + r.h / 2 - best.box.y, ARROW_INSET, best.box.h - ARROW_INSET);
  return { key: t.key, box: best.box, side: best.side, arrow };
}
