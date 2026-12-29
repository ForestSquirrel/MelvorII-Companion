// SPDX-License-Identifier: MIT
import { ActionPicker, SkillPicker, techniqueChoices } from "./PlannerPickers";
import { PlannerDeleteDialog } from "./PlannerDeleteDialog";
import { FloatingPortal, autoUpdate, flip, offset, shift, size, useFloating } from "@floating-ui/react";
import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { CalcRow, CalcSkill, JobStatus, PlanGoal, PlanQuantity, TrainSpot, WorldPlanRequest, WorldPlanResult, WorldSequenceGoal, WorldTrack } from "../api/types";
import { CandidateGear } from "../components/combat/CandidateGear";
import { IconPicker } from "../components/IconPicker";
import { enemyPickerOptions } from "../components/combat/enemyOptions";
import { ItemList, ItemPicker } from "../components/PlannerItemPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import type { GuildLink, TrainingLink } from "../data/Navigation";
import { useFetch } from "../data/useFetch";
import {
  activeGoals, addGoalTab, cancelPlan, computePlan, duplicateTab, moveTab, planKey, planTabs, removeGoal, selectTab,
  setGoalMeta, setPlanName, updateGoal, usePlan, setAlwaysBestLoadout, setFarming, setHunting, ensureLists, resetLists, setLists, setRules,
  GOAL_COLORS, type PlanTab, tabId, discardStopped, followedPlan, openGoalList, runQuestion, openPlan, forgetDraft, previewQuestion, closePreview,
} from "../data/planStore";
import { capturePlan, planSignature } from "../data/planDocument";
import { worldGoal } from "../data/plannerRequest";
import { usePlannerView } from "../data/plannerLayout";
import { LUCK_LEVELS, nextPlanName, useLuck, useNamedPlans, type NamedPlan } from "../data/worldPlans";
import { levelOutlook, planOutlook } from "../data/worldOutlook";
import { formatNumber, SKILL_CAP, VIRTUAL_CAP } from "../lib/format";
import { Quantities } from "./PlannerCommon";
import { goalTitle, n, openGoalEditor, planHours, tabName, type TabStats } from "./plannerLogic";
import { HuntingInputs } from "./NextStepsHunting";
import { DropInputs } from "./NextStepsCombat";
import { WelcomeBack } from "./PlannerProgress";
import { CombatLoadouts } from "./PlannerLoadouts";
import { FutureBank } from "./PlannerExplore";
import { PlanSwitcher } from "./PlanSwitcher";
import { PlannerOverview } from "./PlannerOverview";
import { PlannerViewToggle, RouteViews, type RouteTools } from "./PlannerSteps";
import { plannerRoute, tabProgress, timeOf, type PlannerRoute, type RoutePart } from "./plannerRoute";
import { AddGoalMenu, GoalChoices, GoalDot, GoalTabs, PlanOptions, PlanSearchOptions, Popover } from "./PlannerTabs";
import { type QuickQuestion, CombatStopNotice, ForecastNotice, NamedPlans, PlannerQuestions, PlanView, TrackCard } from "./NextStepsScreen";

const COMBAT_SKILLS: [string, string][] = [
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Prayer", "Prayer"],
  ["MelvorBase:Slayer", "Slayer"],
];

/** Calculator rows per skill (default options, the save's levels), fetched once per save version. */
const rowCache = new Map<string, Promise<CalcRow[]>>();
function calcRows(skill: string, version: string): Promise<CalcRow[]> {
  const key = `${version}|${skill}`;
  let p = rowCache.get(key);
  if (!p) {
    p = api.calc(skill, {}).then((t) => t.rows);
    p.catch(() => rowCache.delete(key));
    rowCache.set(key, p);
  }
  return p;
}

function useCalcRows(skill: string | undefined) {
  const { version } = useGameData();
  return useFetch(skill ? () => calcRows(skill, version) : null, `${version}|${skill ?? ""}`);
}

type Panel = "ask" | "plans" | "bank" | "report";
type OpenQuestion = { revision: number; mode?: QuickQuestion; title?: string; standalone?: boolean; initial?: WorldPlanRequest; guild?: GuildLink; training?: TrainingLink; items?: PlanQuantity[] };

function useFollowing(connected: boolean, readAt?: string, trackingId?: string) {
  const [track, setTrack] = useState<WorldTrack>();
  const [generation, setGeneration] = useState(0);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (!connected) return;
    let alive = true;
    let timer: number;
    const tick = async () => {
      try {
        const updated = await api.worldTrack(true);
        if (!alive) return;
        setFailed(false);
        if (updated.status === "stopped" && updated.trackingId) discardStopped(updated.trackingId);
        setTrack(previous => previous?.trackingId === updated.trackingId && previous?.status === updated.status &&
          previous?.saves === updated.saves && previous?.noteId === updated.noteId &&
          previous?.sequence?.position === updated.sequence?.position && previous?.lastSave === updated.lastSave
          ? previous : updated);
      } catch {
        if (alive) setFailed(true);
      }
      if (alive) timer = window.setTimeout(tick, 5000);
    };
    void tick();
    return () => { alive = false; window.clearTimeout(timer); };
  }, [connected, readAt, trackingId, generation]);
  return { track, failed, refresh: () => setGeneration(i => i + 1) };
}

function jobLabel(status: JobStatus<WorldPlanResult>) {
  const count = status.total > 0 ? ` · ${status.done} / ${status.total}` : "";
  if (status.phase.startsWith("training-")) return `Comparing ${status.trainingSkill ?? "combat"} setups${count}`;
  if (status.phase === "grouping") return `Checking shared supplies${count}`;
  if (status.phase === "sequence") return `Planning goal ${Math.min(status.done + 1, status.total)} of ${status.total}`;
  if (status.phase === "fighting") return `Checking fights and gear${count}`;
  if (status.phase === "loot-gear") return `Comparing loadouts${count} · This can take several minutes`;
  if (status.phase === "confidence") return "Checking the chance of finishing…";
  if (status.phase === "alternatives") return "Comparing activities and upgrades…";
  return "Planning from your save…";
}

