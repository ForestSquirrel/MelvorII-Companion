// SPDX-License-Identifier: MIT
import type { IconPath, ItemSummary, StatInfo } from "../../api/types";

/** A [min, max] row keyed by a skill or stat id; an empty side is open-ended (X+, X−, X..Y). */
export interface RangeRow {
  key: string;
  min?: number;
  max?: number;
  /** Requirement rows: to equip/use the item (default) or to make it (recipe level). */
  kind?: "equip" | "make";
}

/** "Any skill": the row matches on the item's highest level requirement of any skill. */
export const ANY_SKILL = "*";

export type Tri = "any" | "yes" | "no";

/** Advanced item search state. Plain arrays/values so it can be kept across unmounts as-is. */
export interface AdvancedFilter {
  slots: string[];
  weaponTypes: string[];
  hands: "any" | "1h" | "2h";
  damageTypes: string[];
  elements: string[];
  tbCategories: string[];
  tbSkills: string[];
  requires: RangeRow[];
  effects: string[];
  /** applies: only items that inflict/grant the effect; any: also items that only modify it (avoidance…). */
  effectMode: "applies" | "any";
  effectsMatch: "any" | "all";
  /** Modifier keys (lower-cased names); the item must have every one. */
  modifiers: string[];
  /** Stat rows are in shown units (seconds for intervals); see StatScales. */
  stats: RangeRow[];
  food: { min?: number; max?: number; bonus: Tri };
}

export const EMPTY_FILTER: AdvancedFilter = {
  slots: [],
  weaponTypes: [],
  hands: "any",
  damageTypes: [],
  elements: [],
  tbCategories: [],
  tbSkills: [],
  requires: [],
  effects: [],
  effectMode: "applies",
  effectsMatch: "any",
  modifiers: [],
  stats: [],
  food: { bonus: "any" },
};

const set = (n: number | undefined) => n !== undefined && !Number.isNaN(n);
const inRange = (v: number, r: { min?: number; max?: number }) => (!set(r.min) || v >= r.min!) && (!set(r.max) || v <= r.max!);
const rowActive = (r: RangeRow) => set(r.min) || set(r.max);

function equipActive(f: AdvancedFilter) {
  return f.slots.length > 0 || f.weaponTypes.length > 0 || f.hands !== "any" || f.damageTypes.length > 0 || f.elements.length > 0;
}

function foodActive(f: AdvancedFilter) {
  return set(f.food.min) || set(f.food.max) || f.food.bonus !== "any";
}

/** True when any advanced filter would narrow the list. */
export function isActive(f: AdvancedFilter): boolean {
  return (
    equipActive(f) ||
    f.tbCategories.length > 0 ||
    f.tbSkills.length > 0 ||
    f.requires.some(rowActive) ||
    f.effects.length > 0 ||
    f.modifiers.length > 0 ||
    f.stats.some(rowActive) ||
    foodActive(f)
  );
}

/**
 * Level a skill (or any skill) needs. Equip: the highest requirement. Make: the lowest recipe level
 * (any one recipe will do). Undefined if the item has none.
 */
function requiredLevel(item: ItemSummary, skill: string, kind: "equip" | "make" = "equip"): number | undefined {
  const reqs = (kind === "make" ? item.facets?.makes : item.facets?.requires) ?? [];
  const levels = (skill === ANY_SKILL ? reqs : reqs.filter((r) => r.skillId === skill)).map((r) => r.level);
  if (levels.length === 0) return undefined;
  return kind === "make" ? Math.min(...levels) : Math.max(...levels);
}

/** Stat id → factor from raw value to shown value (0.001 for intervals in ms shown in seconds). */
export type StatScales = ReadonlyMap<string, number>;

export function statScales(statInfo: StatInfo[]): StatScales {
  return new Map(statInfo.map((s) => [s.id, s.scale || 1]));
}

