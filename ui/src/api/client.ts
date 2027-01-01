// SPDX-License-Identifier: MIT
import type {
  AstroConstellation,
  DiagnosticPlanner,
  DiagnosticRunList,
  DiagnosticReview,
  AcquisitionNode,
  AreaInfo,
  TagInfo,
  EnemyDetail,
  EnemySummary,
  EquipmentState,
  ItemDetail,
  ItemSummary,
  StatInfo,
  SaveList,
  GamePaths,
  GamePathsRequest,
  CalcSkill,
  CalcTable,
  SyncStatus,
  TreeOptions,
  CombatRequest,
  CombatResult,
  SimResult,
  SimRequest,
  SimSetup,
  SimSkill,
  SimTarget,
  CombatSetup,
  HelpOverride,
  JobStatus,
  ObjectRef,
  OptimizeRequest,
  OptimizeResult,
  SlayerMaster,
  SlayerMasterRequest,
  SlayerStatus,
  TrainRequest,
  TrainStatus,
  Quest,
  GuideQuest,
  LiveState,
  Money,
  FoodList,
  FoodRequest,
  MasterySkill,
  EligibleEnemy,
  Mastery,
  UpdateInfo,
  UpdateProgress,
  ClassicPlanGoal,
  PlanResult,
  PlanBaseline,
  PlanTrackNode,
  PlanTrack,
  PlanFarming,
  PlanLoadout,
  PlanLists,
  PlanTask,
  PlanPassiveSetup,
  WorldPlanRequest,
  WorldPlanResult,
  WorldRefGoalResult,
  WorldGoalSkill,
  WorldItemSource,
  WorldGuildTask,
  WorldSkillTask,
  WorldAssignments,
  WorldTrack,
} from "./types";

/** Error from the local host API (non-2xx). */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, {
    ...init,
    signal: init?.signal,
    headers: { Accept: "application/json", ...(init?.body ? { "Content-Type": "application/json" } : {}) },
  });
  if (!res.ok) {
    // The host explains bad requests as { error }.
    const detail = await res
      .json()
      .then((b: { error?: string }) => b?.error)
      .catch(() => undefined);
    throw new ApiError(res.status, detail ?? `${init?.method ?? "GET"} ${path}: ${res.status}`);
  }
  if (res.status === 204 || res.status === 202) return undefined as T;
  return (await res.json()) as T;
}

