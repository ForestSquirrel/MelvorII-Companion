import { createContext } from "react";
import type { CalcSkill, ItemSummary, PlanGoal, PlanStep, TrainSpot } from "../api/types";
import { newGoalId, type PlanTab } from "../data/planStore";
import { formatNumber } from "../lib/format";

type Lookup = (id: string, type?: "Item" | "Pet") => ItemSummary | undefined;

/** Shared logic of the Planner screens (goal tabs, Overview, Steps/Tree views): naming, progress, live state. */

export function n(v: number): string {
  return formatNumber(Math.round(v));
}

export function qty(v: number): string {
  return formatNumber(Math.ceil(v - 1e-9));
}

/** What the save says now, for progress bars drawn over a computed plan without recomputing it. */
export interface LiveInfo {
  xp: Record<string, number>;
  bank: (itemId: string) => number;
  startBank: Record<string, number>;
  /** The save's current action name and skill name (header), e.g. "Ironsteel Bar" / "Smithing". */
  action?: string;
  skillName?: string;
}
export const LiveContext = createContext<LiveInfo | undefined>(undefined);

/** Share done of a step (0–1) by what the save shows now: bank gained toward an item, else XP toward its levels. */
export function stepFraction(step: PlanStep, goal: PlanGoal | undefined, live: LiveInfo): number | undefined {
  if (step.item) {
    const now = live.bank(step.item.id);
    if (goal?.kind === "item" && goal.useBank !== false && goal.quantity) return Math.min(1, now / goal.quantity);
    const made = step.produced.find((p) => p.item.id === step.item!.id)?.quantity ?? 0;
    if (made <= 0) return step.reached ? 1 : undefined;
    return clamp01((now - (live.startBank[step.item.id] ?? 0)) / made);
  }
  const skills = goal?.kind === "combat" ? step.skills.filter((k) => goal.skills?.includes(k.skill.id)) : [...step.skills].sort((a, b) => b.xpGained - a.xpGained).slice(0, 1);
  const parts = skills.filter((k) => k.xpGained > 0).map((k) => clamp01(((live.xp[k.skill.id] ?? k.startXp) - k.startXp) / k.xpGained));
  return parts.length ? Math.min(...parts) : undefined;
}

export function clamp01(v: number): number {
  return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0;
}

/** The step is what the character is doing right now (an action of one of its segments, or its training enemy). */
export function stepIsNow(step: PlanStep, live: LiveInfo, spot?: TrainSpot): boolean {
  if (!live.action) return false;
  if ((step.combat ?? spot)?.enemy.name === live.action || step.enemy?.name === live.action) return true;
  return step.segments.some((s) => s.row.name === live.action) || step.children.some((c) => stepIsNow(c, live));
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
    case "level":
      return `${skill()} ${g.target ?? ""}`.trim();
    case "action":
      return `${g.rowName ?? skill()} ×${formatNumber(g.count ?? 0)}`;
    case "item":
      return g.item ? `${lookup(g.item, "Item")?.name ?? idName(g.item)} ×${formatNumber(g.quantity ?? 0)}` : "Get an item";
    case "combat":
      return `${(g.skills ?? []).map((s) => COMBAT_SHORT[s] ?? idName(s)).join(" / ") || "Combat"} ${g.target ?? ""}`.trim();
    case "kill":
      return `Fight ×${formatNumber(g.count ?? 0)}`;
    case "technique":
      return `${g.technique ? idName(g.technique) : "Technique"} ${g.target ?? ""}`.trim();
    case "note":
      return g.text?.trim() || "Checklist";
  }
}

/** A tab's name: its own, else the Mastery task's, else its first goal's. */
export function tabName(t: PlanTab, skills: CalcSkill[], lookup: Lookup): string {
  return t.meta.name?.trim() || t.goals[0].groupLabel || goalTitle(t.goals[0], skills, lookup);
}

export interface TabStats {
  /** Some goal of it is in the computed plan (else hours means nothing yet). */
  planned: boolean;
  hours: number;
  /** Share done by the save (time-weighted over its goals), when the plan and save say. */
  fraction?: number;
  now: boolean;
  /** Some goal of it isn't reached by the plan. */
  stuck: boolean;
}

/** Time, progress and "doing it now" of one tab from the computed steps and the save. */
export function tabStats(t: PlanTab, steps: Map<string, PlanStep>, live: LiveInfo | undefined): TabStats {
  let hours = 0;
  let doneHours = 0;
  let weighed = false;
  let now = false;
  let stuck = false;
  let planned = false;
  for (const g of t.goals) {
    const s = steps.get(g.id);
    if (!s) continue;
    planned = true;
    hours += s.totalHours;
    if (!s.reached && g.kind !== "note") stuck = true;
    if (!live) continue;
    const f = stepFraction(s, g, live);
    if (f !== undefined) weighed = true;
    doneHours += s.totalHours * (f ?? 0);
    if (stepIsNow(s, live, g.spot)) now = true;
  }
  return { planned, hours, fraction: weighed && hours > 0 ? doneHours / hours : undefined, now, stuck };
}

export const GOAL_KINDS: [PlanGoal["kind"], string][] = [
  ["level", "Reach a skill level"],
  ["action", "Do an action N times"],
  ["item", "Get an item"],
  ["combat", "Train combat skills"],
  ["technique", "Agility technique level"],
  ["note", "Checklist line"],
];

/** A new goal of this kind with sensible defaults. */
export function newGoal(kind: PlanGoal["kind"], skills: CalcSkill[]): PlanGoal {
  const first = skills[0];
  switch (kind) {
    case "level":
      return { id: newGoalId(), kind, skill: first?.key, target: Math.min(120, (first?.level ?? 1) + 1), method: "selfsufficient" };
    case "action":
      return { id: newGoalId(), kind, skill: first?.key, count: 100 };
    case "item":
      return { id: newGoalId(), kind, quantity: 1, useBank: true };
    case "combat":
      return { id: newGoalId(), kind, skills: ["MelvorBase:Attack"], target: 50 };
    case "technique":
      return { id: newGoalId(), kind, target: 10, useBank: true };
    default:
      return { id: newGoalId(), kind: "note", text: "" };
  }
}
