// SPDX-License-Identifier: MIT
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

/** A stable cache key for a fetch made with this list (and quick toggles). */
export function foodSourcesKey(
  l: FoodSourceList | undefined,
  t: Record<string, string> = {},
): string {
  const keyOf = (m: Record<string, string>) =>
    Object.keys(m)
      .sort()
      .map((k) => `${k}=${m[k]}`)
      .join(",");
  return `${l ? keyOf(l) : "defaults"}|${keyOf(t)}`;
}

/** Quick toggle modes: for every cooking ingredient from a skill, in the Full chain only (From bank keeps the list). */
export type FoodGroupMode = "fastest" | "free" | "none";

/** Skill id → mode; a skill not in it follows the list. */
export type FoodGroupToggles = Record<string, FoodGroupMode>;

/** The skills with a quick toggle. */
export const TOGGLE_GROUPS = [
  { id: "MelvorBase:Farming", name: "Farming" },
  { id: "MelvorBase:Ranching", name: "Ranching" },
] as const;

const TOGGLES_KEY = "food.sourceToggles";

function loadToggles(): FoodGroupToggles {
  try {
    const p = JSON.parse(localStorage.getItem(TOGGLES_KEY) ?? "{}") as Record<
      string,
      unknown
    >;
    return Object.fromEntries(
      Object.entries(p).filter(
        (e): e is [string, FoodGroupMode] =>
          e[1] === "fastest" || e[1] === "free" || e[1] === "none",
      ),
    );
  } catch {
    return {};
  }
}

let toggles = loadToggles();
const toggleListeners = new Set<() => void>();

/** Sets a skill's quick toggle; undefined: back to the list. */
export function setFoodGroupToggle(
  groupId: string,
  mode: FoodGroupMode | undefined,
) {
  const next = { ...toggles };
  if (mode === undefined) delete next[groupId];
  else next[groupId] = mode;
  toggles = next;
  try {
    localStorage.setItem(TOGGLES_KEY, JSON.stringify(toggles));
  } catch {
    /* kept for this session */
  }
  toggleListeners.forEach((l) => l());
}

export function useFoodGroupToggles(): FoodGroupToggles {
  return useSyncExternalStore(
    (l) => {
      toggleListeners.add(l);
      return () => toggleListeners.delete(l);
    },
    () => toggles,
  );
}