export function PlannerScreen({ hostConnected, onOpenCalc, saveReadAt, initialTask, initialTraining }: {
  hostConnected: boolean;
  onOpenCalc: (skill: string, row: string) => void;
  saveReadAt?: string;
  initialTask?: GuildLink;
  initialTraining?: TrainingLink;
}) {
  const plan = usePlan();
  const [luck, setLuck] = useLuck();
  const named = useNamedPlans();
  const { lookup, version, status: { saveId, activeAction, state: syncState } } = useGameData();
  const skills = useFetch(hostConnected ? api.calcSkills : null, `skills|${version}`);
  const world = useFetch(hostConnected ? api.worldSkills : null, `planner-levels|${saveReadAt}`);
  const [panel, setPanel] = useState<Panel | undefined>(initialTask || initialTraining ? "ask" : undefined);
  const [question, setQuestion] = useState<OpenQuestion | undefined>(
    initialTask || initialTraining ? { revision: 0, guild: initialTask, training: initialTraining } : undefined);
  const [draftGoal, setDraftGoal] = useState<PlanGoal>();
  const [allSteps, setAllSteps] = useState(false);
  const [section, setSection] = useState<number>();
  const [deleting, setDeleting] = useState<(typeof plan.drafts)[number]>();
  const [confirmBest, setConfirmBest] = useState(false);
  const [listsOpen, setListsOpen] = useState(false);
  const [huntOpen, setHuntOpen] = useState(false);
  const [farmOpen, setFarmOpen] = useState(false);
  const [original, setOriginal] = useState(false);
  const names = [...named, ...plan.drafts.map(d => ({ name: d.name ?? "" }))];
  if (plan.special && plan.listName) names.push({ name: plan.listName });
  const planName = (plan.special ? plan.standaloneName : plan.listName) ?? nextPlanName(names);
  const saved = named.find(p => p.name === planName);
  const editing = panel == null;
  const report = panel === "report";
  const asking = panel === "ask";
  const explore = report || panel === "bank";
  const oneOff = asking ? !question?.standalone : !!plan.preview;
  const quick = (mode: QuickQuestion, title: string, standalone: boolean) => {
    setQuestion(q => ({ revision: (q?.revision ?? 0) + 1, mode, title, standalone }));
    setPanel("ask");
  };
  const back = () => {
    setPanel(undefined);
    setQuestion(undefined);
    setSection(undefined);
    setOriginal(false);
    if (plan.preview) closePreview();
  };
  useEffect(() => { if (plan.tab !== "overview") setAllSteps(false); }, [plan.tab]);
  const scroll = useRef<HTMLDivElement>(null);
  const toTop = () => scroll.current?.scrollTo({ top: 0 });
  const active = useMemo(() => activeGoals(plan.goals, plan.meta), [plan.goals, plan.meta]);
  const tabs = useMemo(() => planTabs(plan.goals, plan.meta), [plan.goals, plan.meta]);
  const key = planKey(plan, luck, saveId);
  const stale = !plan.special && plan.computedFor !== key;
  const running = !!plan.status && !plan.status.finished;
  const canPlan = !plan.special && active.length > 0;
  const result = stale ? undefined : plan.result;
  const request = stale ? undefined : plan.request;
  const { track, failed, refresh } = useFollowing(hostConnected, saveReadAt, result?.trackingId);
  const route = useMemo(() => result && request
    ? plannerRoute(request, result, plan.special ? [] : active, plan.preview ? undefined : track, original)
    : undefined, [request, result, active, plan.special, plan.preview, track, original]);
  const stats = new Map(tabs.map(t => [t.id, tabProgress(t, route)]));
  const edits = active.map(worldGoal);
  const incomplete = edits.findIndex(x => !x);
  const preview = levelOutlook(world.value ?? [], edits.filter((x): x is WorldSequenceGoal => !!x));
  const invalidReserve = Object.values(plan.rules.keep).some(q => !Number.isInteger(q) || q < 1 || q > 2147483647);
  const current = tabs.find(t => t.id === plan.tab);
  const focused = plan.special && section != null ? route?.parts[section] : undefined;
  const following = route?.active;
  const valid = !!route && !result?.combatStopped && route.track?.status !== "stopped";

  const stopped = route?.track?.status === "stopped";
  const canSave = !running && !stopped && !result?.combatStopped &&
    (plan.special ? !!request && !!result : canPlan && incomplete < 0 && !invalidReserve && plan.listsReady);
  const unsaved = !saved || (!plan.special && saved.editor && planSignature(saved.editor) !== planSignature(capturePlan(plan, luck)))
    || saved.result?.snapshotTime !== result?.snapshotTime
    || (plan.special && JSON.stringify(saved.request) !== JSON.stringify(request));
  const live = useMemo(() => followedPlan(named, track?.tracking ? track.trackingId : undefined, saveId),
    [named, track?.tracking, track?.trackingId, plan.drafts, saveId]);
  const enemies = useFetch(hostConnected && report ? api.enemies : null, report ? "planner-enemies" : "");

  useEffect(() => {
    if (hostConnected) void ensureLists();
  }, [hostConnected]);
  // Editing invalidates an in-flight calculation. Only an explicit action starts another.
  useEffect(() => {
    if (!plan.special && running && plan.pendingKey && plan.pendingKey !== key) cancelPlan();
  }, [plan.special, plan.pendingKey, key, running]);
  useEffect(() => {
    scroll.current?.scrollTo({ top: 0 });
  }, [plan.tab, plan.special, section, panel]);

  const openPart = (p: RoutePart) => {
    setPanel(undefined);
    if (panel === "bank") setOriginal(true);
    if (plan.special) setSection(p.index);
    else if (p.number) selectTab(p.tabId);
    else {
      selectTab("overview");
      requestAnimationFrame(() => {
        const prep = document.getElementById("wm-shared-" + p.index) as HTMLDetailsElement | null;
        if (!prep) return;
        prep.open = true;
        prep.scrollIntoView({ block: "start" });
      });
      return;
    }
    toTop();
  };
  const activate = (entry: Parameters<typeof openPlan>[0]) => {
    setPanel(undefined);
    setQuestion(undefined);
    setSection(0);
    setOriginal(false);
    if (plan.special ? !plan.standaloneName : !plan.listName && plan.goals.length) setPlanName(planName);
    setAllSteps(false);
    openPlan(entry, luck, setLuck, named, track?.tracking ? track.trackingId : undefined, saveId);
    toTop();
  };
  const createPlan = () => {
    const name = nextPlanName(plan.special || plan.goals.length ? [...names, { name: planName }] : names);
    activate({ name, at: new Date().toISOString(), editor: {
      ...capturePlan(plan, luck), goals: [], meta: {}, tab: "overview",
    } });
  };
  const returnToList = () => {
    openGoalList(named);
    setPanel(undefined);
    setQuestion(undefined);
    setOriginal(false);
  };
  const editStandalone = (req: WorldPlanRequest) => {
    if (req.mode === "sequence") return;
    const mode = req.mode;
    const guild = (mode === "task" || mode === "skilltask") && req.taskId ? { mode, id: req.taskId } as GuildLink : undefined;
    setQuestion(q => ({ revision: (q?.revision ?? 0) + 1, title: planName ?? "Edit goal", standalone: true, mode, initial: req, guild }));
    setPanel("ask");
  };
  const ask = (req: WorldPlanRequest, since?: NamedPlan, preview = false) => {
    setPanel(undefined);
    setOriginal(false);
    setSection((req.sequence?.length ?? 0) > 1 || req.then?.length ? undefined : 0);
    if (preview) previewQuestion(req);
    else runQuestion(req, since);
  };
  const prepare = (items: PlanQuantity[]) => {
    setQuestion(q => ({ revision: (q?.revision ?? 0) + 1, items }));
    setPanel("ask");
    toTop();
  };
  const replan = () => {
    setOriginal(false);
    if (plan.preview && request) previewQuestion(request);
    else if (plan.special && request) ask(request, plan.since);
    else void computePlan(luck, saveId, true);
  };
  if (!hostConnected) return <div className="screen"><div className="empty-state">
    <div className="empty-state-title">Planner v2 (Beta) needs the tool running</div>
    <div className="empty-state-text">Connect to the local tool to plan from your save.</div>
  </div></div>;

  const showAll = () => {
    setAllSteps(true);
    selectTab("overview");
    setSection(undefined);
    toTop();
  };
  const common = { onOpenCalc, openPart, saveReadAt, prepare };
  return (
    <div className={"screen planner-screen" + (oneOff ? " is-preview" : "")}>
      {draftGoal && <GoalDialog goal={draftGoal} skills={skills.value ?? []} create close={() => setDraftGoal(undefined)} />}
      {deleting && <PlannerDeleteDialog action="Delete draft" cancel={() => setDeleting(undefined)}
        confirm={() => { forgetDraft(deleting); setDeleting(undefined); }}>
        Remove <strong>{deleting.name ?? ("editor" in deleting ? "Goal list" : "Standalone plan")}</strong> from unsaved drafts?
        {" "}Saved plans stay available.
      </PlannerDeleteDialog>}
      {confirmBest ? (
        <ConfirmDialog
          title="Always use the best loadout?"
          confirm="Enable"
          onConfirm={() => {
            setConfirmBest(false);
            setAlwaysBestLoadout(true);
          }}
          onCancel={() => setConfirmBest(false)}
        >
          <p><strong>This can add several minutes to planning, even for a single skill goal.</strong></p>
          <p>The Planner compares gear you own for up to four enemies per item. It checks possible ingredient drops
            even when the final plan has no fights.</p>
          <p className="sim-hint">For faster planning, leave this off. You can compare gear for individual enemies in the step details.</p>
        </ConfirmDialog>
      ) : null}
      {listsOpen ? <ListsDialog onClose={() => setListsOpen(false)} /> : null}
      {huntOpen && <HuntingDialog saveReadAt={saveReadAt} onClose={() => setHuntOpen(false)} />}
      {farmOpen ? <FarmingDialog onClose={() => setFarmOpen(false)} /> : null}
      <header className="screen-header planner-head">
        {oneOff || asking ? <>
          <div className="planner-mode-title">
            <h1 className="screen-title">{oneOff ? "One-off question" : "Standalone plan"}</h1>
            {oneOff && <span>Preview only · Your plan and live progress stay unchanged</span>}
          </div>
          <div className="planner-header-actions">
            {plan.preview && !asking && <>
              {question && <button className="btn" type="button" data-help="planner.editQuestion" onClick={() => setPanel("ask")}>Edit question</button>}
              {!editing && <button className="btn" type="button" data-help="planner.questionTabs" onClick={() => setPanel(undefined)}>View result</button>}
              {editing && valid && <button className="btn" type="button" data-help="planner.future" onClick={() => setPanel("bank")}>Future bank</button>}
            </>}
            {oneOff ? <button type="button" className="btn btn--primary" data-help="planner.yourGoals" onClick={back}>← Back to my plan</button>
              : <button type="button" className="btn" data-help="planner.closePanel" onClick={() => setPanel(undefined)}>Cancel</button>}
          </div>
        </> : <>
        <h1 className="screen-title">Planner v2 (Beta)</h1>
        <div className="plan-controls">
          <PlanSwitcher key={planName} name={planName} live={live} skills={skills.value ?? []} plans={named} luck={luck} saveId={saveId} canSave={canSave} dirty={!!unsaved}
            activate={activate} create={createPlan} manage={() => setPanel("plans")} returnToList={returnToList} />
        </div>
        <div className="planner-header-actions">
          <nav className="journey-nav" aria-label="Planner views">
            <button type="button" aria-pressed={editing} data-help="planner.plan" onClick={() => setPanel(undefined)}>Plan</button>
            <button type="button" aria-pressed={explore} data-help="planner.explore" disabled={!valid}
              onClick={() => setPanel("bank")}>Explore</button>
          </nav>
          <button type="button" className="btn" data-help="planner.plans" aria-expanded={panel === "plans"}
            onClick={() => setPanel(panel === "plans" ? undefined : "plans")}>Saved plans{named.length ? ` (${named.length})` : ""}</button>
          {editing && plan.special && request && <button type="button" className="btn btn--primary" data-help="planner.editStandalone"
            onClick={() => editStandalone(request)}>Edit goal</button>}
        </div>
        {editing && !plan.special && <div className="plan-settings-row">
          <PlanSearchOptions onBest={() => setConfirmBest(true)} />
          <div className="planner-header-actions">
            {(!active.length || active.some(g => g.kind !== "guildrank")) && <label className="field field--inline" data-help="next.luck"
              title="Chance of finishing each uncertain goal by the time shown. Higher values allow more time or supplies for bad luck.">
              <span className="field-label">Finish chance</span>
              <Select value={luck} onChange={v => setLuck(v as typeof luck)} aria-label="Finish chance">
                {LUCK_LEVELS.map(l => <option key={l.value} value={l.value}>{l.label}<span className="chance-note"> · {l.hint}</span></option>)}
              </Select>
            </label>}
            <PlanOptions onHunting={() => setHuntOpen(true)} onLists={() => setListsOpen(true)} onFarming={() => setFarmOpen(true)} />
            <AddGoalMenu skills={skills.value ?? []} create={setDraftGoal} ask={quick} data-help="planner.add" />
          </div>
        </div>}
        </>}
      </header>
      {editing && !plan.special && tabs.length > 0 && <GoalTabs tabs={tabs} stats={stats} skills={skills.value ?? []} />}
      {editing && plan.special && route && !result?.combatStopped && <div className="planner-tabs wm-tabs" data-help="planner.questionTabs">
        <button type="button" className={`planner-tab planner-tab--overview${!focused ? " is-active" : ""}`} onClick={() => setSection(undefined)}>Overview</button>
        {route.parts.map(p => <button key={p.index} type="button" className={`planner-tab${p === focused ? " is-active" : ""}`}
          onClick={() => openPart(p)}><GoalDot color={GOAL_COLORS[p.index % GOAL_COLORS.length]} />
          <span>{p.number ? p.number + ". " : "Shared · "}{p.title}</span></button>)}
      </div>}
      <div className="planner-scroll" ref={scroll}>
        {explore && <div className="wm-links journey-explore">
          <button type="button" className="btn btn--small" aria-pressed={panel === "bank"} data-help="planner.future" disabled={!valid} onClick={() => setPanel("bank")}>Future bank</button>
          <button type="button" className="btn btn--small" aria-pressed={report} data-help="planner.report" disabled={!valid} onClick={() => setPanel("report")}>Plan details</button>
        </div>}
        {question && <PlannerQuestions initialRequest={question.initial} initialMode={question.mode} title={question.title} standalone={question.standalone} key={question.revision} open={asking}
          initialTask={question.guild} initialTraining={question.training} initialItems={question.items} saveReadAt={saveReadAt}
          onRun={req => ask(req, question.initial ? plan.since : undefined, oneOff)} />}
        {!asking && <>
        {panel === "plans" && <div className="wm-stack">
          <div className="planner-card-head">
            <h2 className="planner-pane-title">Saved plans</h2>
            <button type="button" className="btn btn--ghost btn--small" data-help="planner.closePanel" onClick={() => setPanel(undefined)}>Close</button>
          </div>
          {plan.special && <section className="planner-card wm-tools">
            <strong>{plan.listName ?? "Goal list"} · {tabs.length} {tabs.length === 1 ? "goal" : "goals"}</strong>
            <button className="btn btn--small" type="button" data-help="planner.openPlan" onClick={returnToList}>Open goal list</button>
          </section>}
          <NamedPlans onOpen={activate} skills={skills.value ?? []} />
          {!!plan.drafts.length && <section className="planner-card">
            <h3>Unsaved drafts</h3>
            {plan.drafts.map(draft => <div key={draft.at} className="wm-tools">
              <span>{draft.name ?? ("editor" in draft ? "Goal list" : "Standalone plan")} · {"editor" in draft
                ? draft.editor.goals.length + " goals" : draft.standalone.mode} · {new Date(draft.at).toLocaleString()}</span>
              <div className="wm-links">
                <button className="btn btn--small" type="button" data-help="planner.openPlan" onClick={() => activate(draft)}>Open draft</button>
                <button className="btn btn--ghost btn--small" type="button" data-help="planner.deleteDraft"
                  onClick={() => setDeleting(draft)}>Delete</button>
              </div>
            </div>)}
          </section>}
        </div>}
        {running && plan.status && <div className="wm-tools" data-help="planner.planningScene">
          <span role="status">{jobLabel(plan.status)}</span>
          <span className="planner-hint">{Math.floor(plan.status.elapsedMs / 1000)} s elapsed{plan.status.fraction > 0 ? " · " + Math.floor(100 * plan.status.fraction) + "%" : ""}</span>
          <button type="button" className="btn btn--ghost btn--small" data-help="next.cancel" onClick={cancelPlan}>Cancel calculation</button>
        </div>}
        {editing && result && !route?.track?.tracking && plan.since?.result === result && !unsaved &&
          <p className="planner-hint">Saved estimate · {new Date(result.snapshotTime).toLocaleString()} · Refresh to use your current save.</p>}
        {editing && canPlan && !running && incomplete < 0 && !invalidReserve && !route?.track?.tracking &&
          <div className="wm-links">
            <button type="button" className="btn btn--primary" data-help="planner.calculate"
              id="calculate-plan" onClick={() => { setOriginal(false); void computePlan(luck, saveId); }}>
              {result ? "Refresh estimate" : "Calculate plan"}
            </button>
            <button type="button" className="btn" data-help="planner.follow" onClick={replan}>
              {track?.tracking ? "Follow this plan instead" : "Follow this plan"}
            </button>
            <span className="planner-hint">{plan.rules.quickPlan ? "Using current skilling setup." : "Comparing skilling upgrades."}
              {" "}Follow tracks progress from your latest save.</span>
          </div>}
        {editing && !oneOff && track?.tracking && !route?.track?.tracking && <div className="wm-tools">
          <span className="planner-hint">Still following {live?.name ?? "the previous plan"} · {track.skillName}</span>
          {live && <button className="planner-link" type="button" data-help="planner.openPlan"
            onClick={() => activate(live)}>Return to plan</button>}
          <button className="btn btn--ghost btn--small" type="button" data-help="next.stop"
            onClick={() => void api.worldTrackStop().then(refresh)}>Stop following</button>
        </div>}
        {skills.error && !plan.special && <p className="planner-error" role="alert">{skills.error}</p>}
        {plan.error && <p className="planner-error" role="alert">{plan.error}</p>}
        {!oneOff && failed && <p role="status" className="planner-error">Following could not refresh. Progress may be out of date.</p>}
        {editing && !oneOff && track?.status === "stopped" && <TrackCard track={track} onItems={prepare} onRefresh={refresh} />}
        {editing && !running && route?.track?.tracking && <>
          {route.track.recap && <WelcomeBack key={route.track.recap.at} recap={route.track.recap} />}
          <TrackCard track={route.track} planName={planName} onItems={prepare} onRefresh={refresh}
            part={following} parts={route.parts} key={route.track.trackingId}
            activeAction={!failed && syncState === "synced" ? activeAction : undefined}
            onCurrent={following && (plan.special ? following !== focused : following.tabId !== current?.id)
              ? () => { setOriginal(false); openPart(following); } : undefined}
            instruction={!route.track.saves && !route.track.noteId ? result?.next : undefined} />
        </>}
        {editing && !plan.special && <ForecastNotice range={preview} preview />}
        {editing && !plan.special && invalidReserve && <p role="alert" className="planner-error">Choose a positive whole amount to keep for each reserved item.</p>}
        {editing && !plan.special && incomplete >= 0 && <p className="planner-hint" role="status">
          Finish setting up goal {incomplete + 1} to calculate the plan.{" "}
          <button className="planner-link" type="button" data-help="planner.editGoal" onClick={() => {
            const goal = active[incomplete];
            selectTab(tabId(goal));
            openGoalEditor(goal.id);
          }}>Edit goal</button>
        </p>}
        {result?.combatStopped && <CombatStopNotice reason={result.outOfReach} />}
        {valid && route && request && result && panel !== "plans" && <>
          {panel === "bank" && <FutureBank key={result.snapshotTime} route={route} openPart={openPart} />}
          {editing && <>
            {plan.special && <ForecastNotice range={planOutlook(result)} />}
            {plan.special && !oneOff && !route.track?.tracking && !running && <div className="wm-tools planner-hint">
              <span>{track?.tracking ? "Another plan is being followed." : "Not following."} Following starts fresh from your latest save.</span>
              <button type="button" className="btn" data-help="planner.follow" onClick={replan}>
                {track?.tracking ? "Follow this plan instead" : "Follow this plan"}
              </button>
            </div>}
            {result.outOfReach && !result.reached && <p className="next-out" role="status">{result.outOfReach}
              {request.quickPlan && !request.sequence?.some(g => g.mode === "guildrank") && " If an upgrade could unlock this route, enable Compare skilling upgrades above."}</p>}
            <div className="wm-tools">
              <span className="planner-hint">{request.mode === "advance"
                ? route.remaining ? "Remaining to the reference level" : planHours(request.hours) + " window · " + planHours(result.bestHours) + " saved"
                : (route.remaining ? "Time left " : "Estimated time ") + planHours(timeOf(route.parts))}
                {request.sequence?.some(g => g.mode === "guildrank")
                  ? " · Guild ranks use expected rates"
                  : <> · {LUCK_LEVELS.find(l => l.value === (request.luck ?? "Practical"))?.label} finish chance per goal</>}
                {route.remaining && route.active && route.active.index < route.parts.length - 1 ? " · Later goals use the original estimates" : ""}
              </span>
              <div className="planner-header-actions">
                {editing && route.track?.tracking && (route.remaining || original) && <button className="btn btn--ghost btn--small" type="button"
                  data-help="planner.original" onClick={() => setOriginal(!original)}>{original ? "Remaining" : "Original plan"}</button>}
                <button className="btn btn--ghost btn--small" type="button" data-help="planner.report"
                  onClick={() => setPanel("report")}>Plan details</button>
                {(oneOff || route.track?.tracking) && <button className="btn btn--small" type="button" data-help="planner.recompute" disabled={running} onClick={replan}>
                  {oneOff ? "Refresh preview" : "Re-plan from here"}
                </button>}
              </div>
            </div>
          </>}
          {report && <div className="wm-stack wm-report">
            <p className="planner-hint">Original calculation · {new Date(result.snapshotTime).toLocaleString()}</p>
            <PlanView request={request} result={result} since={plan.since?.result === result ? undefined : plan.since} onItems={prepare} enemies={enemies.value ?? []} />
          </div>}
        </>}
        {editing && (!result || stopped || result.combatStopped) && !running && plan.special &&
          <div><button className="btn btn--small" data-help="planner.recompute" type="button" onClick={replan}>{oneOff ? "Retry preview" : "Plan from current save"}</button></div>}
        {editing && (!plan.special && !tabs.length ? (
          <section className="planner-card journey-start">
            <h2 className="planner-pane-title">What do you want to achieve?</h2>
            <GoalChoices skills={skills.value ?? []} create={setDraftGoal} ask={quick} />
            <a className="empty-state-link" data-help-open="planner#about" href="#help">How Planner v2 works</a>
          </section>
        ) : !plan.special && current ? (
          <GoalTabView showAll={showAll} key={current.id} tab={current} tabs={tabs} stats={stats.get(current.id)}
            route={stopped || result?.combatStopped ? undefined : route} skills={skills.value ?? []} {...common} />
        ) : !plan.special && !route ? (
          <section className="planner-card wm-stack">
            <h2 className="planner-pane-title">Goals</h2>
            {tabs.map((t, i) => <div key={t.id} className="wm-tools">
              <GoalDot color={t.meta.color} />
              <button type="button" className="planner-link" data-help="planner.link" onClick={() => selectTab(t.id)}>
                {i + 1}. {tabName(t, skills.value ?? [], lookup)}{t.meta.done && " · Set aside"}
              </button>
            </div>)}
          </section>
        ) : route && !stopped && !result?.combatStopped && (focused ?
          <QuestionView key={focused.tabId} route={route} part={focused} {...common} />
          : <PlannerOverview allSteps={allSteps} setAllSteps={setAllSteps} route={route} tabs={plan.special ? [] : tabs} skills={skills.value ?? []} {...common} />))}
        </>}
      </div>
    </div>
  );
}

