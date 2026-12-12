import { CROUCHED, PLANTED, WALK, lie, sit, sitIdle, stand, type Frame } from "./bodies";
import { CREAM, f, dot } from "./palette";
import {
  ATTACK,
  BREW,
  CAST,
  CAST_DIP,
  COOK,
  CRAFT,
  FIRE,
  GAZE,
  HAMMER,
  HAMMER_SPARK,
  HOP,
  MAGIC,
  RANGED,
  RUNE,
  SNEAK,
  SWING,
  SWING_CHIP,
  WHITTLE,
} from "./tools";

/** How the action's game icon reacts while the cat works it (CSS animation on the prop). */
export type PropAnim = "hit-late" | "hit-mid" | "bob" | "tap";

export interface Move {
  id: string;
  /** 2–4 frames (the cycle). */
  frames: Frame[];
  /** Cycle length, ms. */
  ms: number;
  /** "loop": repeats until the picker moves on; "once": plays `times` cycles and holds the last frame. */
  play: "loop" | "once";
  times?: number;
  /** Idle moves: pick weight, and how long a loop move is held (ms, min–max). */
  weight?: number;
  hold?: readonly [number, number];
  /** Don't pick it again within this long (ms). */
  cooldownMs?: number;
  /** Every Nth cycle shows `hit` (same frames with the effect pixel) instead of `frames`. */
  hitEvery?: number;
  hit?: Frame[];
  /** Units the cat has moved forward when the move ends (pounce). */
  advance?: number;
  /** Sleep: the rising "z". */
  glyph?: "z";
  prop?: PropAnim;
}

// ---------- Idle (no active action) ----------

/** Roaming: a walk to a random spot. No frames of its own: the scene walks the cat with WALK. */
export const ROAM: Move = { id: "roam", frames: WALK, ms: 600, play: "loop", weight: 5 };

export const SIT: Move = {
  id: "sit",
  // The tail tip flicks once a cycle.
  frames: [sitIdle(), sitIdle(), sitIdle(), sitIdle({ tail: 1 })],
  ms: 4000,
  play: "loop",
  weight: 4,
  hold: [5000, 12000],
};

const GROOM_UP = sit({
  sil: [f(10, 8, 1, 3), f(11, 7, 2, 1), f(13, 6, 1, 2)],
  det: [dot(13, 6, CREAM)],
  face: "shut",
});
const GROOM: Move = {
  id: "groom",
  frames: [GROOM_UP, sitIdle()],
  ms: 1200,
  play: "loop",
  weight: 2,
  hold: [3600, 6000],
  cooldownMs: 30_000,
};

const STRETCH: Move = {
  id: "stretch",
  frames: [
    stand({ legs: { sil: [f(3, 12, 1, 3), f(5, 12, 1, 3), f(8, 13, 1, 2), f(10, 13, 1, 2)], det: [dot(3, 14, CREAM), dot(5, 14, CREAM), dot(8, 14, CREAM), dot(10, 14, CREAM)] }, front: 1, head: 1, tail: -1 }),
    stand({ legs: PLANTED }),
  ],
  ms: 2400,
  play: "once",
  weight: 1,
  cooldownMs: 60_000,
};

const YAWN: Move = {
  id: "yawn",
  frames: [sitIdle({ face: "yawn" }), sitIdle({ face: "yawn" }), sitIdle()],
  ms: 2400,
  play: "once",
  weight: 1,
  cooldownMs: 60_000,
};

const LOOK: Move = {
  id: "look",
  frames: [sitIdle({ face: "front" }), sitIdle({ face: "front" }), sitIdle()],
  ms: 3600,
  play: "once",
  weight: 1,
  cooldownMs: 40_000,
};

const POUNCE: Move = {
  id: "pounce",
  frames: [
    stand({ legs: CROUCHED, body: 1, tail: 1 }),
    stand({ legs: { sil: [f(3, 12, 1, 2), f(5, 12, 1, 2), f(8, 12, 1, 2), f(10, 12, 1, 2)], det: [] }, dx: 1, dy: -1 }),
    stand({ legs: PLANTED, dx: 2 }),
  ],
  ms: 900,
  play: "once",
  weight: 0.4,
  cooldownMs: 90_000,
  advance: 2,
};

