// SPDX-License-Identifier: MIT
import { api } from "../api/client";

export interface PlanItemLists {
  whitelist: string[];
  blacklist: string[];
}

const LISTS_KEY = "planner.lists";
/** v2: logs left the whitelist (the old default, every Farming product, had the tree plots' logs). */
const LISTS_VERSION = 2;

export function loadLists(): PlanItemLists | undefined {
  try {
    const raw = localStorage.getItem(LISTS_KEY);
    if (!raw) return undefined;
    const p = JSON.parse(raw) as { v?: unknown; whitelist?: unknown; blacklist?: unknown };
    const ids = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : []);
    let whitelist = ids(p.whitelist);
    // Lists saved before v2: take the logs off (they come from Woodcutting or the tree plots now).
    if (typeof p.v !== "number" || p.v < 2) whitelist = whitelist.filter((id) => !/^MelvorBase:\w*Log$/.test(id));
    return { whitelist, blacklist: ids(p.blacklist) };
  } catch {
    return undefined;
  }
}

export function saveLists(state: PlanItemLists) {
  try {
    localStorage.setItem(LISTS_KEY, JSON.stringify({ v: LISTS_VERSION, whitelist: state.whitelist, blacklist: state.blacklist }));
  } catch {
    /* kept for this session */
  }
}
/** Adding to one list moves an item off the other. */
export function updateLists(state: PlanItemLists, patch: Partial<PlanItemLists>): PlanItemLists {
  let whitelist = patch.whitelist ?? state.whitelist;
  let blacklist = patch.blacklist ?? state.blacklist;
  if (patch.whitelist) blacklist = blacklist.filter((id) => !whitelist.includes(id));
  else if (patch.blacklist) whitelist = whitelist.filter((id) => !blacklist.includes(id));
  return { whitelist, blacklist };
}

export async function defaultLists(): Promise<PlanItemLists> {
  const d = await api.planListDefaults();
  return { whitelist: d.whitelist.map((r) => r.id), blacklist: d.blacklist.map((r) => r.id) };
}