function QuestionView({ part, route, ...tools }: RouteTools & { route: PlannerRoute; part: RoutePart }) {
  const [view, setView] = usePlannerView("question");
  return <div className="planner-goaltab">
    <div className="planner-pane-head">
      <h2 className="planner-pane-title">{part.title}</h2>
      <PlannerViewToggle value={view} onChange={setView} />
    </div>
    <CombatLoadouts route={route} parts={[part]} />
    <RouteViews route={route} parts={[part]} view={view} {...tools} />
  </div>;
}

function GoalTabView({ tab, tabs, stats, route, skills, showAll, ...tools }: RouteTools & {
  showAll: () => void; tab: PlanTab; tabs: PlanTab[]; stats?: TabStats; route?: PlannerRoute; skills: CalcSkill[];
}) {
  const { lookup } = useGameData();
  const [view, setView] = usePlannerView(tab.id);
  const [edit, setEdit] = useState(false);
  const [renaming, setRenaming] = useState(false);
  const name = tabName(tab, skills, lookup);
  const goal = tab.goal;
  const position = tabs.indexOf(tab);
  const owned = goal.kind === "item" && goal.item && goal.useBank !== false ? lookup(goal.item, "Item")?.owned : undefined;
  const done = !!tab.meta.done;
  const active = tabs.filter(t => !t.meta.done);
  const index = active.indexOf(tab);
  const parts = route?.parts.filter(p => p.tabId === tab.id) ?? [];
  return (
    <div className="planner-goaltab">
      <div className="planner-pane-head">
        <div className="planner-goaltab-title">
          <h2 className="planner-pane-title">
            <GoalDot color={tab.meta.color} size={12} />
            {renaming ? (
              <input
                className="planner-rename"
                autoFocus
                defaultValue={name}
                onBlur={(e) => {
                  setGoalMeta(tab.id, { name: e.target.value.trim() || undefined });
                  setRenaming(false);
                }}
                onKeyDown={(e) => {
                  if (e.key === "Enter") (e.target as HTMLInputElement).blur();
                  if (e.key === "Escape") setRenaming(false);
                }}
              />
            ) : (
              <button type="button" className="planner-name-btn" title="Rename" data-help="planner.rename" onClick={() => setRenaming(true)}>
                {name}
              </button>
            )}
          </h2>
          <p className="screen-subtitle">
            {done ? "Marked done — not in the plan" : `Goal ${index + 1} of ${active.length}`}
            {!done && owned != null && ` · ${formatNumber(owned)} in bank`}
            {stats?.planned && !done ? (
              <>
                {" · "}
                <b>{planHours(stats.hours)}</b>
                {stats.fraction !== undefined ? ` · ${Math.round(stats.fraction * 100)} % done by your save` : ""}
              </>
            ) : null}
          </p>
        </div>
        <div className="planner-header-actions">
          <button type="button" className="btn" id={"planner-goal-" + goal.id} data-help="planner.editGoal"
            aria-expanded={edit} onClick={() => setEdit(true)}>Edit goal</button>
          {edit && <GoalDialog goal={goal} skills={skills} close={() => setEdit(false)} />}
          {route && route.parts.length > 1 && <button className="btn btn--small" type="button"
            data-help="planner.allSteps" onClick={showAll}>All steps</button>}
          {!done && route && <PlannerViewToggle value={view} onChange={setView} />}
          <Popover label="⋯" className="btn" data-help="planner.goalMenu" title="Goal actions">
            {(close) => (
              <>
                <button type="button" className="planner-pop-item" onClick={() => (close(), setRenaming(true))}>
                  Rename
                </button>
                <div className="planner-pop-colors" role="group" aria-label="Colour">
                  {GOAL_COLORS.map((c) => (
                    <button
                      key={c}
                      type="button"
                      className={`planner-swatch${c === tab.meta.color ? " is-active" : ""}`}
                      style={{ background: c }}
                      title="Goal colour"
                      onClick={() => setGoalMeta(tab.id, { color: c })}
                    />
                  ))}
                </div>
                <button type="button" className="planner-pop-item" data-help="planner.move" disabled={position === 0}
                  onClick={() => (close(), moveTab(position, position - 1))}>Move earlier</button>
                <button type="button" className="planner-pop-item" data-help="planner.move" disabled={position === tabs.length - 1}
                  onClick={() => (close(), moveTab(position, position + 1))}>Move later</button>
                <button type="button" className="planner-pop-item" onClick={() => (close(), duplicateTab(tab.id))}>
                  Duplicate
                </button>
                <button type="button" className="planner-pop-item" onClick={() => (close(), setGoalMeta(tab.id, { done: !done }))}>
                  {done ? "Back into the plan" : "Mark done"}
                </button>
                <button
                  type="button"
                  className="planner-pop-item planner-pop-item--bad"
                  onClick={() => {
                    close();
                    removeGoal(tab.id);
                  }}
                >
                  Remove goal
                </button>
              </>
            )}
          </Popover>
        </div>
      </div>

      {!done && route && <CombatLoadouts route={route} parts={parts} />}
      {tab.meta.name && <span className="planner-hint">{goalTitle(goal, skills, lookup)}</span>}
      {!done && goal.kind !== "note" && goal.kind !== "sell" && <GoalSettings tab={tab} />}
      {!done && !route && goal.sources &&
        Object.keys(goal.sources ?? {}).map(item =>
          <button type="button" className="planner-link" data-help="planner.resetSource" key={goal.id + item} onClick={() => {
            const sources = { ...goal.sources };
            const farming = { ...goal.farming };
            delete sources[item];
            delete farming[item];
            updateGoal(goal.id, { sources, farming });
          }}>Undo source · {lookup(item, "Item")?.name ?? item} → {goal.sources![item].split(":").pop()?.replace(/([a-z])([A-Z])/g, "$1 $2")}</button>)}
      {!done && route && <RouteViews route={route} parts={parts} view={view} {...tools} />}
    </div>
  );
}

