// SPDX-License-Identifier: MIT
import type { WorldGoalSkill, WorldPlanResult, WorldSequenceGoal, WorldSkillTask } from "../api/types";

// A guideline for displaying estimates. It never limits the solver or changes drop odds.
export const NEAR_TERM_LEVELS = 5;

export type LevelRange = { name: string; from: number; to: number };

function furthest(goals: LevelRange[]) {
  let result: LevelRange | undefined;
  let gap = NEAR_TERM_LEVELS;
  for (const goal of goals) {
    const gain = goal.to - goal.from;
    if (gain > gap) {
      result = goal;
      gap = gain;
    }
  }
  return result;
}

export function singleOutlook(name: string, from?: number, to?: number) {
  if (from != null && to != null) return furthest([{ name, from, to }]);
}

export function guildOutlook(task?: WorldSkillTask) {
  if (task) return singleOutlook(task.skill.name, task.progress, task.targetLevel);
}

export function levelOutlook(skills: WorldGoalSkill[], goals: WorldSequenceGoal[]) {
  const targets: LevelRange[] = [];
  for (const goal of goals) {
    if (goal.mode !== "goal") continue;
    for (const key of [goal.skill, ...goal.trainWith ?? []]) {
      const skill = skills.find(s => s.key === key);
      if (skill) targets.push({ name: skill.name, from: skill.level, to: goal.targetLevel });
    }
  }
  return furthest(targets);
}

// Use the answer's own levels when opening a named plan. Older lists
// have only the projected levels at the start of each part.
export function planOutlook(plan: WorldPlanResult) {
  if (plan.mode === "advance") return;
  if (plan.production?.guild?.targetLevel != null) return guildOutlook(plan.production.guild);
  const starts = new Map(Object.entries(plan.startingLevels ?? {}));
  const targets: LevelRange[] = [];
  for (const part of plan.parts ?? [plan]) {
    const to = part.targetLevel;
    if (!to || !part.fromLevel) continue;
    const add = (key: string, name: string, level: number) => {
      const from = starts.get(key) ?? level;
      starts.set(key, from);
      targets.push({ name, from, to });
    };
    if (part.levelChoice?.group?.length) {
      for (const s of part.levelChoice.group) add(s.key, s.name, s.level);
    } else if (part.skill && part.skillName) {
      add(part.skill, plan.slayer ? "Slayer" : part.skillName, part.fromLevel);
    }
  }
  return furthest(targets);
}
