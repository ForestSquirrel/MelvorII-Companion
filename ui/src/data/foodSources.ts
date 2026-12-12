import { useSyncExternalStore } from "react";
import type { FoodSourceKey } from "../api/types";

/**
 * The user's Food → Sources choices: item id → source key, over the host's built-in preset. Only what the user picked
 * is kept, so a changed preset still reaches every item they left alone. "fastest" takes the preset's source off.
 */
export type FoodSourceChoices = Record<string, FoodSourceKey>;

export const FASTEST: FoodSourceKey = "fastest";

const KEY = "food.sources";

function load(): FoodSourceChoices {
  try {
    const raw = localStorage.getItem(KEY);
    const p = raw
      ? (JSON.parse(raw) as { v?: unknown; choices?: unknown })
      : undefined;
    if (!p || typeof p.choices !== "object" || p.choices === null) return {};
    return Object.fromEntries(
      Object.entries(p.choices as Record<string, unknown>).filter(
        (e): e is [string, string] => typeof e[1] === "string",
      ),
    );
  } catch {
    return {};
  }
}

let choices = load();
const listeners = new Set<() => void>();

function set(next: FoodSourceChoices) {
  choices = next;
  try {
    localStorage.setItem(KEY, JSON.stringify({ v: 1, choices }));
  } catch {
    /* kept for this session */
  }
  listeners.forEach((l) => l());
}

/** Sets an item's source; undefined drops the user's choice (back to the preset). */
export function setFoodSource(itemId: string, key: FoodSourceKey | undefined) {
  const next = { ...choices };
  if (key === undefined) delete next[itemId];
  else next[itemId] = key;
  set(next);
}

/** Drops every user choice: the preset again. */
export function resetFoodSources() {
  set({});
}

export function useFoodSources(): FoodSourceChoices {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => choices,
  );
}

/** A stable cache key for a fetch made with these choices. */
export function foodSourcesKey(c: FoodSourceChoices): string {
  return Object.keys(c)
    .sort()
    .map((k) => `${k}=${c[k]}`)
    .join(",");
}