const BANK_KINDS = new Set(["item", "level", "action", "technique"]);

/** One bank toggle for the tab, with an optional fight supply override. */
function GoalSettings({ tab }: { tab: PlanTab }) {
  const plan = usePlan();
  const on = tab.goal.useBank !== false;
  const cycle = (v: boolean | undefined): boolean | undefined => (v === undefined ? true : v ? false : undefined);
  const chip = (label: string, own: boolean | undefined, planValue: boolean, key: "fightSupplies") => (
    <button
      type="button"
      className={`planner-chip${own === undefined ? " is-inherited" : own ? " is-on" : " is-off"}`}
      title={own === undefined ? `As the Plan options (${planValue ? "on" : "off"}); click to set it for this goal` : "Set for this goal; click to change"}
      onClick={() => setGoalMeta(tab.id, { [key]: cycle(own) })}
    >
      {label}: {own === undefined ? `plan (${planValue ? "on" : "off"})` : own ? "on" : "off"}
    </button>
  );
  return (
    <div className="planner-goal-settings">
      <span className="planner-hint">Goal settings</span>
      {tab.goal.kind === "level" && tab.goal.method === "chosen" && !!tab.goal.rows?.length && (
        <button type="button" className="planner-chip is-on" data-help="planner.clearTrainingFilter"
          title="Allow all training activities for this goal" aria-label="Clear whole-goal activity restriction"
          onClick={() => updateGoal(tab.id, { method: "selfsufficient", rows: undefined })}>
          Whole goal · {tab.goal.rows.length === 1 ? "1 activity" : tab.goal.rows.length + " activities"} ×
        </button>
      )}
      {tab.goal.kind === "level" && tab.goal.openingRow && (
        <button type="button" className="planner-chip is-on" data-help="planner.clearOpening"
          title="Let the planner choose the first activity"
          aria-label="Clear first activity"
          onClick={() => updateGoal(tab.id, { openingRow: undefined, openingName: undefined })}>
          First · {tab.goal.openingName ?? tab.goal.openingRow.split(":").pop()} ×
        </button>
      )}
      {BANK_KINDS.has(tab.goal.kind) ? (
        <button
          type="button"
          className={`planner-chip${on ? " is-on" : " is-off"}`}
          data-help="planner.goalBank"
          title="Use what the bank holds for this goal"
          onClick={() => updateGoal(tab.id, { useBank: !on })}
        >
          Count bank: {on ? "on" : "off"}
        </button>
      ) : null}
      <span className="planner-chip-wrap" data-help="planner.goalSupplies">
        {chip("Fight supplies", tab.meta.fightSupplies, plan.fightSupplies, "fightSupplies")}
      </span>
    </div>
  );
}

