import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { JobStatus, PlanGoal, PlanResult } from "../api/types";

/**
 * The Planner's plan, kept outside the screen so it survives switching screens (and is saved in localStorage):
 * the ordered goals, and the host job working them out. Any tab can add goals ("+ Plan").
 */
export interface PlanState {
  goals: PlanGoal[];
  /** The latest job status (progress while it runs). */
  status?: JobStatus<PlanResult>;
  /** The last finished result (kept while a recompute runs, so the page doesn't blink). */
  result?: PlanResult;
  error?: string;
  /** The goals the shown result was computed for; different goals need a recompute. */
  computedFor?: string;
  /** The save version the result was computed from; a newer save that changes nothing the plan used only shows "Save changed". */
  computedVersion?: string;
  /** Every fight uses the best loadout you own (searched per enemy): slower. */
  alwaysBestLoadout: boolean;
}

const STORAGE_KEY = "planner.plan";

function load(): PlanGoal[] {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    const parsed = raw ? (JSON.parse(raw) as unknown) : [];
    return Array.isArray(parsed) ? (parsed as PlanGoal[]) : [];
  } catch {
    return [];
  }
}

const ALWAYS_BEST_KEY = "planner.alwaysBestLoadout";

function loadAlwaysBest(): boolean {
  try {
    return localStorage.getItem(ALWAYS_BEST_KEY) === "1";
  } catch {
    return false;
  }
}

let state: PlanState = { goals: load(), alwaysBestLoadout: loadAlwaysBest() };

/** Turns "always use the best loadout" on or off (the plan recomputes: the key changes). */
export function setAlwaysBestLoadout(on: boolean) {
  try {
    localStorage.setItem(ALWAYS_BEST_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ alwaysBestLoadout: on });
}
const listeners = new Set<() => void>();

function set(patch: Partial<PlanState>) {
  const goalsChanged = patch.goals !== undefined && patch.goals !== state.goals;
  state = { ...state, ...patch };
  if (goalsChanged) {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(state.goals));
    } catch {
      /* storage unavailable: kept for this session */
    }
  }
  for (const l of listeners) l();
}

export function usePlan(): PlanState {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => state,
  );
}

export function newGoalId(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto
    ? crypto.randomUUID()
    : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}

/** Adds goals at the end (a goal already in the plan with the same id is replaced in place; a re-added Mastery task replaces its group). */
export function addGoals(goals: PlanGoal[]) {
  const groups = new Set(goals.map((g) => g.group).filter((g): g is string => !!g));
  const ids = new Set(goals.map((g) => g.id));
  const kept = state.goals.filter((g) => !(g.group && groups.has(g.group)) && !ids.has(g.id));
  set({ goals: [...kept, ...goals] });
}

export function updateGoal(id: string, patch: Partial<PlanGoal>) {
  set({ goals: state.goals.map((g) => (g.id === id ? { ...g, ...patch } : g)) });
}

/** Every enemy some goal asked the best loadout for (fights there use it, plan-wide). */
export function bestLoadoutEnemies(goals: PlanGoal[]): Set<string> {
  return new Set(goals.flatMap((g) => g.bestLoadout ?? []));
}

/** Ask (on: on the goal) or stop asking (off: on every goal) for the best loadout at an enemy. */
export function setBestLoadout(goalId: string, enemyId: string, on: boolean) {
  set({
    goals: state.goals.map((g) => {
      const list = (g.bestLoadout ?? []).filter((e) => e !== enemyId);
      if (on && g.id === goalId) list.push(enemyId);
      return list.length === (g.bestLoadout?.length ?? 0) && !(on && g.id === goalId) ? g : { ...g, bestLoadout: list.length ? list : undefined };
    }),
  });
}

export function removeGoal(id: string) {
  set({ goals: state.goals.filter((g) => g.id !== id) });
}

export function removeGroup(group: string) {
  set({ goals: state.goals.filter((g) => g.group !== group) });
}

export function clearPlan() {
  set({ goals: [], status: undefined, result: undefined, error: undefined, computedFor: undefined, computedVersion: undefined });
}

