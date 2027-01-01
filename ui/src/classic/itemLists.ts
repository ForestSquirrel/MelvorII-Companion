// SPDX-License-Identifier: MIT
import type { ItemSummary } from "../api/types";
import { sourcesOf } from "../lib/itemSources";

export type ItemLists = { sellByDefault: string[]; whitelist: string[]; blacklist: string[] };
export type ListKey = keyof ItemLists;

export function baseGp(item: ItemSummary) {
  return item.sellsFor?.currency.id === "MelvorBase:GoldPieces" ? item.sellsFor.amount : 0;
}

export function listMatches(items: ItemSummary[], list: ListKey, selected: Set<string>, query: string,
  source: string, bankOnly: boolean, selectedOnly: boolean) {
  const name = query.trim().toLowerCase();
  return items.filter(item => item.type === "Item" &&
    (list !== "sellByDefault" || baseGp(item) > 0) &&
    (!bankOnly || (item.owned ?? 0) > 0) &&
    (!selectedOnly || selected.has(item.id)) &&
    (!name || item.name.toLowerCase().includes(name)) &&
    (!source || sourcesOf(item).includes(source)));
}

/** A bulk edit applies to the whole filtered result, including rows outside the viewport. */
export function editList(lists: ItemLists, list: ListKey, ids: string[], checked: boolean): ItemLists {
  const selected = new Set(lists[list]);
  for (const id of ids) {
    if (checked) selected.add(id);
    else selected.delete(id);
  }
  const next = { ...lists, [list]: [...selected] };
  if (checked && list !== "sellByDefault") {
    const opposite = list === "whitelist" ? "blacklist" : "whitelist";
    next[opposite] = lists[opposite].filter(id => !selected.has(id));
  }
  return next;
}