export const SLEEP: Move = {
  id: "sleep",
  frames: [lie(), lie(true)],
  ms: 3200,
  play: "loop",
  hold: [60_000, 120_000],
  glyph: "z",
};

/** Easter egg (~1 in 300 idle picks): chasing its own tail. */
export const CHASE: Move = {
  id: "chase",
  frames: [sitIdle(), sitIdle({ mirror: true }), sitIdle(), sitIdle({ mirror: true })],
  ms: 1000,
  play: "once",
  times: 3,
};

/** Weighted idle table (sleep and the easter egg are picked by rule, not weight). */
export const IDLE_MOVES: Move[] = [ROAM, SIT, GROOM, STRETCH, YAWN, LOOK, POUNCE];
/** Short breaks while working (played once, in place, then the cat goes back to work). */
export const BREAK_MOVES: Move[] = [
  { ...GROOM, play: "once", times: 3 },
  LOOK,
  STRETCH,
  YAWN,
];
/** Played right after waking up. */
export const WAKE = STRETCH;

// ---------- Work (an active action) ----------

export const WORK: Record<string, Move> = {
  swing: { id: "swing", frames: SWING, hit: SWING_CHIP, hitEvery: 4, ms: 900, play: "loop", prop: "hit-late" },
  attack: { id: "attack", frames: ATTACK, ms: 1000, play: "loop", prop: "hit-mid" },
  ranged: { id: "ranged", frames: RANGED, ms: 1500, play: "loop", prop: "hit-late" },
  magic: { id: "magic", frames: MAGIC, ms: 1200, play: "loop", prop: "hit-mid" },
  cast: { id: "cast", frames: CAST, hit: CAST_DIP, hitEvery: 3, ms: 1800, play: "loop", prop: "bob" },
  craft: { id: "craft", frames: CRAFT, ms: 700, play: "loop", prop: "tap" },
  gaze: { id: "gaze", frames: GAZE, ms: 1500, play: "loop" },
  hammer: { id: "hammer", frames: HAMMER, hit: HAMMER_SPARK, hitEvery: 2, ms: 900, play: "loop", prop: "hit-late" },
  cook: { id: "cook", frames: COOK, ms: 1500, play: "loop", prop: "bob" },
  fire: { id: "fire", frames: FIRE, ms: 900, play: "loop" },
  brew: { id: "brew", frames: BREW, ms: 1500, play: "loop", prop: "bob" },
  whittle: { id: "whittle", frames: WHITTLE, ms: 1500, play: "loop", prop: "tap" },
  rune: { id: "rune", frames: RUNE, ms: 1600, play: "loop", prop: "bob" },
  sneak: { id: "sneak", frames: SNEAK, ms: 2400, play: "loop" },
  hop: { id: "hop", frames: HOP, ms: 1600, play: "loop" },
};

/** Active skill → work move. Skills not listed use "craft"; combat and slayer follow the combat style. */
const SKILL_WORK: Record<string, string> = {
  woodcutting: "swing",
  mining: "swing",
  farming: "swing",
  fishing: "cast",
  astrology: "gaze",
  summoning: "gaze",
  magic: "gaze",
  smithing: "hammer",
  cooking: "cook",
  firemaking: "fire",
  herblore: "brew",
  fletching: "whittle",
  crafting: "craft",
  beastcrafting: "craft",
  runecrafting: "rune",
  thieving: "sneak",
  hunting: "sneak",
  agility: "hop",
};

const COMBAT_SKILLS = new Set(["combat", "slayer"]);

export function workForSkill(skill: string | undefined, combatStyle?: string): Move | null {
  if (!skill) return null;
  const key = skill.trim().toLowerCase();
  if (!key) return null;
  if (COMBAT_SKILLS.has(key)) {
    const style = combatStyle?.toLowerCase();
    return WORK[style === "ranged" ? "ranged" : style === "magic" ? "magic" : "attack"];
  }
  return WORK[SKILL_WORK[key] ?? "craft"];
}
