// SPDX-License-Identifier: MIT
import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { JobStatus, LuckLevel, PlanGoal, PlanFarming, PlanLoadout, WorldPlanRequest, WorldPlanResult } from "../api/types";
import { defaultRules, plannerRequest, resolvePlotChoices, type PlannerRules } from "./plannerRequest";
import { nextPlanName, savePlan, type NamedPlan, type SavedPlan } from "./worldPlans";
import { capturePlan, separateGoals, planSignature, recoverPlan, type PlanDocument } from "./planDocument";
import { DEFAULT_PLAN_LOADOUT } from "./planLoadout";
import { defaultLists, loadLists, saveLists, updateLists, type PlanItemLists } from "./planLists";
import { plannerLayout } from "./plannerLayout";

/**
 * The Planner's plan, kept outside the screen so it survives switching screens (and is saved in localStorage):
 * the ordered goals, and the host job working them out. Other screens add goals with "+ v2".
 */
export interface PlanState {
  goals: PlanGoal[];
  status?: JobStatus<WorldPlanResult>;
  result?: WorldPlanResult;
  request?: WorldPlanRequest;
  special?: boolean;
  preview?: boolean;
  hunting?: Record<string, string>;
  listName?: string;
  standaloneName?: string;
  drafts: Draft[];
  since?: NamedPlan;
  error?: string;
  computedFor?: string;
  pendingKey?: string;
  rules: PlannerRules;
  /** Every fight uses the best loadout you own (searched per enemy): slower. */
  alwaysBestLoadout: boolean;
  /** Merged mode: items two or more goals make are planned first, sized for all of them. */
  mergeShared: boolean;
  /** Food, ammo, runes and potions fights use are made or bought as steps (off: the bank's, then the shopping list). */
  fightSupplies: boolean;
  /** Farming for the plan: compost (none unless chosen) and plots per category (missing: every unlocked one). */
  farming: PlanFarming;
  /** Settings of every loadout / training search the plan makes. */
  loadout: PlanLoadout;
  /** Item ids the planner takes as free and unlimited (default: empty; farming produce comes from the plots). */
  whitelist: string[];
  /** Item ids the planner treats as nonexistent (default: the pickaxes that come from geodes). */
  blacklist: string[];
  /** False until the lists are read from storage or seeded from the host's defaults. */
  listsReady: boolean;
  /** Per goal tab (tabId): name, colour, done. */
  meta: Record<string, GoalMeta>;
  /** The open tab: "overview" or a tabId. */
  tab: string;
}

