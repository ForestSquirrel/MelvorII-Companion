import { BREAK_MOVES, CHASE, IDLE_MOVES, SLEEP, WAKE, type Move } from "./moves";

/** Idle this long (no active action) and the cat falls asleep. */
export const SLEEP_AFTER_MS = 3 * 60_000;
/** Working this long (ms, min–max) before a short break. */
export const WORK_BEFORE_BREAK: readonly [number, number] = [20_000, 40_000];
const EASTER_EGG_CHANCE = 1 / 300;

export interface PickerMemory {
  /** Last idle move picked. */
  last?: string;
  /** When each move was last picked (ms). */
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

function weighted(moves: Move[], rand: () => number): Move {
  const total = moves.reduce((s, m) => s + (m.weight ?? 0), 0);
  let r = rand() * total;
  for (const m of moves) {
    r -= m.weight ?? 0;
    if (r < 0) return m;
  }
  return moves[moves.length - 1];
}

/** The next idle move: sleep by rule, else a weighted pick that respects cooldowns and doesn't repeat itself. */
export function pickIdle(mem: PickerMemory, ctx: IdleContext): Move {
  const rand = ctx.rand ?? Math.random;
  let move: Move;
  if (ctx.syncLost || ctx.now - ctx.idleSince >= SLEEP_AFTER_MS) {
    move = SLEEP;
  } else if (mem.justWoke) {
    move = WAKE;
  } else if (rand() < EASTER_EGG_CHANCE) {
    move = CHASE;
  } else {
    const ready = IDLE_MOVES.filter(
      (m) =>
        (m.id === "roam" || m.id !== mem.last) &&
        ctx.now - (mem.usedAt[m.id] ?? -Infinity) >= (m.cooldownMs ?? 0),
    );
    move = weighted(ready.length ? ready : IDLE_MOVES, rand);
  }
  mem.justWoke = false;
  mem.last = move.id;
  mem.usedAt[move.id] = ctx.now;
  return move;
}

/** A short break while working. */
export function pickBreak(mem: PickerMemory, rand: () => number = Math.random): Move {
  const choices = BREAK_MOVES.filter((m) => m.id !== mem.last);
  const move = choices[Math.floor(rand() * choices.length)] ?? BREAK_MOVES[0];
  mem.last = move.id;
  return move;
}

export function between([min, max]: readonly [number, number], rand: () => number = Math.random): number {
  return min + rand() * (max - min);
}

/** How long a move is shown: once-moves for their cycles, loops for a random time in their hold range. */
export function holdFor(move: Move, rand: () => number = Math.random): number {
  if (move.play === "once") return move.ms * (move.times ?? 1);
  return move.hold ? between(move.hold, rand) : move.ms * 4;
}