/** Does the item pass every active advanced filter (all groups are ANDed)? */
export function matches(item: ItemSummary, f: AdvancedFilter, scales: StatScales): boolean {
  const facets = item.facets;
  if (equipActive(f)) {
    const e = facets?.equip;
    if (!e) return false;
    if (f.slots.length > 0 && !f.slots.includes(e.slot.id)) return false;
    if (f.weaponTypes.length > 0 && !(e.weaponType && f.weaponTypes.includes(e.weaponType.id))) return false;
    if (f.hands === "2h" && !e.twoHanded) return false;
    if (f.hands === "1h" && e.twoHanded) return false;
    if (f.damageTypes.length > 0 && !(e.damageType && f.damageTypes.includes(e.damageType.id))) return false;
    if (f.elements.length > 0 && !e.elements.some((x) => f.elements.includes(x.id))) return false;
  }
  if (f.tbCategories.length > 0 || f.tbSkills.length > 0) {
    const t = facets?.toolbelt;
    if (!t) return false;
    if (f.tbCategories.length > 0 && !(t.category && f.tbCategories.includes(t.category.id))) return false;
    if (f.tbSkills.length > 0 && !t.skills.some((s) => f.tbSkills.includes(s.id))) return false;
  }
  for (const row of f.requires) {
    if (!rowActive(row)) continue;
    const kind = row.kind ?? "equip";
    const level = requiredLevel(item, row.key, kind);
    if (level === undefined) {
      // Only an upper bound ("usable at X"): gear with no requirement in that skill qualifies too.
      // Making always needs a recipe in that skill.
      if (kind === "make" || set(row.min) || !(facets?.equip || facets?.toolbelt)) return false;
      continue;
    }
    if (!inRange(level, row)) return false;
  }
  if (f.effects.length > 0) {
    const have = new Set((facets?.effects ?? []).filter((e) => f.effectMode === "any" || e.applies).map((e) => e.id));
    const ok = f.effectsMatch === "all" ? f.effects.every((id) => have.has(id)) : f.effects.some((id) => have.has(id));
    if (!ok) return false;
  }
  if (f.modifiers.length > 0) {
    const have = new Set((facets?.modifiers ?? []).map((m) => m.key));
    if (!f.modifiers.every((k) => have.has(k))) return false;
  }
  for (const row of f.stats) {
    if (!rowActive(row)) continue;
    const e = facets?.equip;
    if (!e) return false;
    if (!inRange((e.stats[row.key] ?? 0) * (scales.get(row.key) ?? 1), row)) return false;
  }
  if (foodActive(f)) {
    const food = facets?.food;
    if (!food) return false;
    if (!inRange(food.baseHealing, f.food)) return false;
    if (f.food.bonus === "yes" && !food.hasBonus) return false;
    if (f.food.bonus === "no" && food.hasBonus) return false;
  }
  return true;
}

// ---------- Options (derived from the loaded items, so new game data shows up by itself) ----------

export interface FacetOption {
  id: string;
  name: string;
  icon?: IconPath;
  count: number;
}

export interface FacetOptions {
  slots: FacetOption[];
  weaponTypes: FacetOption[];
  damageTypes: FacetOption[];
  elements: FacetOption[];
  tbCategories: FacetOption[];
  tbSkills: FacetOption[];
  reqSkills: FacetOption[];
  effects: FacetOption[];
  modifiers: FacetOption[];
  stats: FacetOption[];
}

class Counter {
  private map = new Map<string, FacetOption>();
  add(id: string, name: string, icon?: IconPath) {
    const o = this.map.get(id);
    if (o) o.count++;
    else this.map.set(id, { id, name, icon, count: 1 });
  }
  list(): FacetOption[] {
    return [...this.map.values()].sort((a, b) => a.name.localeCompare(b.name));
  }
}

const skillIcon = (name: string) => (name === "Defence" ? "Assets/Icons/Defence_64.png" : `Assets/Icons/${name}.png`);