const KIND_LABEL: Record<PlanGoal["kind"], string> = {
  level: "Level",
  action: "Action",
  item: "Get item",
  combat: "Combat",
  kill: "Fight",
  technique: "Technique",
  guildrank: "Mastery Guild rank",
  note: "Checklist",
  drops: "Combat drop",
  sell: "Sell",
};

/** Delay before a typed number applies (each change re-plans, so not on every keystroke). */
const NUMBER_APPLY_MS = 700;

/**
 * A whole-number field that applies itself: a valid number shortly after typing stops, on Enter or leaving the field,
 * and when its editor closes; an invalid one goes back to the value on leaving.
 */
function NumberInput({ value, min = 1, max, onChange, width = 70, label = "Quantity" }: { label?: string; value?: number; min?: number; max?: number; onChange: (v: number) => void; width?: number }) {
  const [text, setText] = useState(String(value ?? ""));
  useEffect(() => setText(String(value ?? "")), [value]);
  const parse = (t: string) => {
    const v = Math.round(Number(t));
    return t.trim() !== "" && Number.isFinite(v) && v >= min && (max === undefined || v <= max) ? v : undefined;
  };
  // The latest text and callback, for the apply on unmount.
  const latest = useRef({ text, value, onChange, parse });
  latest.current = { text, value, onChange, parse };
  useEffect(() => {
    const v = parse(text);
    if (v === undefined || v === value) return;
    const t = window.setTimeout(() => onChange(v), NUMBER_APPLY_MS);
    return () => window.clearTimeout(t);
    // Re-armed by typing only; value / onChange changes come with a re-render that re-reads them.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);
  useEffect(
    () => () => {
      const { text: t, value: cur, onChange: apply, parse: p } = latest.current;
      const v = p(t);
      if (v !== undefined && v !== cur) apply(v);
    },
    [],
  );
  const commit = () => {
    const v = parse(text);
    if (v !== undefined) {
      if (v !== value) onChange(v);
    } else setText(String(value ?? ""));
  };
  return (
    <input
      className="planner-num" aria-label={label}
      style={{ width }}
      inputMode="numeric"
      value={text}
      onChange={(e) => setText(e.target.value)}
      onBlur={commit}
      onKeyDown={(e) => e.key === "Enter" && commit()}
    />
  );
}

/** "Count bank" for item, level and action goals (on by default). */
function CountBank({ goal, set, title }: { goal: PlanGoal; set: (patch: Partial<PlanGoal>) => void; title: string }) {
  return (
    <label className="toggle planner-toggle" data-help="planner.useBank" title={title}>
      <input type="checkbox" checked={goal.useBank ?? true} onChange={(e) => set({ useBank: e.target.checked })} />
      count bank
    </label>
  );
}

type GoalPatch = (patch: Partial<PlanGoal>) => void;

function GoalDialog({ goal, skills, create, close }: {
  goal: PlanGoal; skills: CalcSkill[]; create?: boolean; close: () => void;
}) {
  const [draft, setDraft] = useState(goal);
  const set: GoalPatch = patch => setDraft(prev => ({ ...prev, ...patch }));
  const valid = !!worldGoal(draft);
  function finish(apply: boolean) {
    if (apply && valid) {
      if (create) addGoalTab([draft]);
      else updateGoal(goal.id, draft);
    }
    close();
    requestAnimationFrame(() => (document.getElementById("planner-goal-" + goal.id)
      ?? document.querySelector<HTMLElement>('[data-help="planner.add"]'))?.focus());
  }
  return <ConfirmDialog title={(create ? "Add goal · " : "Edit goal · ") + KIND_LABEL[goal.kind]}
    confirm={create ? "Add goal" : "Apply"} disabled={!valid} onConfirm={() => finish(true)} onCancel={() => finish(false)}>
    <div className="planner-goal-edit" data-help="planner.goalDraft"><GoalEditor goal={draft} skills={skills} set={set} /></div>
    {draft.label && draft.kind !== "note" && <div className="planner-goal-label">{draft.label}</div>}
    {draft.kind === "combat" && draft.spot && <CombatSpotView spot={draft.spot} searched={false} />}
    {!valid && <p className="planner-hint">Complete the required fields to save this goal.</p>}
  </ConfirmDialog>;
}

function DropEditor({ goal, set }: { goal: PlanGoal; set: GoalPatch }) {
  const drops = useFetch(api.worldDrops, "world-drops");
  return drops.error ? <span className="planner-error">{drops.error}</span> :
    <DropInputs drops={drops.value ?? []} item={goal.item} quantity={goal.quantity ?? 1}
      onItem={item => set({ item })} onQuantity={quantity => set({ quantity })} />;
}

function GoalEditor({ goal, skills, set }: { goal: PlanGoal; skills: CalcSkill[]; set: GoalPatch }) {
  switch (goal.kind) {
    case "level":
      return (
        <>
          <span data-help="planner.skill">
            <SkillPicker skills={skills} value={goal.skill}
              onChange={skill => set({ skill, rows: [], openingRow: undefined, openingName: undefined })} />
          </span>
          <span data-help="planner.levels">{(goal.target ?? 0) > SKILL_CAP ? "to virtual level" : "to level"}</span>
          <NumberInput label="Target level" value={goal.target} max={VIRTUAL_CAP} onChange={(target) => set({ target })} width={52} />
          <Select value={goal.method ?? "selfsufficient"} data-help="planner.method"
            onChange={(v) => set({ method: v as PlanGoal["method"], openingRow: undefined, openingName: undefined })}>
            <option value="selfsufficient">fastest, counting inputs</option>
            <option value="fastest">highest XP/h, then supply inputs</option>
            <option value="chosen">with chosen actions</option>
          </Select>
          {goal.method === "chosen" && goal.skill ? <RowPicker key={goal.skill} skill={goal.skill} selected={goal.rows ?? []}
            onChange={(rows) => set({ rows, openingRow: undefined, openingName: undefined })} /> : null}
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first and cost nothing when actions are compared" />
        </>
      );
    case "action":
      return (
        <>
          <span data-help="planner.skill">
            <SkillPicker skills={skills} value={goal.skill}
              onChange={skill => set({ skill, rowId: undefined, rowName: undefined, rows: undefined })} />
          </span>
          {goal.skill && !goal.rowId && goal.rows?.length ? (
            <>
              <span>any of</span>
              <RowPicker key={goal.skill} skill={goal.skill} selected={goal.rows} onChange={(rows) => set({ rows })} />
            </>
          ) : goal.skill ? (
            <RowSelect key={goal.skill} skill={goal.skill} value={goal.rowId} name={goal.rowName} onChange={(r) => set({ rowId: r.id, rowName: r.name, rows: undefined })} />
          ) : null}
          <span>×</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} />
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first" />
        </>
      );
    case "drops":
      return <DropEditor goal={goal} set={set} />;
    case "sell":
    case "item":
      return (
        <>
          <ItemPicker value={goal.item} onChange={(item) => set({ item })} />
          <span>×</span>
          <NumberInput value={goal.quantity} onChange={(quantity) => set({ quantity })} />
          {goal.kind === "item" && <CountBank goal={goal} set={set} title="Off: from scratch, the item and its inputs all made (your bank is ignored)" />}
        </>
      );
    case "combat":
      return (
        <>
          <span className="planner-combat-skills">
            {COMBAT_SKILLS.map(([id, name]) => (
              <label key={id} className="toggle planner-toggle">
                <input
                  type="checkbox"
                  checked={(goal.skills ?? []).includes(id)}
                  onChange={(e) =>
                    set({
                      skills: e.target.checked ? [...(goal.skills ?? []), id] : (goal.skills ?? []).filter((s) => s !== id),
                      xpPerHour: undefined,
                      spot: undefined, trainAt: undefined,
                      label: undefined,
                    })
                  }
                />
                {name}
              </label>
            ))}
          </span>
          <span data-help="planner.levels">{(goal.target ?? 0) > SKILL_CAP ? "to virtual level" : "to level"}</span>
          <NumberInput label="Target level" value={goal.target} max={VIRTUAL_CAP} onChange={(target) => set({ target })} width={52} />
          {goal.xpPerHour || goal.trainAt ? (
            <span className="planner-combat-rate" title="XP per hour from the training spot it was added from">
              at {goal.label ?? "a training spot"}{" "}
              <button type="button" className="btn btn--ghost btn--small" title="Let the planner search for a training spot" data-help="planner.clearSpot" onClick={() => set({ xpPerHour: undefined, label: undefined, spot: undefined, trainAt: undefined })}>
                ✕
              </button>
            </span>
          ) : (
            <span className="planner-hint">best spot with items you have</span>
          )}
        </>
      );
    case "kill":
      // Added by hand (not from a Mastery task): pick the enemy and, optionally, the style.
      if (!goal.group && (goal.enemies?.length ?? 0) <= 1 && (!goal.measure || goal.measure === "kills"))
        return (
          <>
            <span>Kill</span>
            <EnemySelect value={goal.enemies?.[0]} onChange={(id, name) => set({ enemies: [id], label: name })} />
            <span>×</span>
            <NumberInput value={goal.count} onChange={(count) => set({ count })} width={72} />
            <Select value={goal.style ?? ""} data-help="planner.killStyle" onChange={(v) => set({ style: v || undefined, stance: undefined })}>
              {KILL_STYLES.map(([id, name]) => (
                <option key={id} value={id}>
                  {name}
                </option>
              ))}
            </Select>
          </>
        );
      return (
        <>
          <span>Fight:</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} width={72} />
          <span data-help="planner.killGoal" title={goal.enemies?.length ? `${goal.enemies.length} eligible enemies` : undefined}>
            {goal.measure === "damage" ? "damage" : goal.measure === "hits" ? `hits of ≥ ${goal.minHit ?? 0} damage` : goal.measure === "evades" ? "enemy attacks evaded" : "kills"} on {goal.enemies?.length === 1 ? "its enemy" : `any of ${goal.enemies?.length ?? 0} eligible enemies`}
            {goal.style || goal.stance ? ` (${[goal.style, goal.stance].filter(Boolean).map((id) => id!.slice(id!.indexOf(":") + 1)).join(", ")} only)` : ""}
          </span>
        </>
      );
    case "guildrank":
      return <GuildRankEditor goal={goal} skills={skills} set={set} />;
    case "technique":
      return (
        <>
          <TechniqueSelect value={goal.technique} onChange={(technique) => set({ technique })} />
          <span>technique to level</span>
          <NumberInput label="Target level" value={goal.target} max={40} onChange={(target) => set({ target })} width={52} />
          <CountBank goal={goal} set={set} title="Off: from scratch, course inputs (entry tickets…) all made (your bank is ignored). On: inputs the bank holds are used first" />
        </>
      );
    case "note":
      return <input className="planner-note-input" value={goal.text ?? ""} placeholder="Something to do…" onChange={(e) => set({ text: e.target.value })} />;
  }
}

