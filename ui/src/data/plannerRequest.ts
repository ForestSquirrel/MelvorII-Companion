// SPDX-License-Identifier: MIT
import type { LuckLevel, PlanFarming, PlanGoal, WorldGoalSources, WorldItemSource, WorldPlanRequest, WorldSequenceGoal } from "../api/types";
import type { PlanState } from "./planStore";

export interface PlannerRules {
  quickPlan?: boolean;
  freeInputs?: boolean;
  protectLocked: boolean;
  keep: Record<string, number>;
  combatSuppliers: boolean;
  gatherPlanting: boolean;
  gatherUpkeep: boolean;
  repairPastures: boolean;
}

export const defaultRules: PlannerRules = {
  quickPlan: true, protectLocked: true, keep: {}, combatSuppliers: true,
  gatherPlanting: true, gatherUpkeep: false, repairPastures: false,
};

const keyOf = (id: string) => id.split(":").pop()!.toLowerCase();
const amount = (n: number | undefined) => n != null && Number.isSafeInteger(n) && n > 0 && n <= 2147483647;
const nonempty = (o?: Record<string, unknown>) => o && Object.keys(o).length > 0;

/** The tab IDs stay in the client. Each goal becomes one entry in the sequence. */
export function worldGoal(g: PlanGoal): WorldSequenceGoal | undefined {
  const sources: WorldGoalSources = {
    sources: nonempty(g.sources) ? g.sources : undefined,
    farming: nonempty(g.farming) ? g.farming : undefined,
  };
  const common = { ...sources, fightSupplies: g.fightSupplies };
  const supplies = { ...common, fromScratch: g.useBank === false };
  switch (g.kind) {
    case "guildrank":
      if (!g.skill || !g.rankId) return;
      return { ...common, mode: "guildrank", skill: g.skill, rankId: g.rankId };
    case "sell":
    case "drops":
      if (!g.item || !amount(g.quantity)) return;
      return g.kind === "sell" ? { mode: "sell", item: g.item, quantity: g.quantity! }
        : { ...common, mode: "drops", item: g.item, quantity: g.quantity! };
    case "note":
      return g.text?.trim() ? { mode: "note", text: g.text.trim() } : undefined;
    case "level":
      if (!g.skill || !amount(g.target) || (g.method === "chosen" && !g.rows?.length)) return;
      return { ...supplies, mode: "goal", skill: g.skill, targetLevel: g.target!,
        openingRow: g.openingRow, rows: g.method === "chosen" ? g.rows : undefined, fastestXp: g.method === "fastest" };
    case "action": {
      const rows = g.rowId ? [g.rowId] : g.rows;
      if (!g.skill || !rows?.length || !amount(g.count)) return;
      return { ...supplies, mode: "actions", skill: g.skill, rows, count: g.count! };
    }
    case "item":
      if (!g.item || !amount(g.quantity)) return;
      return { ...supplies, mode: "item", item: g.item, quantity: g.quantity! };
    case "technique":
      if (!g.technique || !amount(g.target)) return;
      return { ...supplies, mode: "technique", technique: g.technique, targetLevel: g.target! };
    case "kill":
      if (!g.enemies?.length || !amount(g.count)) return;
      return { ...common, mode: "kills", enemies: g.enemies, count: g.count!, measure: g.measure ?? "kills",
        minHit: g.minHit, style: g.style, stance: g.stance };
    case "combat": {
      if (!g.skills?.length || !amount(g.target)) return;
      const [skill, ...others] = g.skills.map(keyOf);
      const c = g.spot?.best;
      return { ...common, mode: "goal", skill, targetLevel: g.target!, trainWith: others.length ? others : undefined,
        trainAt: c && g.spot ? {
          enemy: g.spot.enemy.id, stance: c.stance.id, equipment: c.equipment, toolbelt: c.toolbelt,
          prayers: c.prayers.map(p => p.id), spell: c.spell?.id, imbuement: c.imbuement?.id,
        } : g.trainAt };
    }
  }
}

