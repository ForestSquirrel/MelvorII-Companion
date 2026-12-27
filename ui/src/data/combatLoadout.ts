// SPDX-License-Identifier: MIT
import { useSyncExternalStore } from "react";
import type { CombatRequest } from "../api/types";

/**
 * The combat loadout, kept outside the screen so it survives switching screens; the combat
 * simulator's runs, finder and All enemies table all use the same gear.
 */
export interface CombatLoadoutState {
  /** "Current gear" or a saved loadout's name. */
  source: string;
  /** The gear was edited in the tool. */
  dirty: boolean;
  /** Worn items (slot → item) when they differ from the save's current gear; undefined = the save's. */
  equipment?: Record<string, string>;
  /** Stance, spell, prayers, imbuement, food chosen in the Combat sim (unset = as in the save). */
  setup: Omit<CombatRequest, "equipment">;
}

let state: CombatLoadoutState = { source: "Current gear", dirty: false, setup: {} };
const listeners = new Set<() => void>();

export function getCombatLoadout(): CombatLoadoutState {
  return state;
}

export function setCombatLoadout(patch: Partial<CombatLoadoutState>) {
  const next = { ...state, ...patch };
  if (JSON.stringify(next) === JSON.stringify(state)) return;
  state = next;
  for (const l of listeners) l();
}

export function useCombatLoadout(): CombatLoadoutState {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => state,
  );
}

/** The All enemies request (gear + fighting setup). */
export function combatRequestOf(s: CombatLoadoutState): CombatRequest {
  return { ...s.setup, equipment: s.equipment };
}
