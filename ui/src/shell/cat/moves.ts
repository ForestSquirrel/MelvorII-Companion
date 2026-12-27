// SPDX-License-Identifier: MIT
/**
 * The cat's moves, read from cat.json (frames live in cat.png; see README.md). Nothing here is art: this file only
 * types the manifest and resolves its references, failing loudly at load if one points nowhere.
 */
import manifest from "./cat.json";

/** How the action's game icon reacts while the cat works it (CSS animation on the prop). */
export type PropAnim = "hit-late" | "hit-mid" | "bob" | "tap";

export interface Move {
  id: string;
  /** Row of cat.png holding this move's cells. */
  row: number;
  /** Columns of that row, in play order (a column may repeat). */
  frames: number[];
  /** Cycle length, ms. */
  ms: number;
  /** "loop": repeats until the picker moves on; "once": plays `times` cycles and holds the last frame. */
  play: "loop" | "once";
  times?: number;
  /** Every Nth cycle plays `hit` (the same frames with the effect pixel) instead of `frames`. */
  hitEvery?: number;
  hit?: number[];
  /** Units the cat has moved forward when the move ends (pounce). */
  advance?: number;
  /** A glyph drawn over the move on its own CSS loop (sleep's rising "z"). */
  glyph?: string;
  prop?: PropAnim;
}

/** A move as the picker hands it out: with how long to hold it, or as a roaming walk. */
export interface Pick {
  move: Move;
  /** Loop moves: held for a random time in this range (ms). */
  hold?: readonly [number, number];
  /** Roaming: the scene walks the cat somewhere with this move. */
  roam?: boolean;
}

export interface IdleEntry extends Pick {
  weight: number;
  /** Don't pick it again within this long (ms). */
  cooldownMs?: number;
}

interface RawMove {
  row: number;
  frames: number[];
  ms: number;
  play?: string;
  times?: number;
  hitEvery?: number;
  hit?: number[];
  advance?: number;
  glyph?: string;
  prop?: string;
}

interface RawPick {
  move: string;
  hold?: number[];
  times?: number;
  roam?: boolean;
  weight?: number;
  cooldownMs?: number;
}

const PROPS: readonly string[] = ["hit-late", "hit-mid", "bob", "tap"];

export const SHEET = manifest.sheet;

const moves: Record<string, Move> = {};
for (const [id, raw] of Object.entries(manifest.moves as Record<string, RawMove>)) {
  if (raw.prop && !PROPS.includes(raw.prop)) throw new Error(`cat.json: move "${id}" has unknown prop "${raw.prop}"`);
  moves[id] = {
    id,
    row: raw.row,
    frames: raw.frames,
    ms: raw.ms,
    play: raw.play === "once" ? "once" : "loop",
    times: raw.times,
    hitEvery: raw.hitEvery,
    hit: raw.hit,
    advance: raw.advance,
    glyph: raw.glyph,
    prop: raw.prop as PropAnim | undefined,
  };
}

function move(id: string, where: string): Move {
  const m = moves[id];
  if (!m) throw new Error(`cat.json: ${where} names move "${id}", which isn't in "moves"`);
  return m;
}

function pick(raw: RawPick, where: string): Pick {
  let m = move(raw.move, where);
  // `times` on a pick plays a loop move a set number of cycles instead (a break's groom).
  if (raw.times) m = { ...m, play: "once", times: raw.times };
  return {
    move: m,
    hold: raw.hold ? [raw.hold[0], raw.hold[1]] : undefined,
    roam: raw.roam,
  };
}

export const MOVES: Readonly<Record<string, Move>> = moves;
export const GLYPHS: Readonly<Record<string, { row: number; col: number }>> = manifest.glyphs;
for (const m of Object.values(moves)) {
  if (m.glyph && !GLYPHS[m.glyph]) throw new Error(`cat.json: move "${m.id}" uses unknown glyph "${m.glyph}"`);
}

/** Weighted idle table (sleep and the easter egg are picked by rule, not weight). */
export const IDLE: IdleEntry[] = (manifest.idle as RawPick[]).map((raw, i) => ({
  ...pick(raw, `idle[${i}]`),
  weight: raw.weight ?? 1,
  cooldownMs: raw.cooldownMs,
}));
export const SLEEP: Pick = pick(manifest.sleep as RawPick, "sleep");
/** Easter egg (~1 in 300 idle picks). */
export const CHASE: Pick = pick(manifest.chase as RawPick, "chase");
/** Played right after waking up. */
export const WAKE: Pick = pick({ move: manifest.wake }, "wake");
/** Short breaks while working, played once in place. */
export const BREAKS: Pick[] = (manifest.breaks as RawPick[]).map((raw, i) => {
  const p = pick(raw, `breaks[${i}]`);
  return { ...p, move: { ...p.move, play: "once" } };
});
export const WALK: Move = move("walk", "the scene's walk");
/** Shown until the first idle pick. */
export const SIT: Pick = IDLE.find((e) => e.move.id === "sit") ?? { move: WALK };

const SKILLS: Record<string, string> = manifest.skills;
const COMBAT_SKILLS = new Set(manifest.combatSkills);
const COMBAT_STYLES: Record<string, string> = manifest.combatStyles;
for (const [skill, id] of Object.entries(SKILLS)) move(id, `skills.${skill}`);
for (const [style, id] of Object.entries(COMBAT_STYLES)) move(id, `combatStyles.${style}`);
move(manifest.otherSkills, "otherSkills");

/** Active skill → work move. Combat skills follow the save's combat style (melee when unknown). */
export function workForSkill(skill: string | undefined, combatStyle?: string): Move | null {
  const key = skill?.trim().toLowerCase();
  if (!key) return null;
  if (COMBAT_SKILLS.has(key)) {
    const style = combatStyle?.toLowerCase() ?? "melee";
    return moves[COMBAT_STYLES[style] ?? COMBAT_STYLES.melee];
  }
  return moves[SKILLS[key] ?? manifest.otherSkills];
}