const KILL_STYLES: [string, string][] = [
  ["", "any style"],
  ["MelvorBase:Melee", "Melee only"],
  ["MelvorBase:Ranged", "Ranged only"],
  ["MelvorBase:Magic", "Magic only"],
];

/** The enemies you can fight outside a dungeon: the Combat sim's picker, by area. */
function EnemySelect({ value, onChange }: { value?: string; onChange: (id: string, name: string) => void }) {
  const setup = useFetch(() => api.simSetup("combat"), "combat-enemies");
  const options = useMemo(() => enemyPickerOptions(setup.value?.actions ?? [], { dungeons: false }), [setup.value]);
  return (
    <span data-help="planner.killEnemy">
      <IconPicker
        value={value}
        options={options}
        placeholder={setup.loading ? "Loading…" : "Enemy…"}
        title="Pick an enemy (by area)"
        portal
        onChange={(id) => {
          const e = id ? options.find((o) => o.id === id) : undefined;
          if (e) onChange(e.id, e.name);
        }}
      />
    </span>
  );
}

function GuildRankEditor({ goal, skills, set }: { goal: PlanGoal; skills: CalcSkill[]; set: GoalPatch }) {
  const available = skills.filter(s => s.guildSkill);
  const entity = available.find(s => s.key === goal.skill)?.guildSkill;
  const detail = useFetch(entity ? () => api.mastery(entity) : null, "planner-guild|" + entity);
  const guild = detail.value?.id === entity ? detail.value : undefined;
  const selected = guild?.ranks.find(r => r.id === goal.rankId);
  const options = guild?.ranks.filter(r => !r.reached || r.id === goal.rankId) ?? [];
  const next = options[0];
  useEffect(() => {
    if (!goal.skill && available.length) set({ skill: available[0].key });
    else if (next && !goal.rankId) set({ rankId: next.id, rankName: next.name });
  }, [available, next, goal.skill, goal.rankId, set]);
  return <div className="wm-stack">
    <div className="wm-tools">
      <span data-help="planner.guildRank">
        <SkillPicker label="Guild skill" skills={available} value={goal.skill}
          onChange={skill => set({ skill, rankId: undefined, rankName: undefined })} />
      </span>
      {options.length > 0 && <Select data-help="planner.guildRank" value={goal.rankId ?? ""} onChange={rankId =>
        set({ rankId, rankName: options.find(r => r.id === rankId)?.name })}>
        {options.map(r => <option key={r.id} value={r.id}>{r.name} · {r.pointsRequired} pts</option>)}
      </Select>}
    </div>
    {!guild ? <span>{detail.error || "Loading Guild ranks…"}</span> : <>
      <span>{guild.currentRank} · {guild.points} points
        {selected && !selected.reached ? " · " + (selected.pointsRequired - guild.points) + " more needed" :
          !options.length ? " · All ranks reached" : selected?.reached ? " · Rank reached" : ""}</span>
      <span className="planner-hint">The planner compares time per point, including supplies. Earlier goals can earn points too.</span>
    </>}
  </div>;
}