/** "MelvorBase:MeleeStrengthBonus" → "Melee Strength Bonus" (until /api/item-stats names it). */
export function humanizeId(id: string): string {
  return id.replace(/^.*:/, "").replace(/([a-z])([A-Z])/g, "$1 $2");
}

export function facetOptions(items: ItemSummary[], statInfo: StatInfo[]): FacetOptions {
  const c = {
    slots: new Counter(),
    weaponTypes: new Counter(),
    damageTypes: new Counter(),
    elements: new Counter(),
    tbCategories: new Counter(),
    tbSkills: new Counter(),
    reqSkills: new Counter(),
    effects: new Counter(),
    modifiers: new Counter(),
    stats: new Counter(),
  };
  const statNames = new Map(statInfo.map((s) => [s.id, s.name]));
  for (const item of items) {
    const f = item.facets;
    if (!f) continue;
    if (f.equip) {
      c.slots.add(f.equip.slot.id, f.equip.slot.name, f.equip.slot.icon);
      if (f.equip.weaponType) c.weaponTypes.add(f.equip.weaponType.id, f.equip.weaponType.name, f.equip.weaponType.icon);
      if (f.equip.damageType) c.damageTypes.add(f.equip.damageType.id, f.equip.damageType.name, f.equip.damageType.icon);
      for (const el of f.equip.elements) c.elements.add(el.id, el.name, el.icon);
      for (const s of Object.keys(f.equip.stats)) c.stats.add(s, statNames.get(s) ?? humanizeId(s));
    }
    if (f.toolbelt) {
      if (f.toolbelt.category) c.tbCategories.add(f.toolbelt.category.id, f.toolbelt.category.name, f.toolbelt.category.icon);
      for (const s of f.toolbelt.skills) c.tbSkills.add(s.id, s.name, s.icon);
    }
    // One count per item and skill, whether it's needed to equip or to make it.
    for (const id of new Set([...f.requires, ...f.makes].map((r) => r.skillId))) {
      const r = [...f.requires, ...f.makes].find((x) => x.skillId === id)!;
      c.reqSkills.add(r.skillId, r.skill, skillIcon(r.skill));
    }
    for (const e of f.effects) c.effects.add(e.id, e.name, e.icon);
    for (const m of f.modifiers) c.modifiers.add(m.key, m.name);
  }
  return {
    slots: c.slots.list(),
    weaponTypes: c.weaponTypes.list(),
    damageTypes: c.damageTypes.list(),
    elements: c.elements.list(),
    tbCategories: c.tbCategories.list(),
    tbSkills: c.tbSkills.list(),
    reqSkills: c.reqSkills.list(),
    effects: c.effects.list(),
    modifiers: c.modifiers.list(),
    stats: c.stats.list(),
  };
}

// ---------- Active filter chips ----------

export interface ActiveChip {
  key: string;
  label: string;
  icon?: IconPath;
  remove: (f: AdvancedFilter) => AdvancedFilter;
}

export function rangeText(r: { min?: number; max?: number }, unit = ""): string {
  if (set(r.min) && set(r.max)) return r.min === r.max ? `${r.min}${unit}` : `${r.min}–${r.max}${unit}`;
  if (set(r.min)) return `≥ ${r.min}${unit}`;
  return `≤ ${r.max}${unit}`;
}

type ListKey = "slots" | "weaponTypes" | "damageTypes" | "elements" | "tbCategories" | "tbSkills" | "effects";

