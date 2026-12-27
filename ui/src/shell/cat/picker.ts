// SPDX-License-Identifier: MIT
import { BREAKS, CHASE, IDLE, SLEEP, WAKE, type Pick } from "./moves";

/** Idle this long (no active action) and the cat falls asleep. */
export const SLEEP_AFTER_MS = 3 * 60_000;
/** Working this long (ms, min–max) before a short break. */
export const WORK_BEFORE_BREAK: readonly [number, number] = [20_000, 40_000];
const EASTER_EGG_CHANCE = 1 / 300;

export interface PickerMemory {
  /** Last move picked. */
  last?: string;
  /** When each idle move was last picked (ms). */
  usedAt: Record<string, number>;
  /** Woke up just now: the next pick is a stretch. */
  justWoke?: boolean;
}

export interface IdleContext {
  now: number;
  /** When the cat went idle (no action) or last woke up. */
  idleSince: number;
  /** The save isn't synced: sleep until it is. */
  syncLost: boolean;
  rand?: () => number;
}

/** The next idle move: sleep by rule, else a weighted pick that respects cooldowns and doesn't repeat itself. */
export function pickIdle(mem: PickerMemory, ctx: IdleContext): Pick {
  const rand = ctx.rand ?? Math.random;
  let chosen: Pick;
  if (ctx.syncLost || ctx.now - ctx.idleSince >= SLEEP_AFTER_MS) {
    chosen = SLEEP;
  } else if (mem.justWoke) {
    chosen = WAKE;
  } else if (rand() < EASTER_EGG_CHANCE) {
    chosen = CHASE;
  } else {
    const ready = IDLE.filter(
      (e) =>
        (e.roam || e.move.id !== mem.last) &&
        ctx.now - (mem.usedAt[e.move.id] ?? -Infinity) >= (e.cooldownMs ?? 0),
    );
    const pool = ready.length ? ready : IDLE;
    const total = pool.reduce((s, e) => s + e.weight, 0);
    let r = rand() * total;
    chosen = pool.find((e) => (r -= e.weight) < 0) ?? pool[pool.length - 1];
  }
  mem.justWoke = false;
  mem.last = chosen.move.id;
  mem.usedAt[chosen.move.id] = ctx.now;
  return chosen;
}

/** A short break while working. */
export function pickBreak(mem: PickerMemory, rand: () => number = Math.random): Pick {
  const choices = BREAKS.filter((b) => b.move.id !== mem.last);
  const chosen = choices[Math.floor(rand() * choices.length)] ?? BREAKS[0];
  mem.last = chosen.move.id;
  return chosen;
}

export function between([min, max]: readonly [number, number], rand: () => number = Math.random): number {
  return min + rand() * (max - min);
}

/** How long a pick is shown: once-moves for their cycles, loops for a random time in their hold range. */
export function holdFor({ move, hold }: Pick, rand: () => number = Math.random): number {
  if (move.play === "once") return move.ms * (move.times ?? 1);
  return hold ? between(hold, rand) : move.ms * 4;
}
