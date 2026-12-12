import { GLYPH, f, type Px } from "./palette";

/** The sleep "z" (3×3 units), drawn at its own spot above the head and rising on its own CSS loop. */
export const Z_GLYPH: Px[] = [f(0, 0, 3, 1, GLYPH), f(1, 1, 1, 1, GLYPH), f(0, 2, 3, 1, GLYPH)];
/** Where the z starts (units, top-left), next to the sleeping head. */
export const Z_AT = [14, 5] as const;
