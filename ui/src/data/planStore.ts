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
  /** What the shown result was computed for (goals + save version); a different key needs a recompute. */
  computedFor?: string;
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

let state: PlanState = { goals: load() };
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

export function removeGoal(id: string) {
  set({ goals: state.goals.filter((g) => g.id !== id) });
}

export function removeGroup(group: string) {
  set({ goals: state.goals.filter((g) => g.group !== group) });
}

export function clearPlan() {
  set({ goals: [], status: undefined, result: undefined, error: undefined, computedFor: undefined });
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

function poll(id: string, key: string, delay: number) {
  timer = window.setTimeout(async () => {
    if (jobId !== id) return;
    try {
      const s = await api.planStatus(id);
      if (jobId !== id) return;
      apply(s, key);
      if (!s.finished) poll(id, key, 250);
    } catch (e) {
      if (jobId === id) set({ error: e instanceof Error ? e.message : "Lost the plan job" });
    }
  }, delay);
}

function apply(s: JobStatus<PlanResult>, key: string) {
  const done = s.finished && !s.error && !!s.result;
  set({ status: s, error: s.error, result: done ? s.result : state.result, computedFor: done ? key : state.computedFor });
}

/** The key a result is computed for: the goals (notes don't need the host, but keep it simple) and the save version. */
export function planKey(goals: PlanGoal[], version: string): string {
  return `${version}|${JSON.stringify(goals)}`;
}

/** Works the plan out on the host (cancelling a run in progress). */
export async function computePlan(version: string) {
  const goals = state.goals;
  const key = planKey(goals, version);
  stop();
  const old = jobId;
  jobId = undefined;
  if (old) void api.planCancel(old).catch(() => undefined);
  if (goals.length === 0) {
    set({ status: undefined, error: undefined, result: undefined, computedFor: key });
    return;
  }
  set({ error: undefined });
  try {
    const s = await api.planStart(goals);
    jobId = s.jobId;
    apply(s, key);
    if (!s.finished) poll(s.jobId, key, 60);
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
