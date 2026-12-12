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

function overlap(a: Rect, b: Rect): number {
  const w = Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x);
  const h = Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y);
  return w > 0 && h > 0 ? w * h : 0;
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
 * One bubble beside one target (nothing else to avoid): its preferred side, else the first that fits in the window.
 */
export function placeOne(t: LayoutTarget, view: { w: number; h: number }): Placed {
  return layoutBubbles([t], view)[0];
}

/**
 * Places every bubble next to its target without covering other bubbles, targets or `obstacles` (the footer) where it
 * can. Smallest targets first (a nav button has few good spots, a big panel many), each trying its preferred side,
 * then the others, then inside itself; the spot covering the least (bubbles and obstacles count most) wins. Then a
 * few passes let each bubble move again now that it knows where all the others went (a bubble that took the only
 * free spot of a neighbour moves aside when it has another).
 */
export function layoutBubbles(targets: LayoutTarget[], view: { w: number; h: number }, obstacles: Rect[] = []): Placed[] {
  const ordered = [...targets].sort((a, b) => a.rect.w * a.rect.h - b.rect.w * b.rect.h || a.rect.y - b.rect.y || a.rect.x - b.rect.x);
  const spots = ordered.map((t) => candidates(t, view));
  const chosen: ({ box: Rect; side: HelpSide | "inside" } | undefined)[] = ordered.map(() => undefined);

  const cost = (i: number, c: { box: Rect; rank: number }) => {
    const t = ordered[i];
    let score = c.rank;
    chosen.forEach((o, j) => {
      if (o && j !== i) score += overlap(c.box, o.box) * 10;
    });
    for (const o of obstacles) score += overlap(c.box, o) * 10;
    // Covering its own target hides what it explains: as bad as covering a bubble.
    for (const o of targets) score += overlap(c.box, o.rect) * (o === t ? 10 : 3);
    return score;
  };
  const choose = (i: number) => {
    let best: { c: (typeof spots)[number][number]; score: number } | undefined;
    for (const c of spots[i]) {
      const score = cost(i, c);
      if (!best || score < best.score) best = { c, score };
      if (score === c.rank) break; // nothing covered: the earliest such spot is the one we want
    }
    chosen[i] = { box: best!.c.box, side: best!.c.side };
    return best!.score;
  };

  ordered.forEach((_, i) => choose(i));
  for (let pass = 0; pass < 4; pass++) {
    let moved = false;
    ordered.forEach((_, i) => {
      const before = chosen[i]!.box;
      choose(i);
      if (chosen[i]!.box !== before) moved = true;
    });
    if (!moved) break;
  }

  return ordered.map((t, i) => {
    const b = chosen[i]!;
    const r = t.rect;
    const arrow =
      b.side === "top" || b.side === "bottom"
        ? clamp(r.x + r.w / 2 - b.box.x, ARROW_INSET, b.box.w - ARROW_INSET)
        : clamp(r.y + r.h / 2 - b.box.y, ARROW_INSET, b.box.h - ARROW_INSET);
    return { key: t.key, box: b.box, side: b.side, arrow };
  });
}