export const api = {
  status: () => request<SyncStatus>("/api/status", { signal: AbortSignal.timeout(2500) }),
  items: () => request<ItemSummary[]>("/api/items"),
  itemStats: () => request<StatInfo[]>("/api/item-stats"),
  itemDetail: (id: string, type?: string) =>
    request<ItemDetail>(`/api/items/${encodeURIComponent(id)}${type ? `?type=${encodeURIComponent(type)}` : ""}`),
  tree: (id: string, o: TreeOptions) =>
    request<AcquisitionNode>(
      `/api/items/${encodeURIComponent(id)}/tree?qty=${o.quantity}&alternatives=${o.alternatives}&depth=${o.depth}` +
        `&quests=${o.quests}&automation=${o.automation}&group=${o.group}&available=${o.available}`,
    ),
  enemies: () => request<EnemySummary[]>("/api/enemies"),
  areas: () => request<AreaInfo[]>("/api/areas"),
  tags: () => request<TagInfo[]>("/api/tags"),
  enemy: (id: string) => request<EnemyDetail>(`/api/enemies/${encodeURIComponent(id)}`),
  equipment: () => request<EquipmentState>("/api/equipment"),
  calcSkills: () => request<CalcSkill[]>("/api/calc"),
  quests: () => request<Quest[]>("/api/quests"),
  questGuide: (id: string) => request<GuideQuest[]>(`/api/quests/${encodeURIComponent(id)}/guide`),
  live: () => request<LiveState>("/api/live"),
  money: () => request<Money>("/api/money"),
  food: (body: FoodRequest = {}) => request<FoodList>("/api/food", { method: "POST", body: JSON.stringify(body) }),
  foodSourceDefaults: () => request<Record<string, string>>("/api/food/sources/defaults"),
  masterySkills: () => request<MasterySkill[]>("/api/mastery"),
  astrology: () => request<AstroConstellation[]>("/api/astrology"),
  astrologyRare: (constellation: string) =>
    request<SimTarget[]>(`/api/astrology/rare?constellation=${encodeURIComponent(constellation)}`),
  mastery: (skill: string) => request<Mastery>(`/api/mastery/${encodeURIComponent(skill)}`),
  masteryTaskEnemies: (task: string) => request<EligibleEnemy[]>(`/api/mastery-task/enemies?task=${encodeURIComponent(task)}`),
  combatAllStart: (body: CombatRequest) => request<JobStatus<CombatResult>>("/api/combat/all", { method: "POST", body: JSON.stringify(body) }),
  combatAllStatus: (id: string) => request<JobStatus<CombatResult>>(`/api/combat/all/${encodeURIComponent(id)}`),
  combatAllCancel: (id: string) => request<void>(`/api/combat/all/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatOptimizeStart: (body: OptimizeRequest) =>
    request<JobStatus<OptimizeResult>>("/api/combat/optimize", { method: "POST", body: JSON.stringify(body) }),
  combatOptimizeStatus: (id: string) => request<JobStatus<OptimizeResult>>(`/api/combat/optimize/${encodeURIComponent(id)}`),
  combatOptimizeCancel: (id: string) => request<void>(`/api/combat/optimize/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatSimStart: (body: SimRequest) => request<JobStatus<SimResult>>("/api/combat/sim", { method: "POST", body: JSON.stringify(body) }),
  combatSimStatus: (id: string) => request<JobStatus<SimResult>>(`/api/combat/sim/${encodeURIComponent(id)}`),
  combatSimCancel: (id: string) => request<void>(`/api/combat/sim/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatTrainStart: (body: TrainRequest) =>
    request<TrainStatus>("/api/combat/train", { method: "POST", body: JSON.stringify(body) }),
  combatTrainStatus: (id: string) => request<TrainStatus>(`/api/combat/train/${encodeURIComponent(id)}`),
  combatTrainCancel: (id: string) => request<void>(`/api/combat/train/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatSlayerMasters: () => request<SlayerMaster[]>("/api/combat/slayer/masters"),
  combatSlayerStart: (body: SlayerMasterRequest) =>
    request<SlayerStatus>("/api/combat/slayer", { method: "POST", body: JSON.stringify(body) }),
  combatSlayerStatus: (id: string) => request<SlayerStatus>(`/api/combat/slayer/${encodeURIComponent(id)}`),
  combatSlayerCancel: (id: string) => request<void>(`/api/combat/slayer/${encodeURIComponent(id)}`, { method: "DELETE" }),
  worldPreview: (req: WorldPlanRequest, baseline?: string) => request<JobStatus<WorldPlanResult>>(
    "/api/world/preview" + (baseline ? "?baseline=" + encodeURIComponent(baseline) : ""), { method: "POST", body: JSON.stringify(req) }),
  worldPreviewStatus: (id: string) => request<JobStatus<WorldPlanResult>>(`/api/world/preview/${encodeURIComponent(id)}`),
  worldPreviewCancel: (id: string) => request<void>(`/api/world/preview/${encodeURIComponent(id)}`, { method: "DELETE" }),
  worldPlan: (req: WorldPlanRequest) => request<JobStatus<WorldPlanResult>>("/api/world/plan", { method: "POST", body: JSON.stringify(req) }),
  worldPlanStatus: (id: string) => request<JobStatus<WorldPlanResult>>(`/api/world/plan/${encodeURIComponent(id)}`),
  worldPlanCancel: (id: string) => request<void>(`/api/world/plan/${encodeURIComponent(id)}`, { method: "DELETE" }),
  worldGoals: () => request<WorldRefGoalResult[]>("/api/world/goals"),
  worldSkills: () => request<WorldGoalSkill[]>("/api/world/skills"),
  worldDrops: () => request<ObjectRef[]>("/api/world/drops"),
  worldSources: (item: string) => request<WorldItemSource[]>(`/api/world/sources?item=${encodeURIComponent(item)}`),
  worldSlayer: () => request<WorldAssignments>("/api/world/slayer"),
  worldSkillTasks: () => request<WorldSkillTask[]>("/api/world/skill-tasks"),
  worldCombatTasks: (withTaskId?: string) =>
    request<WorldGuildTask[]>("/api/world/combat-tasks" + (withTaskId ? `?withTaskId=${encodeURIComponent(withTaskId)}` : "")),
  worldTrack: (route = false) => request<WorldTrack>("/api/world/track" + (route ? "?route=true" : "")),
  worldNoteDone: (id: string) => request<WorldTrack>(`/api/world/track/note/${encodeURIComponent(id)}`, { method: "POST" }),
  worldTrackStop: () => request<void>("/api/world/track", { method: "DELETE" }),
  planStart: (
    goals: ClassicPlanGoal[],
    alwaysBestLoadout = false,
    whitelist: string[] = [],
    blacklist: string[] = [],
    overnight = false,
    fightSupplies = true,
    farming: PlanFarming = {},
    mergeShared = false,
    loadout?: PlanLoadout,
    sellByDefault: string[] = [],
  ) =>
    request<JobStatus<PlanResult>>("/api/plan", {
      method: "POST",
      body: JSON.stringify({ goals, alwaysBestLoadout, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout, sellByDefault }),
    }),
  planStatus: (id: string) => request<JobStatus<PlanResult>>(`/api/plan/${encodeURIComponent(id)}`),
  planCancel: (id: string) => request<void>(`/api/plan/${encodeURIComponent(id)}`, { method: "DELETE" }),
  planInputs: (skills: string[], combat: boolean) =>
    request<{ signature: string }>(`/api/plan/inputs?skills=${encodeURIComponent(skills.join(","))}&combat=${combat}`),
  planProgress: () => request<{ xp: Record<string, number> }>("/api/plan/progress"),
  planTrack: (nodes: PlanTrackNode[], baseline: PlanBaseline) =>
    request<PlanTrack>("/api/plan/progress", { method: "POST", body: JSON.stringify({ nodes, baseline }) }),
  planPassiveSetup: () => request<PlanPassiveSetup>("/api/plan/passive-setup"),
  planListDefaults: () => request<PlanLists>("/api/plan/lists/defaults"),
  planMasteryTask: (task: string) => request<PlanTask>(`/api/plan/mastery-task?task=${encodeURIComponent(task)}`),
  combatSetup: (body: CombatRequest) => request<CombatSetup>("/api/combat/setup", { method: "POST", body: JSON.stringify(body) }),
  helpOverride: (lang: string) =>
    request<HelpOverride>(`/api/help/${encodeURIComponent(lang)}`, { signal: AbortSignal.timeout(2500) }),
  simSkills: () => request<SimSkill[]>("/api/sim"),
  simSetup: (skill: string) => request<SimSetup>(`/api/sim/${skill}`),
  simTargets: (skill: string, action: string) => request<SimTarget[]>(`/api/sim/${skill}/targets?action=${encodeURIComponent(action)}`),
  simRun: (skill: string, body: SimRequest) =>
    request<SimResult>(`/api/sim/${skill}/run`, { method: "POST", body: JSON.stringify(body) }),
  calc: (skill: string, options: Record<string, string | undefined>) => {
    const q = Object.entries(options)
      .filter(([, v]) => v)
      .map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(v as string)}`)
      .join("&");
    return request<CalcTable>(`/api/calc/${skill}${q ? `?${q}` : ""}`);
  },
  update: (force = false) => request<UpdateInfo>(`/api/update${force ? "?force=true" : ""}`),
  updateApply: () => request<void>("/api/update/apply", { method: "POST" }),
  updateProgress: () => request<UpdateProgress>("/api/update/progress"),
  saves: () => request<SaveList>("/api/saves"),
  paths: () => request<GamePaths>("/api/paths"),
  setPaths: (req: GamePathsRequest) =>
    request<GamePaths>("/api/paths", { method: "PUT", body: JSON.stringify(req) }),
  /** The Windows folder picker; path is undefined when cancelled. */
  browseFolder: (kind: "game" | "saves", start?: string) =>
    request<{ path?: string }>("/api/paths/browse", { method: "POST", body: JSON.stringify({ kind, start }) }),
  restart: () => request<void>("/api/restart", { method: "POST" }),
  selectSave: (id: string) =>
    request<void>("/api/saves/selected", { method: "PUT", body: JSON.stringify({ id }) }),
};

// The desktop host uses a folder picker. Browser development returns a binary download.
async function diagnosticPost(action: string, data: unknown) {
  const response = await fetch("/api/diagnostics/" + action, {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Companion-Review": "1" },
    body: JSON.stringify(data),
    cache: "no-store",
    redirect: "error",
  });
  if (!response.ok) {
    const body = await response.json().catch(() => undefined);
    throw new Error(body?.error ?? (response.status === 413 ? "Choose fewer files for this report." : "Diagnostics unavailable. Check the local connection."));
  }
  return response;
}

export const diagnostics = {
  async runs(): Promise<DiagnosticRunList> {
    return (await diagnosticPost("runs", {})).json();
  },
  async review(planner: DiagnosticPlanner, runId: string, includeSave: boolean): Promise<DiagnosticReview> {
    return (await diagnosticPost("review", { planner, runId: runId || null, includeSave })).json();
  },
  async export(planner: DiagnosticPlanner, files: DiagnosticReview["files"]): Promise<string | undefined> {
    const response = await diagnosticPost("export", { planner, files });
    if (response.status === 204) return;
    if (response.headers.get("content-type")?.startsWith("application/zip")) {
      const link = document.createElement("a");
      link.href = URL.createObjectURL(await response.blob());
      link.download = planner === "stable" ? "melvor-report-stable.zip" : "melvor-report-v2-beta.zip";
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(link.href), 30000);
      return "Encrypted ZIP download requested.";
    }
    const { path } = await response.json();
    return "Encrypted ZIP saved to " + path;
  },
};
