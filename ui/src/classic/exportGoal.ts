// SPDX-License-Identifier: MIT
import type { LuckLevel, PlanGoal } from "../api/types";
import type { PlanDocument } from "../data/planDocument";
import { activeGoals, GOAL_COLORS, newGoalId, type PlanState as BetaState } from "../data/planStore";
import { defaultRules, plannerRequest, worldGoal } from "../data/plannerRequest";
import { savePlanCopy } from "../data/worldPlans";
import type { PlanState, PlanTab } from "./planStore";

/** Snapshot just this tab. The Beta editor and request must describe the same ordered goals. */
export function exportGoal(tab: PlanTab, name: string, stable: Pick<PlanState, "farming" | "loadout" | "whitelist" | "blacklist"
    | "mergeShared" | "fightSupplies" | "alwaysBestLoadout">, luck: LuckLevel,
    beta: Pick<BetaState, "listName" | "standaloneName" | "drafts">) {
  const goals: PlanGoal[] = [];
  const meta: PlanDocument["meta"] = {};
  let hunting: PlanDocument["hunting"];
  for (const [i, target] of tab.goals.entries()) {
    const { options, ...fields } = target;
    // Each target becomes its own Beta goal. Strip Stable settings from the copy only.
    if (fields.goldTarget !== undefined) return { error: "GP targets are available in the Stable Planner only." };
    delete fields.sellOverrides;
    delete fields.group;
    delete fields.groupLabel;
    delete fields.overnight;
    const goal = { ...fields, id: newGoalId() };
    if (!worldGoal(goal)) return { error: `Complete target ${i + 1} before copying this goal to Beta.` };
    goals.push(goal);
    meta[goal.id] = { color: GOAL_COLORS[i % GOAL_COLORS.length], fightSupplies: tab.meta.fightSupplies };
    // Beta has one Hunting setup per plan, as in the original v2 migration.
    if (Object.keys(options?.hunting ?? {}).length) hunting ??= options?.hunting;
  }
  const { farming, loadout, whitelist, blacklist, mergeShared, fightSupplies, alwaysBestLoadout } = stable;
  const editor: PlanDocument = structuredClone({
    goals, meta, tab: "overview", rules: defaultRules, luck, hunting,
    farming, loadout, whitelist, blacklist, mergeShared, fightSupplies, alwaysBestLoadout,
  });
  const request = plannerRequest(activeGoals(editor.goals, editor.meta), editor, luck);
  if (!request) return { error: "Add a target before copying this goal to Beta." };
  const saved = savePlanCopy({ name: "[StableExport] " + name.trim(), editor, request, savedAt: new Date().toISOString() },
    [beta.listName, beta.standaloneName, ...beta.drafts.map(d => d.name)]);
  if (!saved) return { error: "Couldn’t save this copy. Check available storage and try again." };
  return { saved };
}