/** Display and planning settings for one goal. */
export interface GoalMeta {
  name?: string;
  color: string;
  /** Marked done: listed under "Done", left out of the plan. */
  done?: boolean;
  fightSupplies?: boolean;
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

const MERGE_KEY = "planner.mergeShared";

function loadMerge(): boolean {
  try {
    return localStorage.getItem(MERGE_KEY) === "1";
  } catch {
    return false;
  }
}

/** Turns merged mode ("Run shared steps first") on or off (the plan recomputes: the key changes). */
export function setMergeShared(on: boolean) {
  try {
    localStorage.setItem(MERGE_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ mergeShared: on });
}

const FIGHT_SUPPLIES_KEY = "planner.fightSupplies";

function loadFightSupplies(): boolean {
  try {
    return localStorage.getItem(FIGHT_SUPPLIES_KEY) !== "0";
  } catch {
    return true;
  }
}

const LOADOUT_KEY = "planner.loadout";

function loadLoadout(): PlanLoadout {
  try {
    const raw = localStorage.getItem(LOADOUT_KEY);
    const v = raw ? (JSON.parse(raw) as Partial<PlanLoadout>) : {};
    return {
      prayers: v.prayers === "none" ? "none" : "search",
      imbuement: v.imbuement === "none" ? "none" : "search",
      nonConsumableToolbelt: v.nonConsumableToolbelt === true,
    };
  } catch {
    return DEFAULT_PLAN_LOADOUT;
  }
}

/** Changes the plan's loadout search settings (the plan recomputes: the key changes). */
export function setPlanLoadout(patch: Partial<PlanLoadout>) {
  const loadout = { ...state.loadout, ...patch };
  try {
    localStorage.setItem(LOADOUT_KEY, JSON.stringify(loadout));
  } catch {
    /* kept for this session */
  }
  set({ loadout });
}

const FARMING_KEY = "planner.farming";

function loadFarming(): PlanFarming {
  try {
    const raw = localStorage.getItem(FARMING_KEY);
    if (!raw) return {};
    const p = JSON.parse(raw) as PlanFarming;
    return { compost: typeof p.compost === "string" ? p.compost : undefined, plots: p.plots && typeof p.plots === "object" ? p.plots : undefined };
  } catch {
    return {};
  }
}

const storedLists = loadLists();

// A legacy planner.result contains a different calculation and a different
// progress baseline. Retain the original for rollback and rebuild from goals.
const RESULT_KEY = "planner.worldResult";
const RULES_KEY = "planner.worldRules";

interface StoredResult {
  request: WorldPlanRequest;
  result: WorldPlanResult;
  computedFor: string;
}

function readResult(): StoredResult | undefined {
  try {
    const raw = localStorage.getItem(RESULT_KEY);
    const p = raw ? JSON.parse(raw) as StoredResult : undefined;
    if (p?.request?.mode === "sequence" && Array.isArray(p.result?.stretches) && p.computedFor) return p;
  } catch { /* calculate from the saved list */ }
}

let storedResult = readResult();
// A preview in another workspace must not disconnect the live route.
let followed = storedResult?.result.trackingId ? storedResult : undefined;

function saveResult(value?: StoredResult) {
  storedResult = value;

  try {
    if (value) localStorage.setItem(RESULT_KEY, JSON.stringify(value));
    else localStorage.removeItem(RESULT_KEY);
  } catch {
    // Don't restore a different route on restart if the new one exceeded quota.
    try { localStorage.removeItem(RESULT_KEY); } catch { /* session only */ }
  }
}

function restoredGoals(): Partial<PlanState> {
  return { special: false, since: undefined, result: storedResult?.result, request: storedResult?.request,
    computedFor: storedResult?.computedFor, status: undefined, error: undefined };
}

function loadRules(legacy: boolean): PlannerRules {
  try {
    const raw = localStorage.getItem(RULES_KEY);
    if (raw) return { ...defaultRules, ...JSON.parse(raw) };
  } catch { /* use the migration default */ }
  return { ...defaultRules, protectLocked: !legacy };
}

export function setRules(patch: Partial<PlannerRules>) {
  set({ rules: { ...state.rules, ...patch } });
}

const META_KEY = "planner.goalMeta";
const TAB_KEY = "planner.tab";

function loadMeta(): Record<string, GoalMeta> {
  try {
    const raw = localStorage.getItem(META_KEY);
    const p = raw ? (JSON.parse(raw) as unknown) : {};
    return p && typeof p === "object" && !Array.isArray(p) ? (p as Record<string, GoalMeta>) : {};
  } catch {
    return {};
  }
}

/** The tab the Planner opens on: the goal viewed last, or the Overview when the layout says so. */
function loadTab(): string {
  try {
    if (plannerLayout().openOn === "overview") return "overview";
    return localStorage.getItem(TAB_KEY) ?? "overview";
  } catch {
    return "overview";
  }
}

/** Goal colours, assigned in this order to new tabs (the first one no other tab has). */
export const GOAL_COLORS = ["#7cc4ff", "#ffd166", "#a6e36d", "#ff7eb6", "#c3a6ff", "#ffab70", "#5fd4c4", "#f7768e", "#e0e0e0", "#d4b483"];

const storedGoals = load();

const HUNTING_KEY = "planner.hunting";

function saveHunting(hunting?: Record<string, string>) {
  try { localStorage.setItem(HUNTING_KEY, JSON.stringify(hunting ?? null)); } catch { /* session only */ }
}

function loadHunting(): Record<string, string> | undefined {
  try {
    const raw = localStorage.getItem(HUNTING_KEY);
    if (raw) return JSON.parse(raw) ?? undefined;
  } catch { /* use the old setup */ }
  // Old goals could disagree. Seed the shared choice once, in plan order.
  const first = storedGoals.find(g => Object.keys(g.options?.hunting ?? {}).length)?.options?.hunting;
  if (first) saveHunting(first);
  return first;
}

export function setHunting(hunting?: Record<string, string>) {
  saveHunting(hunting);
  set({ hunting });
}

export type Draft = { name?: string; at: string } & (
  { editor: PlanDocument } | { standalone: WorldPlanRequest }
);
const DRAFTS_KEY = "planner.drafts";
const NAME_KEY = "planner.listName";
function loadWorkspace() {
  try {
    const drafts = JSON.parse(localStorage.getItem(DRAFTS_KEY) ?? "[]") as Draft[];
    return { listName: localStorage.getItem(NAME_KEY) || undefined, drafts: Array.isArray(drafts) ? drafts : [] };
  } catch { return { drafts: [] }; }
}

let state: PlanState = {
  ...loadWorkspace(),
  hunting: loadHunting(),
  ...storedResult,
  goals: storedGoals,
  rules: loadRules(storedGoals.length > 0),
  alwaysBestLoadout: loadAlwaysBest(),
  mergeShared: loadMerge(),
  fightSupplies: loadFightSupplies(),
  farming: loadFarming(),
  loadout: loadLoadout(),
  whitelist: storedLists?.whitelist ?? [],
  blacklist: storedLists?.blacklist ?? [],
  listsReady: !!storedLists,
  meta: loadMeta(),
  tab: loadTab(),
};
state = separateGoals(state);
state = { ...state, meta: withMeta(state.goals, state.meta) };

// Writes the lists back at once, so a migration (logs off the whitelist) sticks.
if (storedLists) saveLists(state);

/** Replaces the whitelist and/or blacklist (an item is on at most one: adding it to one takes it off the other). */
export function setLists(patch: Partial<PlanItemLists>) {
  set({ ...updateLists(state, patch), listsReady: true });
  saveLists(state);
}

let seeding: Promise<void> | undefined;

/** Seeds the lists from the host's defaults the first time (nothing stored yet); no-op afterwards. */
export function ensureLists(): Promise<void> {
  if (state.listsReady) return Promise.resolve();
  seeding ??= defaultLists()
    .then((lists) => {
      if (!state.listsReady) setLists(lists);
    })
    .catch(() => {
      seeding = undefined;
      if (!state.listsReady) set({ error: "Could not load the default item lists. Try planning again." });
    });
  return seeding;
}

/** Puts both lists back to the host's defaults. */
export async function resetLists() {
  setLists(await defaultLists());
}

/** Turns "always use the best loadout" on or off (the plan recomputes: the key changes). */
export function setAlwaysBestLoadout(on: boolean) {
  try {
    localStorage.setItem(ALWAYS_BEST_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ alwaysBestLoadout: on });
}

/** Sets the plan's farming (compost, plots per category); the plan recomputes. */
export function setFarming(farming: PlanFarming) {
  try {
    localStorage.setItem(FARMING_KEY, JSON.stringify(farming));
  } catch {
    /* kept for this session */
  }
  set({ farming });
}

/** Turns fight supplies as steps on or off (the plan recomputes: the key changes). */
export function setFightSupplies(on: boolean) {
  try {
    localStorage.setItem(FIGHT_SUPPLIES_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ fightSupplies: on });
}
const listeners = new Set<() => void>();

function set(patch: Partial<PlanState>) {
  const goalsChanged = patch.goals !== undefined && patch.goals !== state.goals;
  if (goalsChanged && preview) closePreview();
  if (goalsChanged && state.special) {
    stop();
    state = { ...state, ...restoredGoals() };
  }
  state = { ...state, ...patch };
  if (goalsChanged) state = { ...state, meta: withMeta(state.goals, state.meta) };
  const metaChanged = goalsChanged || patch.meta !== undefined;
  try {
    if (goalsChanged) localStorage.setItem(STORAGE_KEY, JSON.stringify(state.goals));
    if (goalsChanged || patch.rules) localStorage.setItem(RULES_KEY, JSON.stringify(state.rules));
    if (metaChanged) localStorage.setItem(META_KEY, JSON.stringify(state.meta));
    if ("listName" in patch) localStorage.setItem(NAME_KEY, state.listName ?? "");
    if (patch.drafts) localStorage.setItem(DRAFTS_KEY, JSON.stringify(state.drafts));
    if (patch.tab !== undefined) localStorage.setItem(TAB_KEY, state.tab);
  } catch {
    /* storage unavailable: kept for this session */
  }
  for (const l of listeners) l();
}

/** Meta for every tab of these goals: existing kept, new tabs get the first free colour, gone tabs dropped. */
function withMeta(goals: PlanGoal[], meta: Record<string, GoalMeta>): Record<string, GoalMeta> {
  const ids = [...new Set(goals.map(tabId))];
  const next: Record<string, GoalMeta> = {};
  for (const id of ids) if (meta[id]) next[id] = meta[id];
  for (const id of ids) {
    if (next[id]) continue;
    const used = new Set(Object.values(next).map((m) => m.color));
    const color = GOAL_COLORS.find((c) => !used.has(c)) ?? GOAL_COLORS[Object.keys(next).length % GOAL_COLORS.length];
    next[id] = { color };
  }
  const same = ids.length === Object.keys(meta).length && ids.every((id) => meta[id] === next[id]);
  return same ? meta : next;
}

export function usePlan(): PlanState {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => preview ?? state,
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

export function applySourcePreview(goal: PlanGoal, request: WorldPlanRequest, result: WorldPlanResult, saveId?: string) {
  stop();
  const goals = state.goals.map(g => g.id === goal.id ? goal : g);
  const computedFor = planKey({ ...state, goals }, request.luck ?? "Practical", saveId);
  const snapshot = { request, result, computedFor };
  set({ goals, ...snapshot, status: undefined, error: undefined });
  saveResult(snapshot);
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
  const goals = state.goals.filter((g) => g.id !== id);
  set({ goals, tab: state.tab === "overview" || goals.some((g) => tabId(g) === state.tab) ? state.tab : "overview" });
}

export function removeGroup(group: string) {
  set({ goals: state.goals.filter((g) => g.group !== group) });
}

export function clearPlan() {
  stop();
  saveResult();
  set({ goals: [], tab: "overview", listName: undefined, ...restoredGoals() });
}

export function tabId(g: PlanGoal): string {
  return g.id;
}

export interface PlanTab {
  id: string;
  goal: PlanGoal;
  meta: GoalMeta;
}

export function planTabs(goals: PlanGoal[], meta: Record<string, GoalMeta>): PlanTab[] {
  return goals.map(goal => ({ id: goal.id, goal, meta: meta[goal.id] ?? { color: GOAL_COLORS[0] } }));
}

export function activeGoals(goals: PlanGoal[], meta: Record<string, GoalMeta>): PlanGoal[] {
  return goals
    .filter((g) => !meta[tabId(g)]?.done)
    .map((g) => {
      const m = meta[tabId(g)];
      return m?.fightSupplies === undefined ? g : { ...g, fightSupplies: m.fightSupplies };
    });
}

export function selectTab(tab: string) {
  if (tab !== state.tab) set({ tab });
}

export function setGoalMeta(tab: string, patch: Partial<GoalMeta>) {
  const cur = state.meta[tab];
  if (!cur) return;
  set({ meta: { ...state.meta, [tab]: { ...cur, ...patch } } });
}

/** Every imported objective is independently editable, including Mastery requirements. */
export function addGoalTab(goals: PlanGoal[]) {
  if (!goals.length) return;
  addGoals(goals);
  selectTab(goals[0].id);
}

export function moveTab(from: number, to: number) {
  const goals = [...state.goals];
  if (from === to || from < 0 || to < 0 || from >= goals.length || to >= goals.length) return;
  const [goal] = goals.splice(from, 1);
  goals.splice(to, 0, goal);
  set({ goals });
}

export function duplicateTab(tab: string) {
  const goals = [...state.goals];
  const i = goals.findIndex(g => g.id === tab);
  if (i < 0) return;
  const id = newGoalId();
  const { name, fightSupplies } = state.meta[tab];
  goals.splice(i + 1, 0, { ...goals[i], id, group: undefined, groupLabel: undefined });
  set({ goals, tab: id });
  setGoalMeta(id, { name: name && name + " (copy)", fightSupplies });
}

// Live plans and estimates have different host job slots. Serialize submissions across both.
// Keep it outside React so navigating to a calculator doesn't cancel the run.
let revision = 0;
let timer: number | undefined;
let estimate = false;
let submitting = Promise.resolve();

function stop() {
  revision++;
  window.clearTimeout(timer);
  timer = undefined;
  const job = state.status;
  if (job?.jobId && !job.finished) void (estimate ? api.worldPreviewCancel : api.worldPlanCancel)(job.jobId).catch(() => undefined);
}

/** A dismissed death warning must never reveal the stopped route again. */
export function discardStopped(id: string) {
  if (followed?.result.trackingId === id) followed = undefined;
  if (storedResult?.result.trackingId === id) saveResult();
  if (state.result?.trackingId === id) set({ result: undefined });
}

export function cancelPlan() {
  if (preview) {
    previewJob?.abort();
    updatePreview({ status: undefined });
    return;
  }
  stop();
  set({ status: undefined });
}

export function planKey(plan: PlanState, luck: LuckLevel, saveId?: string) {
  const { goals, meta, alwaysBestLoadout, whitelist, blacklist, rules, fightSupplies, farming, mergeShared, loadout, hunting } = plan;
  return JSON.stringify({ goals: activeGoals(goals, meta), alwaysBestLoadout, whitelist, blacklist, rules, fightSupplies, farming, mergeShared, loadout, luck, saveId, hunting });
}

function fail(err: unknown, rev: number) {
  if (rev === revision) set({ error: err instanceof Error ? err.message : "Could not plan this goal.", status: undefined });
}

function start(request: WorldPlanRequest, rev: number, key?: string, since?: NamedPlan, previewOnly = false) {
  estimate = previewOnly;
  const poll = previewOnly ? api.worldPreviewStatus : api.worldPlanStatus;
  const cancel = previewOnly ? api.worldPreviewCancel : api.worldPlanCancel;
  const receive = (status: JobStatus<WorldPlanResult>) => {
    if (rev !== revision) return;
    if (status.finished) {
      if (!status.result || status.error) return fail(new Error(status.error || "No plan returned."), rev);
      set({ status, error: undefined, result: status.result, request, computedFor: key, since });
      if (key) {
        const snapshot = { result: status.result, request, computedFor: key };
        if (!previewOnly && status.result.trackingId) followed = snapshot;
        saveResult(snapshot);
      }
      return;
    }
    set({ status });
    timer = window.setTimeout(() => {
      if (rev === revision) void poll(status.jobId).then(receive).catch(e => fail(e, rev));
    }, 250);
  };
  // POST order matters. An earlier request arriving last replaces the later
  // one in the host, even if this client discards the outdated response.
  submitting = submitting.then(async () => {
    if (rev !== revision) return;
    const job = await (previewOnly ? api.worldPreview(request) : api.worldPlan(request));
    if (rev === revision) receive(job);
    else if (!job.finished) void cancel(job.jobId).catch(() => undefined);
  }).catch(e => fail(e, rev));
}

function starting(): JobStatus<WorldPlanResult> {
  return { jobId: "", phase: "starting", done: 0, total: 0, fraction: 0, elapsedMs: 0, hours: 0, finished: false };
}

export async function computePlan(luck: LuckLevel, saveId?: string, follow = false) {
  stop();
  const rev = revision;
  await ensureLists();
  if (rev !== revision || state.special || !state.listsReady) return;
  const goals = activeGoals(state.goals, state.meta);
  const key = planKey(state, luck, saveId);
  const request = plannerRequest(goals, state, luck);
  if (!request) {
    set({ result: undefined, request: undefined, computedFor: key, status: undefined, error: undefined });
    if (!goals.length) saveResult();
    return;
  }
  set({ error: undefined, status: starting(), pendingKey: key });
  try {
    const resolved = await resolvePlotChoices(request, state.farming, api.worldSources);
    if (rev === revision) start(resolved, rev, key, state.since, !follow);
  } catch (e) {
    fail(e, rev);
  }
}

// Preview has its own job and display state. A live calculation may finish
// underneath it without being cancelled or having its answer overwritten.
let preview: PlanState | undefined;
let previewJob: AbortController | undefined;

function updatePreview(patch: Partial<PlanState>) {
  if (!preview) return;
  preview = { ...preview, ...patch };
  for (const listener of listeners) listener();
}

export function closePreview() {
  previewJob?.abort();
  previewJob = undefined;
  preview = undefined;
  for (const listener of listeners) listener();
}

export function previewQuestion(request: WorldPlanRequest) {
  if (estimate && state.status && !state.status.finished) cancelPlan();
  previewJob?.abort();
  previewJob = new AbortController();
  const { signal } = previewJob;
  preview = state;
  updatePreview({ preview: true, special: true, since: undefined, request,
    result: undefined, computedFor: undefined, status: starting(), error: undefined });
  // Serialize POSTs only. Polling should never hold up a replacement preview.
  const submit = submitting.then(() => signal.aborted ? undefined : api.worldPreview(request));
  submitting = submit.then(() => {}, () => {});
  void submit.then(async job => {
    if (!job) return;
    const id = job.jobId;
    const cancel = () => { if (id) void api.worldPreviewCancel(id).catch(() => undefined); };
    if (signal.aborted) { if (!job.finished) cancel(); return; }
    signal.addEventListener("abort", cancel, { once: true });
    try {
      while (!job.finished) {
        updatePreview({ status: job });
        await new Promise(resolve => window.setTimeout(resolve, 250));
        if (signal.aborted) return;
        job = await api.worldPreviewStatus(id);
        if (signal.aborted) return;
      }
      if (!job.result || job.error) throw new Error(job.error || "No forecast returned.");
      updatePreview({ result: job.result, status: job });
    } finally {
      signal.removeEventListener("abort", cancel);
    }
  }).catch(e => {
    if (!signal.aborted) updatePreview({ error: e instanceof Error ? e.message : "Could not preview this goal.", status: undefined });
  });
}

/** Start a standalone plan or rerun a saved plan with live tracking. */
export function runQuestion(request: WorldPlanRequest, since?: NamedPlan) {
  stop();
  set({ special: true, request, since, standaloneName: since?.name, result: undefined, computedFor: undefined, status: starting(), error: undefined });
  start(request, revision, undefined, since);
}

export function setPlanName(name: string) {
  set(state.special ? { standaloneName: name } : { listName: name });
}

export function saveActivePlan(name: string, luck: LuckLevel, saveId?: string) {
  const { special } = state;
  const savedAt = new Date().toISOString();
  // A changed goal or setting invalidates the previous estimate. Save
  // the current editor separately until the user calculates it again.
  const current = special || state.computedFor === planKey(state, luck, saveId);
  let entry: SavedPlan;
  if (current && state.request && state.result) {
    entry = { name, savedAt, request: state.request, result: state.result,
      editor: special ? undefined : capturePlan(state, luck) };
  } else {
    const request = !special && plannerRequest(activeGoals(state.goals, state.meta), state, luck);
    if (!request) return false;
    entry = { name, savedAt, request, editor: capturePlan(state, luck) };
  }
  if (!savePlan(entry)) return false;
  const since = entry.result ? entry : undefined;
  set(special ? { standaloneName: name, since } : { listName: name, since });
  return true;
}

export function forgetDraft(draft: Draft) {
  set({ drafts: state.drafts.filter(d => d !== draft) });
}

// Keep legacy tab IDs stable while switching plans. The saved copy stays
// untouched until the user explicitly saves the reconstructed editor.
const recovered = new WeakMap<SavedPlan, PlanDocument>();
function editorFor(entry: SavedPlan | Draft) {
  if ("standalone" in entry) return;
  if (entry.editor) return separateGoals(entry.editor);
  if (!("request" in entry)) return;
  const cached = recovered.get(entry);
  if (cached) return cached;
  const editor = recoverPlan(entry.request, newGoalId);
  if (editor) {
    editor.meta = withMeta(editor.goals, {});
    recovered.set(entry, editor);
  }
  return editor;
}

function keepStandalone(drafts: Draft[], named: SavedPlan[]) {
  if (!state.special || !state.request) return drafts;
  const request = JSON.stringify(state.request);
  if (named.some(p => JSON.stringify(p.request) === request)
      || drafts.some(d => "standalone" in d && JSON.stringify(d.standalone) === request)) return drafts;
  return [{ standalone: state.request, name: state.standaloneName, at: new Date().toISOString() }, ...drafts];
}

/** A saved estimate may predate Follow. Match the editor that started the current run. */
export function followedPlan(named: SavedPlan[], trackingId?: string, saveId?: string) {
  if (!trackingId) return;
  const direct = named.find(p => p.result?.trackingId === trackingId);
  if (direct || followed?.result.trackingId !== trackingId) return direct;
  const key = followed.computedFor;
  return [...named, ...state.drafts].find(entry => {
    if (!("editor" in entry) || !entry.editor) return false;
    const editor = separateGoals(entry.editor);
    return planKey({ ...state, ...editor, hunting: editor.hunting }, editor.luck, saveId) === key;
  });
}

// Opening the plan already being followed must not restart its counters.
// Loading an estimate leaves Following alone until the user starts a run.
export function openPlan(entry: SavedPlan | Draft, luck: LuckLevel, setLuck: (luck: LuckLevel) => void,
    named: SavedPlan[], trackingId?: string, saveId?: string) {
  // Reserve the current draft's displayed name before switching from either planner.
  if (state.special ? !state.standaloneName : !state.listName && state.goals.length) {
    const names = [...named, ...state.drafts.map(d => ({ name: d.name ?? "" }))];
    if (state.special && state.listName) names.push({ name: state.listName });
    setPlanName(nextPlanName(names));
  }
  const following = !!trackingId && state.result?.trackingId === trackingId;
  const match = "request" in entry ? entry : named.find(p => p.name === entry.name);
  const saved = match?.result ? match : undefined;
  const editor = editorFor(entry);
  const drafts = keepStandalone(state.drafts.filter(d => d !== entry), named);
  if (!editor) {
    const request = "standalone" in entry ? entry.standalone : saved?.request;
    if (!request) return;
    if (following && state.special && JSON.stringify(state.request) === JSON.stringify(request)) {
      set({ since: saved, standaloneName: entry.name });
      return;
    }
    if ("request" in entry) {
      stop();
      set({ drafts, special: true, standaloneName: entry.name, request, result: entry.result, since: saved, computedFor: undefined, status: undefined, error: undefined });
    } else {
      stop();
      set({ drafts, special: true, request, since: saved, standaloneName: entry.name, result: undefined, computedFor: undefined, status: starting(), error: undefined });
      start(request, revision, undefined, saved, true);
    }
    return;
  }
  const current = capturePlan(state, luck);
  const snapshot = planSignature(current);
  const same = (other?: PlanDocument) => other && planSignature(other) === snapshot;
  const unchanged = same(editor) && entry.name === state.listName;
  if (state.goals.length && !unchanged && !named.some(p => p.name === state.listName && same(p.editor ?? recovered.get(p)))
      && !drafts.some(d => "editor" in d && d.name === state.listName && same(d.editor))) {
    drafts.unshift({ editor: current, name: state.listName, at: new Date().toISOString() });
  }
  const { luck: nextLuck, ...settings } = editor;
  const replace = state.special || !unchanged || !following;
  if (replace) {
    stop();
    const key = planKey({ ...state, ...settings, hunting: settings.hunting }, nextLuck, saveId);
    // Keep an active matching run across draft edits. A named snapshot is read-only until Follow.
    if (trackingId && followed?.result.trackingId === trackingId && followed.computedFor === key) {
      saveResult(followed);
    } else if ("request" in entry) {
      saveResult(entry.result ? { computedFor: key, request: entry.request, result: entry.result } : undefined);
    }
    saveLists(settings);
    saveHunting(settings.hunting);
    try {
      localStorage.setItem(ALWAYS_BEST_KEY, settings.alwaysBestLoadout ? "1" : "0");
      localStorage.setItem(MERGE_KEY, settings.mergeShared ? "1" : "0");
      localStorage.setItem(FIGHT_SUPPLIES_KEY, settings.fightSupplies ? "1" : "0");
      localStorage.setItem(LOADOUT_KEY, JSON.stringify(settings.loadout));
      localStorage.setItem(FARMING_KEY, JSON.stringify(settings.farming));
    } catch { /* session only */ }
    setLuck(nextLuck);
  }
  // JSON omits an unset Hunting choice. Clear any choice from the previous plan.
  set({ ...(replace ? restoredGoals() : {}), ...settings, hunting: settings.hunting, listsReady: true, drafts,
    listName: entry.name, since: saved, special: false });
}

/** Standalone plans keep the ordered list available in the plan picker. */
export function openGoalList(named: SavedPlan[]) {
  stop();
  set({ ...restoredGoals(), drafts: keepStandalone(state.drafts, named) });
}
