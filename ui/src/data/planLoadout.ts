// SPDX-License-Identifier: MIT
import type { PlanLoadout } from "../api/types";

export const DEFAULT_PLAN_LOADOUT: PlanLoadout = { prayers: "search", imbuement: "search", nonConsumableToolbelt: false };

/** Describe restrictions on the search independently of the gear it found. */
export function loadoutSummary(settings: PlanLoadout) {
  const limits = [
    settings.nonConsumableToolbelt && "reusable tools only",
    settings.prayers === "none" && "prayers off",
    settings.imbuement === "none" && "imbuement off",
  ].filter(Boolean);
  return limits.join(", ") || "all owned options";
}
