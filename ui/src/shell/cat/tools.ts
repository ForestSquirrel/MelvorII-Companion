/**
 * Work poses: a body with a tool overlay (≤ 6×6 units, ≤ 2 colours) and at most a 1–3 px effect on one frame.
 * `hit` variants are the same frames with the effect, shown every Nth cycle (see Move.hitEvery).
 */
import {
  ARM_DET,
  ARM_SIL,
  CROUCHED,
  PLANTED,
  legs,
  sit,
  sitIdle,
  sitWorking,
  stand,
  type Frame,
} from "./bodies";
import {
  ACCENT,
  BLADE,
  BOBBER,
  GOLD,
  LINE,
  POTION,
  RUNE_GLOW,
  SPARK,
  STEEL,
  STEEL_DARK,
  WATER,
  WOOD,
  CREAM,
  dot,
  f,
  type Px,
} from "./palette";

const armed = (det: Px[], dx?: number): Frame =>
  stand({ legs: PLANTED, sil: ARM_SIL, det: [...ARM_DET, ...det], dx });

// Woodcutting / mining / farming: axe up, mid swing, strike (a chip flies every few swings).
const SWING_UP: Px[] = [f(15, 4, 1, 6, WOOD), f(16, 3, 2, 3, STEEL), dot(18, 4, STEEL_DARK)];
const SWING_MID: Px[] = [dot(15, 9, WOOD), dot(16, 8, WOOD), dot(17, 7, WOOD), f(17, 5, 2, 2, STEEL), f(19, 5, 1, 2, STEEL_DARK)];
const SWING_HIT: Px[] = [f(15, 10, 4, 1, WOOD), f(19, 9, 2, 3, STEEL)];
export const SWING = [armed(SWING_UP), armed(SWING_MID), armed(SWING_HIT)];
export const SWING_CHIP = [armed(SWING_UP), armed(SWING_MID), armed([...SWING_HIT, dot(21, 8, SPARK)])];

// Melee: sword raised, thrust (lunge), follow-through.
export const ATTACK = [
  armed([f(14, 9, 3, 1, GOLD), f(15, 2, 1, 7, BLADE)]),
  armed([f(15, 9, 1, 3, GOLD), f(16, 10, 4, 1, BLADE)], 1),
  armed([dot(15, 10, GOLD), dot(16, 11, BLADE), dot(17, 12, BLADE), dot(18, 13, BLADE)]),
];

// Ranged / magic hold their weapon one unit further out than the tool arm, clear of the face.
const LONG_ARM_SIL: Px[] = [f(11, 10, 5, 1)];
const LONG_ARM_DET: Px[] = [dot(15, 10, CREAM)];
const reaching = (det: Px[], dx?: number): Frame =>
  stand({ legs: PLANTED, sil: LONG_ARM_SIL, det: [...LONG_ARM_DET, ...det], dx });

// Ranged: bow (1×5 curve, 1 px string), draw, release with a 3 px arrow.
const BOW: Px[] = [dot(16, 7, WOOD), dot(17, 8, WOOD), dot(17, 9, WOOD), dot(17, 10, WOOD), dot(16, 11, WOOD)];
const STRING: Px[] = [f(16, 8, 1, 3, LINE)];
const STRING_DRAWN: Px[] = [dot(15, 8, LINE), dot(14, 9, LINE), dot(15, 10, LINE)];
export const RANGED = [
  reaching([...BOW, ...STRING]),
  reaching([...BOW, ...STRING_DRAWN]),
  reaching([...BOW, ...STRING, f(19, 9, 3, 1, STEEL)]),
];

// Magic (combat): staff with a tip that flares from spark to the theme's accent.
const STAFF: Px[] = [f(16, 6, 1, 6, WOOD)];
export const MAGIC = [
  reaching([...STAFF, dot(16, 5, SPARK)]),
  reaching([...STAFF, dot(16, 5, ACCENT), dot(18, 4, ACCENT)], 1),
];

// Smithing: hammer (1×3 handle, 2×2 head) raised, swinging, striking (a spark every other strike).
const HAMMER_UP: Px[] = [f(15, 7, 1, 3, WOOD), f(15, 5, 2, 2, STEEL)];
const HAMMER_MID: Px[] = [dot(15, 9, WOOD), dot(16, 8, WOOD), dot(17, 7, WOOD), f(18, 5, 2, 2, STEEL)];
const HAMMER_HIT: Px[] = [f(15, 10, 3, 1, WOOD), f(18, 9, 2, 2, STEEL)];
export const HAMMER = [armed(HAMMER_UP), armed(HAMMER_MID), armed(HAMMER_HIT)];
export const HAMMER_SPARK = [armed(HAMMER_UP), armed(HAMMER_MID), armed([...HAMMER_HIT, dot(20, 8, SPARK)])];

