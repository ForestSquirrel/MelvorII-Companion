// SPDX-License-Identifier: MIT
import type { CalcSkill, ItemSummary, PlanGoal, WorldStretch } from "../api/types";
import { newGoalId, type PlanTab } from "../data/planStore";
import { formatHours, formatNumber, formatLevel, VIRTUAL_CAP } from "../lib/format";

type Lookup = (id: string, type?: "Item" | "Pet") => ItemSummary | undefined;

/** Shared logic of the Planner screens (goal tabs, Overview, Steps/Tree views): naming, progress, live state. */

export function n(v: number): string {
  return formatNumber(Math.round(v));
}

export function qty(v: number): string {
  return formatNumber(Math.ceil(v - 1e-9));
}

const COMBAT_SHORT: Record<string, string> = {
  "MelvorBase:Attack": "Attack",
  "MelvorBase:Strength": "Strength",
  "MelvorBase:Defence": "Defence",
  "MelvorBase:Hitpoints": "Hitpoints",
  "MelvorBase:Ranged": "Ranged",
  "MelvorBase:Magic": "Magic",
  "MelvorBase:Prayer": "Prayer",
  "MelvorBase:Slayer": "Slayer",
};

function idName(id: string): string {
  return id.slice(id.indexOf(":") + 1).replace(/_/g, " ");
}

/** A short name for a goal, from what it asks for ("Smithing 50", "Iron Bar ×100"). */
export function goalTitle(g: PlanGoal, skills: CalcSkill[], lookup: Lookup): string {
  if (g.label && g.kind !== "note") return g.label;
  const skill = () => skills.find((s) => s.key === g.skill)?.name ?? g.skill ?? "Skill";
  switch (g.kind) {
    case "guildrank":
      return g.rankName ?? (g.rankId ? idName(g.rankId).replace(/([a-z])([A-Z])/g, "$1 $2") : "Mastery Guild rank");
    case "level":
      return `${skill()} ${g.target ? formatLevel(g.target) : ""}`.trim();
    case "action":
      return `${g.rowName ?? skill()} ×${formatNumber(g.count ?? 0)}`;
    case "sell":
    case "drops": {
      const verb = g.kind === "sell" ? "Sell" : "Loot";
      return g.item ? `${verb} ${lookup(g.item, "Item")?.name ?? idName(g.item)} ×${formatNumber(g.quantity ?? 0)}` : verb + " an item";
    }
    case "item":
      return g.item ? `${lookup(g.item, "Item")?.name ?? idName(g.item)} ×${formatNumber(g.quantity ?? 0)}` : "Get an item";
    case "combat":
      return `${(g.skills ?? []).map((s) => COMBAT_SHORT[s] ?? idName(s)).join(" / ") || "Combat"} ${g.target ? formatLevel(g.target) : ""}`.trim();
    case "kill":
      return g.label && !g.group ? `${g.label} ×${formatNumber(g.count ?? 0)}` : `Fight ×${formatNumber(g.count ?? 0)}`;
    case "technique":
      return `${g.technique ? idName(g.technique) : "Technique"} ${g.target ?? ""}`.trim();
    case "note":
      return g.text?.trim() || "Checklist";
  }
}

/** A tab's name: its own, else the goal description. */
export function tabName(t: PlanTab, skills: CalcSkill[], lookup: Lookup): string {
  return t.meta.name?.trim() || goalTitle(t.goal, skills, lookup);
}

export interface TabStats {
  /** Some goal of it is in the computed plan (else hours means nothing yet). */
  planned: boolean;
  hours?: number;
  /** Share done by the save (time-weighted over its goals), when the plan and save say. */
  fraction?: number;
  now: boolean;
  /** Some goal of it isn't reached by the plan. */
  stuck: boolean;
}

export const GOAL_KINDS: [PlanGoal["kind"], string][] = [
  ["level", "Reach a skill level"],
  ["guildrank", "Reach a Guild rank"],
  ["action", "Do an action N times"],
  ["item", "Get an item"],
  ["combat", "Train combat skills"],
  ["kill", "Kill an enemy N times"],
  ["technique", "Agility technique level"],
  ["drops", "Find a combat drop"],
  ["sell", "Sell bank items"],
  ["note", "Checklist line"],
];

/** A new goal of this kind with sensible defaults. */
export function newGoal(kind: PlanGoal["kind"], skills: CalcSkill[]): PlanGoal {
  const first = kind === "level" ? skills.find((s) => (s.virtualLevel ?? s.level) < VIRTUAL_CAP) ?? skills[0] : skills[0];
  switch (kind) {
    case "level":
      return { id: newGoalId(), kind, skill: first?.key, target: Math.min(VIRTUAL_CAP, (first?.virtualLevel ?? first?.level ?? 1) + 1), method: "selfsufficient" };
    case "guildrank":
      return { id: newGoalId(), kind, skill: skills.find(s => s.guildSkill)?.key };
    case "action":
      return { id: newGoalId(), kind, skill: first?.key, count: 100 };
    case "sell":
    case "drops":
    case "item":
      return { id: newGoalId(), kind, quantity: 1, useBank: true };
    case "combat":
      return { id: newGoalId(), kind, skills: ["MelvorBase:Attack"], target: 50 };
    case "kill":
      return { id: newGoalId(), kind, enemies: [], count: 100 };
    case "technique":
      return { id: newGoalId(), kind, target: 10, useBank: true };
    default:
      return { id: newGoalId(), kind: "note", text: "" };
  }
}

/** Use the same units in Following, tabs, steps and comparisons. */
export function planHours(hours?: number | null): string {
  if (hours == null || !Number.isFinite(hours)) return "—";
  if (hours <= 1e-9) return "0";
  return hours < 1 / 60 ? Math.max(1, Math.round(hours * 3600)) + " s" : formatHours(hours);
}

export const count = (value: number) => value !== 0 && Math.abs(value) < 0.01 ? "<0.01" :
  formatNumber(Math.round(value * 100) / 100);

/** Show whole stacks without pretending expected yields are guaranteed. */
export function materialCount(value: number, signed = false) {
  const amount = Math.abs(value);
  if (amount < 1e-8) return "0";
  const sign = value < 0 ? "−" : signed ? "+" : "";
  const rounded = Math.round(amount);
  if (Math.abs(amount - rounded) < 1e-8) return sign + formatNumber(rounded);
  return amount < 1 ? sign + "<1" : "≈" + sign + formatNumber(rounded);
}

export function units(step: WorldStretch) {
  const kills = step.fight?.kills ?? step.loot?.kills;
  const actions = kills ?? step.production?.actions ?? step.work?.actions;
  return !actions ? "" : count(actions) + (kills != null ? actions === 1 ? " kill" : " kills"
    : step.kind === "get" ? " uses" : actions === 1 ? " action" : " actions");
}

export function openGoalEditor(id: string) {
  requestAnimationFrame(() => {
    const button = document.getElementById("planner-goal-" + id);
    if (!button) return;
    button.scrollIntoView({ block: "nearest", inline: "nearest" });
    if (button.getAttribute("aria-expanded") !== "true") button.click();
  });
}