/** The host accepts trap settings only on these goals, including hunts for supplies. */
export function withHunting<T extends WorldPlanRequest | WorldSequenceGoal>(goal: T, hunting?: Record<string, string>): T {
  return hunting && ["item", "goal", "actions", "technique", "guildrank"].includes(goal.mode) ? { ...goal, hunting } : goal;
}

type RequestSettings = Pick<PlanState, "rules" | "hunting" | "alwaysBestLoadout" | "loadout"
  | "whitelist" | "blacklist" | "mergeShared" | "fightSupplies">;

export function plannerRequest(goals: PlanGoal[], plan: RequestSettings, luck: LuckLevel): WorldPlanRequest | undefined {
  const sequence: WorldSequenceGoal[] = [];
  if (!goals.length || !Object.values(plan.rules.keep).every(amount)) return;
  for (const goal of goals) {
    const part = worldGoal(goal);
    if (!part) return;
    sequence.push(withHunting(part, plan.hunting));
  }
  const enemies = plan.rules.combatSuppliers ? [...new Set(goals.flatMap(g => g.bestLoadout ?? []))] : [];
  const alwaysBestLoadout = plan.rules.combatSuppliers && plan.alwaysBestLoadout;
  const searchGear = alwaysBestLoadout || enemies.length > 0 || goals.some(g => g.kind === "combat" || g.kind === "kill");
  const needsPrayer = sequence.some(g => g.mode === "goal" && (g.skill === "prayer" || g.trainWith?.includes("prayer")));
  const loadout = needsPrayer ? { ...plan.loadout, prayers: "search" as const } : plan.loadout;
  return {
    mode: "sequence", sequence, luck, ...plan.rules,
    whitelist: plan.whitelist, blacklist: plan.blacklist,
    mergeShared: sequence.length > 1 && plan.mergeShared, fightSupplies: plan.fightSupplies,
    loadout: searchGear ? loadout : undefined, alwaysBestLoadout,
    bestLoadout: enemies.length ? enemies : undefined,
  };
}

/** Old Planner lists selected a recipe and a plot count. The simulator
 * needs real plots. Resolve just those selections without changing storage. */
export async function resolvePlotChoices(req: WorldPlanRequest, defaults: PlanFarming,
  lookup: (item: string) => Promise<WorldItemSource[]>): Promise<WorldPlanRequest> {
  const sequence = await Promise.all(req.sequence!.map(async part => {
    if (!part.sources) return part;
    const sources = { ...part.sources };
    const farming = { ...part.farming };
    const taken = new Set(Object.values(farming).flatMap(f => f.plots));
    for (const [item, key] of Object.entries(sources)) {
      if (key.startsWith("ranch:")) sources[item] = "ranch:saved";
      if (!key.startsWith("farm:") || key === "farm:saved" || farming[item]) continue;
      const menu = (await lookup(item)).find(s => s.farm)?.farm;
      if (!menu || (key !== "farm:choose" && key !== "farm:" + menu.recipe && key !== "farm:" + menu.recipe + "#bare"))
        throw new Error("The selected crop is no longer available. Review its source in Tree.");
      const count = menu.category ? defaults.plots?.[menu.category] : undefined;
      const plots = menu.plots.filter(p => p.available && !taken.has(p.id)).slice(0, count).map(p => p.id);
      if (!plots.length) throw new Error("No free plots for this crop. Choose plots or change the source in this goal.");
      plots.forEach(id => taken.add(id));
      sources[item] = "farm:choose";
      farming[item] = { plots, compost: menu.composts.length ? (key.endsWith("#bare") ? "none" : defaults.compost ?? "none") : undefined };
    }
    return { ...part, sources, farming: nonempty(farming) ? farming : undefined };
  }));
  return { ...req, sequence };
}