export function activeChips(f: AdvancedFilter, o: FacetOptions, statInfo: StatInfo[] = []): ActiveChip[] {
  const units = new Map(statInfo.map((s) => [s.id, s.unit]));
  const chips: ActiveChip[] = [];
  const name = (list: FacetOption[], id: string) => list.find((x) => x.id === id);
  const listChips = (key: ListKey, opts: FacetOption[], prefix = "") => {
    for (const id of f[key]) {
      const opt = name(opts, id);
      chips.push({
        key: `${key}:${id}`,
        label: prefix + (opt?.name ?? humanizeId(id)),
        icon: opt?.icon,
        remove: (g) => ({ ...g, [key]: g[key].filter((x) => x !== id) }),
      });
    }
  };
  listChips("slots", o.slots);
  listChips("weaponTypes", o.weaponTypes);
  if (f.hands !== "any") chips.push({ key: "hands", label: f.hands === "2h" ? "Two-handed" : "One-handed", remove: (g) => ({ ...g, hands: "any" }) });
  listChips("damageTypes", o.damageTypes);
  listChips("elements", o.elements);
  listChips("tbCategories", o.tbCategories, "Toolbelt: ");
  listChips("tbSkills", o.tbSkills, "Toolbelt: ");
  f.requires.forEach((r, i) => {
    if (!rowActive(r)) return;
    const skill = r.key === ANY_SKILL ? "Any skill" : (name(o.reqSkills, r.key)?.name ?? humanizeId(r.key));
    chips.push({
      key: `req:${i}`,
      label: `${r.kind === "make" ? "Made with" : "Requires"} ${skill} ${rangeText(r)}`,
      icon: r.key === ANY_SKILL ? undefined : name(o.reqSkills, r.key)?.icon,
      remove: (g) => ({ ...g, requires: g.requires.filter((_, j) => j !== i) }),
    });
  });
  listChips("effects", o.effects, f.effectMode === "applies" ? "Applies " : "");
  for (const k of f.modifiers)
    chips.push({
      key: `mod:${k}`,
      label: name(o.modifiers, k)?.name ?? k,
      remove: (g) => ({ ...g, modifiers: g.modifiers.filter((x) => x !== k) }),
    });
  f.stats.forEach((r, i) => {
    if (!rowActive(r)) return;
    chips.push({
      key: `stat:${i}`,
      label: `${name(o.stats, r.key)?.name ?? humanizeId(r.key)} ${rangeText(r, units.get(r.key) ?? "")}`,
      remove: (g) => ({ ...g, stats: g.stats.filter((_, j) => j !== i) }),
    });
  });
  if (set(f.food.min) || set(f.food.max))
    chips.push({ key: "heal", label: `Heals ${rangeText(f.food)}`, remove: (g) => ({ ...g, food: { ...g.food, min: undefined, max: undefined } }) });
  if (f.food.bonus !== "any")
    chips.push({
      key: "foodBonus",
      label: f.food.bonus === "yes" ? "Food with bonus" : "Food without bonus",
      remove: (g) => ({ ...g, food: { ...g.food, bonus: "any" } }),
    });
  return chips;
}

// ---------- Sorting ----------

/** "game" (data order), "name", "sell", "level" (highest requirement), "make" (lowest recipe level), "heal", or "stat:<id>". */
export type SortKey = string;

function sortValue(item: ItemSummary, key: SortKey): number | string | undefined {
  switch (key) {
    case "name":
      return item.name;
    case "sell":
      return item.sellsFor?.amount;
    case "level":
      return requiredLevel(item, ANY_SKILL);
    case "make":
      return requiredLevel(item, ANY_SKILL, "make");
    case "heal":
      return item.facets?.food?.baseHealing;
    default:
      if (key.startsWith("stat:")) return item.facets?.equip?.stats[key.slice(5)];
      return undefined;
  }
}

/** Sorted copy; items without a value for the key always go last, ties keep game order. */
export function sortItems(items: ItemSummary[], key: SortKey, desc: boolean): ItemSummary[] {
  if (key === "game") return desc ? [...items].reverse() : items;
  const keyed = items.map((item, i) => ({ item, i, v: sortValue(item, key) }));
  keyed.sort((a, b) => {
    if (a.v === undefined || b.v === undefined) return a.v === undefined ? (b.v === undefined ? a.i - b.i : 1) : -1;
    const c = typeof a.v === "string" ? a.v.localeCompare(b.v as string) : a.v - (b.v as number);
    return (desc ? -c : c) || a.i - b.i;
  });
  return keyed.map((k) => k.item);
}
