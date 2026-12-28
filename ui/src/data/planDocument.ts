// SPDX-License-Identifier: MIT
import type { LuckLevel, PlanGoal, WorldPlanRequest, WorldSequenceGoal } from "../api/types";
import { DEFAULT_PLAN_LOADOUT } from "./planLoadout";
import type { PlanState } from "./planStore";

type PlanSettings = Pick<PlanState, "goals" | "meta" | "tab" | "rules" | "hunting" | "farming" | "loadout"
  | "mergeShared" | "fightSupplies" | "alwaysBestLoadout" | "whitelist" | "blacklist">;
export type PlanDocument = PlanSettings & { luck: LuckLevel };

/** Older editors stored several goals under a single tab. Keep the import group
 * for replacing a Mastery task, but give each goal independent settings. */
export function separateGoals<T extends Pick<PlanSettings, "goals" | "meta" | "tab">>(plan: T): T {
  const { goals, meta, tab } = plan;
  if (!goals.some(g => g.group && meta[g.group] && !meta[g.id])) return plan;
  const settings: PlanSettings["meta"] = {};
  const seen = new Map<string, number>();
  for (const goal of goals) {
    const group = goal.group ?? goal.id;
    const value = meta[goal.id] ?? meta[group];
    if (!value) continue;
    const index = (seen.get(group) ?? 0) + 1;
    seen.set(group, index);
    settings[goal.id] = index > 1 && value.name ? { ...value, name: value.name + " " + index } : value;
  }
  return { ...plan, meta: settings, tab: goals.find(g => g.group === tab)?.id ?? tab };
}

export function capturePlan(plan: PlanSettings, luck: LuckLevel): PlanDocument {
  const { goals, meta, tab, rules, hunting, farming, loadout, mergeShared, fightSupplies,
    alwaysBestLoadout, whitelist, blacklist } = plan;
  return { goals, meta, tab, rules, hunting, farming, loadout, mergeShared, fightSupplies,
    alwaysBestLoadout, whitelist, blacklist, luck };
}

// Neither the selected tab nor the order of properties in a migrated
// document should start a fresh tracker.
export function planSignature(plan: PlanDocument) {
  return JSON.stringify(capturePlan({ ...separateGoals(plan), tab: "" }, plan.luck));
}

const combat = ["attack", "strength", "defence", "hitpoints", "ranged", "magic", "prayer", "slayer"];
const skillId = (key: string) => "MelvorBase:" + key.charAt(0).toUpperCase() + key.slice(1);

// Older named plans stored only the API request. Recover the ordered targets
// without turning shared supply batches from the result into extra goals.
export function recoverPlan(req: WorldPlanRequest, newId: () => string): PlanDocument | undefined {
  if (req.secondTaskId || req.secondFight) return;
  const sequence: WorldSequenceGoal[] = [];
  if (req.sequence) sequence.push(...req.sequence);
  else if (req.mode === "goal" && req.skill && req.targetLevel) {
    sequence.push({ ...req, mode: "goal", skill: req.skill, targetLevel: req.targetLevel },
      ...req.then?.map(g => ({ mode: "goal" as const, skill: g.skill, targetLevel: g.level })) ?? []);
  } else if (req.mode === "kills") {
    sequence.push({ mode: "kills", enemy: req.enemy, enemies: req.enemies, count: req.count ?? req.kills ?? 1,
      measure: req.measure === "hits" || req.measure === "damage" || req.measure === "evades" ? req.measure : "kills", style: req.style, stance: req.stance, minHit: req.minHit });
  } else if (req.mode === "item" || req.mode === "actions" || req.mode === "technique" || req.mode === "drops") {
    sequence.push(req as WorldSequenceGoal);
  }
  if (!sequence.length) return;
  const goals = sequence.map((g, index): PlanGoal => {
    const sources = { ...req.sources, ...g.sources };
    for (const id of Object.keys(sources)) if (sources[id] === "auto") delete sources[id];
    const base = { id: newId(), fightSupplies: g.fightSupplies, sources, farming: { ...req.farming, ...g.farming },
      bestLoadout: index === 0 ? req.bestLoadout : undefined, useBank: !("fromScratch" in g && g.fromScratch) };
    switch (g.mode) {
      case "note": return { ...base, kind: "note", text: g.text };
      case "sell": case "drops": case "item":
        return { ...base, kind: g.mode, item: g.item, quantity: g.quantity };
      case "actions": return { ...base, kind: "action", skill: g.skill, count: g.count,
        ...(g.rows.length === 1 ? { rowId: g.rows[0] } : { rows: g.rows }) };
      case "guildrank": return { ...base, kind: "guildrank", skill: g.skill, rankId: g.rankId };
      case "technique": return { ...base, kind: "technique", technique: g.technique, target: g.targetLevel };
      case "kills": return { ...base, kind: "kill", count: g.count, measure: g.measure, minHit: g.minHit,
        style: g.style, stance: g.stance, enemies: [...new Set([...(g.enemy ? [g.enemy] : []), ...g.enemies ?? []])] };
      case "goal": return combat.includes(g.skill) || g.trainAt || g.trainWith?.length
        ? { ...base, kind: "combat", skills: [g.skill, ...g.trainWith ?? []].map(skillId), target: g.targetLevel, trainAt: g.trainAt }
        : { ...base, kind: "level", skill: g.skill, target: g.targetLevel, rows: g.rows, openingRow: g.openingRow,
          method: g.rows?.length ? "chosen" : g.fastestXp ? "fastest" : "selfsufficient" };
    }
  });
  return {
    goals, meta: {}, tab: goals[0].id, luck: req.luck ?? "Practical",
    rules: { quickPlan: !!req.quickPlan, protectLocked: !!req.protectLocked, keep: req.keep ?? {}, combatSuppliers: !!req.combatSuppliers,
      gatherPlanting: !!req.gatherPlanting, gatherUpkeep: !!req.gatherUpkeep, repairPastures: !!req.repairPastures,
      freeInputs: req.freeInputs },
    farming: {}, hunting: sequence.flatMap(g => "hunting" in g && g.hunting ? [g.hunting] : [])[0],
    whitelist: req.whitelist ?? [], blacklist: req.blacklist ?? [], loadout: req.loadout ?? DEFAULT_PLAN_LOADOUT,
    mergeShared: !!req.mergeShared, alwaysBestLoadout: !!req.alwaysBestLoadout, fightSupplies: req.fightSupplies !== false,
  };
}