/** Blocks of the plan: an ungrouped goal alone, or the consecutive goals of one Mastery task. */
export function planBlocks(goals: PlanGoal[]): PlanGoal[][] {
  const blocks: PlanGoal[][] = [];
  for (const g of goals) {
    const last = blocks[blocks.length - 1];
    if (g.group && last && last[0].group === g.group) last.push(g);
    else blocks.push([g]);
  }
  return blocks;
}

/** Moves the block holding this goal one block up (-1) or down (+1). */
export function moveBlock(goalId: string, dir: -1 | 1) {
  const blocks = planBlocks(state.goals);
  const i = blocks.findIndex((b) => b.some((g) => g.id === goalId));
  const j = i + dir;
  if (i < 0 || j < 0 || j >= blocks.length) return;
  [blocks[i], blocks[j]] = [blocks[j], blocks[i]];
  set({ goals: blocks.flat() });
}

/** Moves one goal inside its block (a Mastery task's goals can be reordered among themselves). */
export function moveGoal(goalId: string, dir: -1 | 1) {
  const i = state.goals.findIndex((g) => g.id === goalId);
  const j = i + dir;
  if (i < 0 || j < 0 || j >= state.goals.length || state.goals[j].group !== state.goals[i].group) return;
  const next = [...state.goals];
  [next[i], next[j]] = [next[j], next[i]];
  set({ goals: next });
}

// ---- the host job (lives here, not in the screen, so it keeps going while you look at another tab) ----

let jobId: string | undefined;
let timer: number | undefined;

function stop() {
  if (timer !== undefined) window.clearTimeout(timer);
  timer = undefined;
}

function poll(id: string, key: string, version: string, delay: number) {
  timer = window.setTimeout(async () => {
    if (jobId !== id) return;
    try {
      const s = await api.planStatus(id);
      if (jobId !== id) return;
      apply(s, key, version);
      if (!s.finished) poll(id, key, version, 250);
    } catch (e) {
      if (jobId === id) set({ error: e instanceof Error ? e.message : "Lost the plan job" });
    }
  }, delay);
}

function apply(s: JobStatus<PlanResult>, key: string, version: string) {
  const done = s.finished && !s.error && !!s.result;
  set({
    status: s,
    error: s.error,
    result: done ? s.result : state.result,
    computedFor: done ? key : state.computedFor,
    computedVersion: done ? version : state.computedVersion,
  });
}

/** The key a result is computed for: the goals and the plan options. */
export function planKey(goals: PlanGoal[], alwaysBestLoadout: boolean): string {
  return JSON.stringify({ goals, alwaysBestLoadout });
}

let checking: string | undefined;

/**
 * A new save was read: recompute only when it changed what the plan used (levels of its skills, the combat setup);
 * otherwise the result stays and the screen offers a Refresh. Bank changes alone never recompute.
 */
export async function checkSave(version: string) {
  const r = state.result;
  if (!r || state.computedVersion === version || checking === version || (state.status && !state.status.finished)) return;
  checking = version;
  try {
    const { signature } = await api.planInputs(r.inputSkills, r.usesCombat);
    if (signature !== r.inputSignature) await computePlan(version);
  } catch {
    /* keep the result; Refresh still works */
  } finally {
    if (checking === version) checking = undefined;
  }
}

/** Works the plan out on the host (cancelling a run in progress). */
export async function computePlan(version: string) {
  const goals = state.goals;
  const always = state.alwaysBestLoadout;
  const key = planKey(goals, always);
  stop();
  const old = jobId;
  jobId = undefined;
  if (old) void api.planCancel(old).catch(() => undefined);
  if (goals.length === 0) {
    set({ status: undefined, error: undefined, result: undefined, computedFor: key, computedVersion: version });
    return;
  }
  set({ error: undefined });
  try {
    const s = await api.planStart(goals, always);
    jobId = s.jobId;
    apply(s, key, version);
    if (!s.finished) poll(s.jobId, key, version, 60);
  } catch (e) {
    set({ error: e instanceof Error ? e.message : "Failed" });
  }
}

export function cancelPlan() {
  stop();
  if (jobId) void api.planCancel(jobId).catch(() => undefined);
  jobId = undefined;
  set({ status: state.status?.finished ? state.status : undefined });
}
