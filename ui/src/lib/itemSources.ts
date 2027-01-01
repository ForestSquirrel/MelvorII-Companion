// SPDX-License-Identifier: MIT
import type { ItemSummary } from "../api/types";

export const NO_SOURCE = "No known source";

/** Where an item is obtained (host-computed); mock items fall back to their category. */
export function sourcesOf(item: ItemSummary): string[] {
  if (item.obtainedFrom) return item.obtainedFrom.length > 0 ? item.obtainedFrom : [NO_SOURCE];
  return [item.category];
}