/** The Agility techniques (those the courses give XP to), with their current level. */
function TechniqueSelect({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const rows = useCalcRows("agility");
  const options = useMemo(() => techniqueChoices(rows.value ?? []), [rows.value]);
  return <span data-help="planner.technique">
    <IconPicker portal searchable label="Agility technique" value={value} options={options} disabled={!options.length}
      placeholder={value ? value.slice(value.indexOf(":") + 1) : rows.loading ? "Loading…" : "Choose a technique"}
      onChange={id => { if (id) onChange(id); }} />
    {rows.error && <span className="planner-error" role="alert">{rows.error}</span>}
  </span>;
}

function RowSelect({ skill, value, name, onChange }: {
  skill: string; value?: string; name?: string; onChange: (row: CalcRow) => void;
}) {
  const rows = useCalcRows(skill);
  return <span data-help="planner.action">
    <ActionPicker rows={rows.value ?? []} loading={rows.loading} value={value} fallback={name ?? value} onPick={onChange} />
    {rows.error && <span className="planner-error" role="alert">{rows.error}</span>}
  </span>;
}

function RowPicker({ skill, selected, onChange }: { skill: string; selected: string[]; onChange: (rows: string[]) => void }) {
  const rows = useCalcRows(skill);
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState("");
  const list = (rows.value ?? []).filter((r) => r.name.toLowerCase().includes(q.toLowerCase()));
  const names = (rows.value ?? []).filter((r) => selected.includes(r.id)).map((r) => r.name);
  // The list floats above everything (a portal), so the goal-settings popover around the picker doesn't clip it into
  // a tiny scrolling box; it takes the height the window has, up to a limit.
  const { refs, floatingStyles } = useFloating({
    placement: "bottom-start",
    strategy: "fixed",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: 8 }),
      shift({ padding: 8 }),
      size({
        padding: 8,
        apply({ availableHeight, elements }) {
          elements.floating.style.maxHeight = `${Math.max(200, Math.min(480, availableHeight))}px`;
        },
      }),
    ],
  });
  return (
    <span className="planner-rowpicker">
      <button type="button" className="btn btn--small" data-help="planner.rows" ref={refs.setReference} onClick={() => setOpen((o) => !o)}>
        {selected.length ? `${selected.length} chosen: ${names.slice(0, 2).join(", ")}${names.length > 2 ? "…" : ""}` : "Choose actions…"}
      </button>
      {open ? (
        <FloatingPortal>
        <div
          className="planner-rowpicker-pop planner-rowpicker-pop--floating"
          ref={refs.setFloating}
          style={floatingStyles}
          data-popover-keep
          onKeyDown={e => { if (e.key === "Escape") { e.preventDefault(); setOpen(false); } }}
        >
          <input autoFocus placeholder="Filter…" value={q} onChange={(e) => setQ(e.target.value)} />
          <div className="planner-rowpicker-list">
            {list.map((r) => (
              <label key={r.id} className="planner-rowpicker-row" title={r.unlocked ? undefined : r.requirement}>
                <input
                  type="checkbox"
                  checked={selected.includes(r.id)}
                  onChange={(e) => onChange(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))}
                />
                <ItemIcon icon={r.icon} name={r.name} size={16} />
                {r.name} <span className="planner-hint">lv {r.levelRequired}{!r.unlocked && " · locked"}</span>
              </label>
            ))}
          </div>
          <button type="button" className="btn btn--small" onClick={() => setOpen(false)}>
            Done
          </button>
        </div>
        </FloatingPortal>
      ) : null}
    </span>
  );
}

