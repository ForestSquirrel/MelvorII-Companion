import { useEffect, useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { FoodSourceKey } from "../api/types";

/**
 * The player's Food → Sources list: item id → source key. Seeded from the host's default list
 * (Defaults/food-sources.json) the first time and reset to it; an item off the list takes its fastest way.
 * undefined: not seeded yet (requests then use the host's defaults).
 */
export type FoodSourceList = Record<string, FoodSourceKey>;

/** The picker's value for "not on the list": the item takes its fastest way. */
export const FASTEST: FoodSourceKey = "fastest";

const KEY = "food.sources";
const VERSION = 2;

function load(): FoodSourceList | undefined {
  try {
    const raw = localStorage.getItem(KEY);
    const p = raw
      ? (JSON.parse(raw) as { v?: unknown; list?: unknown })
      : undefined;
    // v1 kept only changes over a preset: dropped, the list is seeded again.
    if (!p || p.v !== VERSION || typeof p.list !== "object" || !p.list)
      return undefined;
    return Object.fromEntries(
      Object.entries(p.list as Record<string, unknown>).filter(
        (e): e is [string, string] => typeof e[1] === "string",
      ),
    );
  } catch {
    return undefined;
  }
}

let list = load();
const listeners = new Set<() => void>();

function set(next: FoodSourceList) {
  list = next;
  try {
    localStorage.setItem(KEY, JSON.stringify({ v: VERSION, list }));
  } catch {
    /* kept for this session */
  }
  listeners.forEach((l) => l());
}

let seeding: Promise<void> | undefined;

/** Replaces the list with the host's default one. */
export function resetFoodSources(): Promise<void> {
  return api.foodSourceDefaults().then(set);
}

/** Seeds the list from the defaults the first time (nothing stored yet); no-op afterwards. */
function ensureFoodSources(): Promise<void> {
  if (list) return Promise.resolve();
  seeding ??= resetFoodSources().finally(() => (seeding = undefined));
  return seeding;
}

/** Sets an item's source; FASTEST takes it off the list. */
export function setFoodSource(itemId: string, key: FoodSourceKey) {
  const next = { ...(list ?? {}) };
  if (key === FASTEST) delete next[itemId];
  else next[itemId] = key;
  set(next);
}

/** The list (seeding it from the defaults when needed); undefined until seeded. */
export function useFoodSources(
  hostConnected = true,
): FoodSourceList | undefined {
  useEffect(() => {
    if (hostConnected) ensureFoodSources().catch(() => undefined);
  }, [hostConnected]);
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => list,
  );
}

/** A stable cache key for a fetch made with this list. */
export function foodSourcesKey(l: FoodSourceList | undefined): string {
  if (!l) return "defaults";
  return Object.keys(l)
    .sort()
    .map((k) => `${k}=${l[k]}`)
    .join(",");
}
