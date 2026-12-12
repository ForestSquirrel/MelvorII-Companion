/** Top bar cat: colours and the pixel-rect primitive. 16-unit grid, 2 px per unit (see TOPBAR_CAT_REVAMP.md §0). */

/** x, y, w, h, colour (units). */
export type Px = readonly [number, number, number, number, string];

export const OUTLINE = "#24160f";
export const FUR = "#f0902f";
export const STRIPE = "#c4651d";
export const CREAM = "#ffe3b5";
export const PINK = "#f49aa6";
export const EYE = "#14100c";
export const WOOD = "#8b5a2b";
export const STEEL = "#c3cad6";
export const STEEL_DARK = "#7d8796";
export const BLADE = "#e6ebf2";
export const GOLD = "#e0b25a";
export const LINE = "#8f9bb0";
export const BOBBER = "#e36d6d";
export const WATER = "#7aa2f7";
export const SPARK = "#ffd76a";
/** Herblore liquid. */
export const POTION = "#6fcf7a";
/** Runecrafting rune, bright pulse. */
export const RUNE_GLOW = "#b9ccff";
/** The theme's accent: the sprite sets `color: var(--accent)`, rects fill with currentColor. */
export const ACCENT = "currentColor";
/** December hat: deeper than the bobber red so it stands out from the pink inner ears. */
export const HAT = "#d23c3c";
/** Sleep "z". */
export const GLYPH = "#c9d4e6";

export const f = (
  x: number,
  y: number,
  w: number,
  h: number,
  c: string = FUR,
): Px => [x, y, w, h, c];

export const dot = (x: number, y: number, c: string): Px => [x, y, 1, 1, c];

/** Moves every rect by (dx, dy). */
export function shift(list: readonly Px[], dx: number, dy: number): Px[] {
  if (!dx && !dy) return [...list];
  return list.map(([x, y, w, h, c]) => [x + dx, y + dy, w, h, c] as const);
}