function HuntingDialog({ saveReadAt, onClose }: { saveReadAt?: string; onClose: () => void }) {
  const { hunting } = usePlan();
  const [draft, setDraft] = useState(hunting);
  return <ConfirmDialog title="Hunting setup" confirm="Apply to all goals" onCancel={onClose}
    onConfirm={() => { setHunting(draft); onClose(); }}>
    <HuntingInputs value={draft} onChange={setDraft} saveReadAt={saveReadAt} />
  </ConfirmDialog>;
}

/** The plan's farming (compost, plots per category) and the save's pastures, which the plan uses as they are. */
function FarmingDialog({ onClose }: { onClose: () => void }) {
  const { farming, rules } = usePlan();
  const { version } = useGameData();
  const setup = useFetch(() => api.planPassiveSetup(), `passive|${version}`);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const s = setup.value;
  const plots = (id: string, unlocked: number) => Math.min(unlocked, farming.plots?.[id] ?? unlocked);
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal planner-lists" role="dialog" aria-modal="true" aria-labelledby="planner-farm-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="planner-farm-title">
            Farming &amp; ranching
          </h2>
        </header>
        <div className="modal-body planner-lists-body">
          {!s ? (
            <p className="sim-hint">{setup.loading ? "Loading…" : "Needs a save."}</p>
          ) : (
            <>
              <section className="planner-list" data-help="planner.farmPlots">
                <h3>Farming</h3>
                <p className="sim-hint">
                  The plan checks your planted crops and empty plots. These defaults apply when converting older plot choices.
                  Select a crop in Tree to choose individual plots or set compost.
                </p>
                <label className="toggle" data-help="next.gatherPlanting">
                  <input type="checkbox" checked={rules.gatherPlanting} onChange={e => setRules({ gatherPlanting: e.target.checked })} />
                  Gather missing planting supplies
                </label>
                <label className="planner-line">
                  Compost{" "}
                  <Select className="select" value={farming.compost ?? ""} onChange={(v) => setFarming({ ...farming, compost: v || undefined })}>
                    <option value="">No compost</option>
                    {s.composts.map((c) => (
                      <option key={c.item.id} value={c.item.id}>
                        {c.item.name} ({formatNumber(c.quantity)} in bank)
                      </option>
                    ))}
                  </Select>
                </label>
                <table className="planner-table">
                  <tbody>
                    {s.categories.map((c) => (
                      <tr key={c.id}>
                        <td>
                          <ItemIcon icon={c.icon} name={c.name} size={16} /> {c.name}
                        </td>
                        <td className="num">
                          {c.unlocked ? (
                            <NumberInput
                              value={plots(c.id, c.unlocked)}
                              min={0}
                              max={c.unlocked}
                              width={48}
                              onChange={(v) => setFarming({ ...farming, plots: { ...farming.plots, [c.id]: v } })}
                            />
                          ) : (
                            "0"
                          )}{" "}
                          / {c.unlocked} unlocked ({c.total} in all)
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </section>
              <section className="planner-list" data-help="planner.pastures">
                <h3>Ranching — your pastures as they are</h3>
                <p className="sim-hint">
                  Pastures start with the animals and food on your save. Check Plan details for yields and upkeep.
                </p>
                <label className="toggle" data-help="next.gatherUpkeep">
                  <input type="checkbox" checked={rules.gatherUpkeep} onChange={e => setRules({ gatherUpkeep: e.target.checked })} />
                  Gather missing feed{rules.repairPastures && " and repair materials"}
                </label>
                <label className="toggle" data-help="next.repairPastures">
                  <input type="checkbox" checked={rules.repairPastures} onChange={e => setRules({ repairPastures: e.target.checked })} />
                  Plan enclosure repairs below 75% maintenance
                </label>
                {s.pastures.length === 0 ? <p className="sim-hint">No pasture bought.</p> : null}
                {s.pastures.map((p) => (
                  <div key={p.land} className="planner-line">
                    <b>{p.name}</b> <span className="planner-hint">{p.enclosure ?? "no enclosure"}</span>{" "}
                    {p.animals.length ? <Quantities list={p.animals} /> : <span className="planner-hint">empty</span>}
                    {p.capacity ? <span className="planner-hint"> (holds {p.capacity})</span> : null}
                  </div>
                ))}
              </section>
            </>
          )}
        </div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" onClick={() => setFarming({})}>
            Every unlocked plot, no compost
          </button>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Done
          </button>
        </footer>
      </div>
    </div>
  );
}

function ListsDialog({ onClose }: { onClose: () => void }) {
  const { whitelist, blacklist, rules } = usePlan();
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal planner-lists" role="dialog" aria-modal="true" aria-labelledby="planner-lists-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="planner-lists-title">
            Item lists
          </h2>
        </header>
        <div className="modal-body planner-lists-body">
          <div data-help="next.keep">
            <ItemList title="Keep in bank" hint="Set aside this many copies before spending anything."
              ids={Object.keys(rules.keep)} onChange={ids => setRules({ keep: Object.fromEntries(ids.map(id => [id, rules.keep[id] ?? 1])) })}
              renderAmount={(id, name) => <input type="number" min={1} max={2147483647} step={1} required data-help="next.keepAmount"
                aria-label={`Amount of ${name} to keep`} value={rules.keep[id] || ""}
                onChange={e => setRules({ keep: { ...rules.keep, [id]: Number(e.target.value) } })} />} />
          </div>
          <div data-help="planner.whitelist">
          <ItemList
            title="Whitelist — free"
            hint="These inputs cost no time and use no bank stock. A free input still needs to be earned if it is the target."
            ids={whitelist}
            onChange={(ids) => setLists({ whitelist: ids })}
          />
          </div>
          <div data-help="planner.blacklist">
          <ItemList
            title="Blacklist — ignored"
            hint="The planner acts as if these don't exist: actions that spend one, or make one as their main product, are never used. Default: the pickaxes that come from geodes."
            ids={blacklist}
            onChange={(ids) => setLists({ blacklist: ids })}
          />
          </div>
        </div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" data-help="planner.listsReset" onClick={() => void resetLists()}>
            Reset to defaults
          </button>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Done
          </button>
        </footer>
      </div>
    </div>
  );
}

/** A small yes/no modal (backdrop click or Escape cancels). */
function ConfirmDialog({
  title,
  confirm,
  onConfirm,
  disabled,
  onCancel,
  children,
}: {
  title: string;
  confirm: string;
  disabled?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
  children: ReactNode;
}) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && !e.defaultPrevented && onCancel();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onCancel]);
  return (
    <div className="modal-backdrop" onMouseDown={onCancel}>
      <div
        className="modal planner-confirm"
        role="dialog"
        aria-modal="true"
        aria-labelledby="planner-confirm-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <h2 className="panel-title" id="planner-confirm-title">
            {title}
          </h2>
        </header>
        <div className="modal-body">{children}</div>
        <footer className="update-modal-actions" data-help="planner.confirmOptions">
          <button type="button" className="btn btn--ghost" onClick={onCancel}>
            Cancel
          </button>
          <button type="button" className="btn btn--primary" onClick={onConfirm} disabled={disabled} autoFocus>
            {confirm}
          </button>
        </footer>
      </div>
    </div>
  );
}

function CombatSpotView({ spot, searched }: { spot: TrainSpot; searched: boolean }) {
  const c = spot.best;
  return (
    <div className="planner-combat" data-help="planner.combat">
      <div className="planner-line">
        <span className="planner-line-k">{searched ? "Train at" : "Spot"}</span>
        <ObjectRefChip objectRef={spot.enemy} />
        <span className="planner-hint">
          lvl {spot.combatLevel}
          {spot.area ? ` · ${spot.area}` : ""}
        </span>
        <span>{n(spot.xpPerHour)} XP/h</span>
        <span className="planner-hint">
          {c.killsPerHour.toFixed(c.killsPerHour >= 100 ? 0 : 1)} kills/h · {c.stance.name}
          {c.spell ? ` · ${c.spell.name}` : ""}
          {c.deathsPerHour > 0 ? ` · dies ${c.deathsPerHour.toFixed(2)}/h` : ""}
        </span>
        {spot.masters.length ? <span className="planner-hint">Slayer task from {spot.masters.map((m) => m.name).join(", ")}</span> : null}
      </div>
      <CandidateGear c={c} />
    </div>
  );
}