// Fishing: rod and line; every few casts the bobber dips with a splash.
const ROD: Px[] = [12, 13, 14, 15, 16, 17].map((x, i) => dot(x, 8 - i, WOOD));
const LINE_UP: Px[] = [...ROD, f(18, 4, 1, 8, LINE), dot(18, 12, BOBBER)];
const LINE_DIP: Px[] = [...ROD, f(18, 4, 1, 9, LINE), dot(18, 13, BOBBER), dot(17, 14, WATER), dot(19, 14, WATER)];
export const CAST = [sitWorking(LINE_UP), sitWorking(LINE_UP), sitWorking(LINE_UP)];
export const CAST_DIP = [sitWorking(LINE_UP), sitWorking(LINE_DIP), sitWorking(LINE_UP)];

// Crafting (and every skill without its own pose): tapping an item with a small hammer.
export const CRAFT = [
  sitWorking([dot(12, 8, WOOD), dot(13, 7, WOOD), f(13, 5, 3, 2, STEEL_DARK)]),
  sitWorking([f(12, 9, 2, 1, WOOD), f(14, 8, 2, 3, STEEL_DARK), dot(17, 7, SPARK), dot(17, 10, SPARK)]),
];

// Astrology: sitting, watching stars twinkle.
export const GAZE = [
  sitIdle({ det: [dot(15, 2, SPARK), dot(19, 6, SPARK)] }),
  sitIdle({ det: [dot(17, 0, SPARK), dot(15, 5, SPARK)] }),
  sitIdle({ det: [dot(19, 2, SPARK), dot(17, 4, SPARK)] }),
];

// Cooking: stirring a pot (4×2) with a spoon; steam rises.
const POT: Px[] = [f(13, 12, 4, 2, STEEL_DARK)];
const SPOON_A: Px[] = [dot(12, 10, WOOD), dot(13, 11, WOOD)];
const SPOON_B: Px[] = [dot(12, 9, WOOD), dot(13, 10, WOOD), dot(14, 11, WOOD)];
export const COOK = [
  sitWorking([...POT, ...SPOON_A]),
  sitWorking([...POT, ...SPOON_B]),
  sitWorking([...POT, ...SPOON_A, dot(15, 10, LINE), dot(16, 8, LINE)]),
];

// Firemaking: sitting by a small fire (3×2) that flickers by swapping its two colours.
export const FIRE = [
  sitIdle({ det: [f(14, 13, 3, 1, BOBBER), dot(15, 13, SPARK), dot(15, 12, SPARK)] }),
  sitIdle({ det: [f(14, 13, 3, 1, SPARK), dot(15, 13, BOBBER), dot(15, 12, BOBBER)] }),
];

// Herblore: holding a flask (glass + liquid); a bubble rises out of it.
const FLASK: Px[] = [dot(13, 7, STEEL), f(13, 8, 2, 2, STEEL), f(13, 9, 2, 1, POTION)];
const holding = (det: Px[]): Frame => sit({ sil: [f(10, 9, 3, 1)], det: [dot(12, 9, CREAM), ...FLASK, ...det] });
export const BREW = [holding([]), holding([dot(13, 6, POTION)]), holding([dot(14, 5, POTION)])];

// Fletching: whittling a stick (1×4 at an angle); a shaving falls.
const STICK: Px[] = [dot(12, 9, GOLD), dot(13, 8, GOLD), dot(14, 7, GOLD), dot(15, 6, GOLD)];
export const WHITTLE = [
  sitWorking(STICK),
  sitWorking([...STICK, dot(15, 9, WOOD)]),
  sitWorking([...STICK, dot(15, 12, WOOD)]),
];

// Runecrafting: a 2×2 rune in the paws, pulsing between two shades.
export const RUNE = [
  sitWorking([f(12, 7, 2, 2, WATER)]),
  sitWorking([f(12, 7, 2, 2, RUNE_GLOW)]),
];

// Thieving / hunting: a slow crouched creep, one unit forward and back.
export const SNEAK = [
  stand({ legs: legs([], [], [3, 10]), body: 1, tail: 1 }),
  stand({ legs: CROUCHED, body: 1, tail: 1 }),
  stand({ legs: legs([], [], [4, 9]), body: 1, tail: 1, dx: 1 }),
  stand({ legs: CROUCHED, body: 1, tail: 1, dx: 1 }),
];

// Agility: hop over a 3×2 hurdle (crouch, airborne, land), then back to the start for the next run.
const HURDLE: Px[] = [f(12, 13, 3, 1, WOOD), dot(12, 14, WOOD), dot(14, 14, WOOD)];
export const HOP = [
  stand({ legs: PLANTED, fixed: HURDLE }),
  stand({ legs: CROUCHED, body: 1, fixed: HURDLE }),
  stand({ legs: legs([], [3, 5, 8, 10]), dx: 2, dy: -2, fixed: HURDLE }),
  stand({ legs: legs([3, 5, 11, 12]), dx: 4, fixed: HURDLE }),
];

