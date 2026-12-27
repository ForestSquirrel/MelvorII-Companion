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
import { JobProgress } from "../components/combat/JobProgress";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import type { GuildLink, TrainingLink } from "../data/Navigation";
import { useFetch } from "../data/useFetch";
import {
  activeGoals, cancelPlan, computePlan, duplicateTab, moveGoal, planKey, planTabs, removeGoal, removeTab, selectTab,
  setGoalMeta, updateGoal, usePlan, setAlwaysBestLoadout, setFarming, setHunting, ensureLists, resetLists, setLists, setRules,
  GOAL_COLORS, type PlanTab, tabId, discardStopped, showGoals, runQuestion, openAnswer, previewQuestion, closePreview,
} from "../data/planStore";
import { worldGoal } from "../data/plannerRequest";
import { usePlannerView } from "../data/plannerLayout";
import { LUCK_LEVELS, useLuck, useNamedPlans, type NamedPlan } from "../data/worldPlans";
import { levelOutlook, planOutlook } from "../data/worldOutlook";
import { formatNumber, formatLevel, SKILL_CAP, VIRTUAL_CAP } from "../lib/format";
import { Quantities } from "./PlannerCommon";
import { goalTitle, n, openTargetEditor, planHours, tabName, type TabStats } from "./plannerLogic";
import { HuntingInputs } from "./NextStepsHunting";
import { DropInputs } from "./NextStepsCombat";
import { Journey, WelcomeBack } from "./PlannerJourney";
import { FutureBank } from "./PlannerExplore";
import { PlannerOverview } from "./PlannerOverview";
import { PlannerViewToggle, RouteViews, type RouteTools } from "./PlannerSteps";
import { plannerRoute, tabProgress, type PlannerRoute, type RoutePart } from "./plannerRoute";
import { AddGoalMenu, GoalChoices, GoalDot, GoalTabs, PlanOptions, Popover } from "./PlannerTabs";
import { type QuickQuestion, CombatStopNotice, ForecastNotice, NamedPlans, PlannerQuestions, PlanView, SavePlan, TrackCard } from "./NextStepsScreen";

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

type Panel = "ask" | "plans" | "journey" | "bank" | "report";
type OpenQuestion = { revision: number; mode?: QuickQuestion; title?: string; standalone?: boolean; guild?: GuildLink; training?: TrainingLink; items?: PlanQuantity[] };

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
  if (status.phase === "fighting" || status.phase === "loot-gear") return `Checking fights and gear${count}`;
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
  const { version, status: { saveId } } = useGameData();
  const skills = useFetch(hostConnected ? api.calcSkills : null, `skills|${version}`);
  const world = useFetch(hostConnected ? api.worldSkills : null, `planner-levels|${saveReadAt}`);
  const [panel, setPanel] = useState<Panel | undefined>(() => {
    if (initialTask || initialTraining) return "ask";
    if (!plan.preview && plan.result?.tracking && !plan.saved && (plan.special || plan.computedFor === planKey(plan, luck, saveId))) return "journey";
  });
  const [question, setQuestion] = useState<OpenQuestion | undefined>(
    initialTask || initialTraining ? { revision: 0, guild: initialTask, training: initialTraining } : undefined);
  const [section, setSection] = useState<number>();
  const [confirmBest, setConfirmBest] = useState(false);
  const [listsOpen, setListsOpen] = useState(false);
  const [huntOpen, setHuntOpen] = useState(false);
  const [farmOpen, setFarmOpen] = useState(false);
  const [original, setOriginal] = useState(false);
  const [focus, setFocus] = useState(false);
  const journey = panel === "journey";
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
    else if (!asking) showGoals();
  };
  const scroll = useRef<HTMLDivElement>(null);
  const toTop = () => scroll.current?.scrollTo({ top: 0 });
  const active = useMemo(() => activeGoals(plan.goals, plan.meta), [plan.goals, plan.meta]);
  const tabs = useMemo(() => planTabs(plan.goals, plan.meta), [plan.goals, plan.meta]);
  const key = planKey(plan, luck, saveId);
  const stale = !plan.special && plan.computedFor !== key;
  const running = !!plan.status && !plan.status.finished;
  const result = stale ? undefined : plan.result;
  const request = stale ? undefined : plan.request;
  const { track, failed, refresh } = useFollowing(hostConnected, saveReadAt, result?.trackingId);
  const route = useMemo(() => result && request
    ? plannerRoute(request, result, plan.special ? [] : active, plan.saved || plan.preview ? undefined : track, original)
    : undefined, [request, result, active, plan.special, plan.preview, plan.saved, track, original]);
  const stats = new Map(tabs.map(t => [t.id, tabProgress(t, route)]));
  const edits = active.map(worldGoal);
  const incomplete = edits.findIndex(x => !x);
  const preview = levelOutlook(world.value ?? [], edits.filter((x): x is WorldSequenceGoal => !!x));
  const invalidReserve = Object.values(plan.rules.keep).some(q => !Number.isInteger(q) || q < 1 || q > 2147483647);
  const current = tabs.find(t => t.id === plan.tab);
  const focused = plan.special && section != null ? route?.parts[section] : undefined;
  const following = route?.active;
  const valid = !!route && !result?.combatStopped && route.track?.status !== "stopped";
  const compact = journey && focus && !!track?.tracking;
  const stopped = route?.track?.status === "stopped";
  const enemies = useFetch(hostConnected && report ? api.enemies : null, report ? "planner-enemies" : "");

  useEffect(() => {
    if (hostConnected) void ensureLists();
  }, [hostConnected]);
  // One solve on an edit. A save is a tracker update, never a request
  // to restart an action, kill or drop counter at zero.
  useEffect(() => {
    if (!hostConnected || !plan.listsReady || !stale || asking) return;
    const t = window.setTimeout(() => void computePlan(luck, saveId), 350);
    return () => window.clearTimeout(t);
  }, [hostConnected, plan.listsReady, stale, key, luck, saveId, asking]);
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
  const ask = (req: WorldPlanRequest, since?: NamedPlan, preview = false) => {
    setPanel(preview ? undefined : since ? "report" : "journey");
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
    else void computePlan(luck, saveId);
  };
  if (!hostConnected) return <div className="screen"><div className="empty-state">
    <div className="empty-state-title">The Planner needs the tool running</div>
    <div className="empty-state-text">Connect to the local tool to plan from your save.</div>
  </div></div>;

  const common = { onOpenCalc, openPart, saveReadAt, prepare };
  return (
    <div className={"screen planner-screen" + (oneOff ? " is-preview" : "")}>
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
          <p>
            Every fight in the plan will use the best loadout you own, searched automatically for each enemy that drops an item a goal
            needs (up to 4 enemies per item). Each search takes several seconds, so this can slow the Planner down significantly — the
            first time, and again whenever your combat levels or gear change.
          </p>
          <p className="sim-hint">Without it, fights use your current gear, and “Find best loadout” searches only the enemies you pick.</p>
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
            <button type="button" className="btn btn--primary" data-help="planner.yourGoals" onClick={back}>← Back to my plan</button>
          </div>
        </> : <>
        <h1 className="screen-title">{plan.saved ? "Saved plan" : plan.special ? "Standalone plan" : "Planner"}</h1>
        <nav className="journey-nav" aria-label="Planner views">
          <button type="button" aria-pressed={editing} data-help="planner.plan" onClick={() => setPanel(undefined)}>Plan</button>
          <button type="button" aria-pressed={journey} data-help="planner.journey" onClick={() => {
            setPanel("journey"); setOriginal(false);
          }}>Journey{track?.tracking && track.status !== "complete" && <span className="journey-live" />}</button>
          <button type="button" aria-pressed={explore} data-help="planner.explore" disabled={!valid}
            onClick={() => setPanel("bank")}>Explore</button>
        </nav>
        <div className="planner-header-actions">
          {plan.special && <button className="btn" type="button" data-help="planner.yourGoals" onClick={back}>← Back to my plan</button>}
          {editing && !plan.special && <>
            <label className="field field--inline" data-help="next.luck">
              <span className="field-label">Luck</span>
              <Select value={luck} onChange={v => setLuck(v as typeof luck)} aria-label="Luck level">
                {LUCK_LEVELS.map(l => <option key={l.value} value={l.value}>{l.label}</option>)}
              </Select>
            </label>
            <PlanOptions onHunting={() => setHuntOpen(true)} onBest={() => setConfirmBest(true)} onLists={() => setListsOpen(true)} onFarming={() => setFarmOpen(true)} />
            <AddGoalMenu skills={skills.value ?? []} ask={quick} data-help="planner.add" />
          </>}
          {journey && track?.tracking && <button type="button" className="btn" data-help="planner.focus"
            aria-pressed={compact} onClick={() => setFocus(!focus)}>{compact ? "Show journey" : "Focus"}</button>}
          {!compact && <button type="button" className="btn" data-help="planner.plans" aria-expanded={panel === "plans"}
            onClick={() => setPanel(panel === "plans" ? undefined : "plans")}>Saved plans{named.length ? ` (${named.length})` : ""}</button>}
        </div>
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
        {question && <PlannerQuestions initialMode={question.mode} title={question.title} standalone={question.standalone} key={question.revision} open={asking}
          initialTask={question.guild} initialTraining={question.training} initialItems={question.items} saveReadAt={saveReadAt}
          onRun={req => ask(req, undefined, oneOff)} />}
        {!asking && <>
        {panel === "plans" && <div className="wm-stack">
          <div className="planner-card">
            <div className="planner-card-head"><h3>Save this plan</h3>
              <button type="button" className="btn btn--ghost btn--small" data-help="planner.closePanel" onClick={() => setPanel(undefined)}>Close</button>
            </div>
            {request && result && !result.combatStopped && !stopped && !plan.saved
              ? <><SavePlan request={request} result={result} since={plan.since} />
                <p className="planner-hint">Stores the question and its original estimate. Run again to start from a newer save.</p></>
              : <p className="planner-hint">Run a plan to save its result here.</p>}
          </div>
          <NamedPlans onOpen={p => {
            setPanel("report"); setSection(undefined); setOriginal(false); openAnswer(p);
          }} onRerun={p => ask(p.request, p)} />
        </div>}
        {running && plan.status && <div className="planner-progress">
          <JobProgress fraction={plan.status.fraction}>
            {jobLabel(plan.status)} <button type="button" className="btn btn--ghost btn--small" data-help="next.cancel" onClick={cancelPlan}>Cancel</button>
          </JobProgress>
        </div>}
        {skills.error && !plan.special && <p className="planner-error" role="alert">{skills.error}</p>}
        {plan.error && <p className="planner-error" role="alert">{plan.error}</p>}
        {!oneOff && failed && <p role="status" className="planner-error">Following could not refresh. Progress may be out of date.</p>}
        {journey && !compact && <section className="wm-tools journey-intro" data-help="planner.journey">
          <div>
            <h2 className="planner-pane-title">{track?.tracking ? "Live progress" : "Journey · Not following"}</h2>
            <p className="planner-hint">{track?.tracking
              ? "Each game save updates your current goal and next action. Expand a goal below to see upcoming steps."
              : "Follow a plan to see your next action, when to switch and how much work remains after each save."}</p>
            {valid && !route?.track?.tracking && <p className="planner-hint">Following starts from your latest save. Action, kill and drop counters start over.</p>}
          </div>
          {valid && !route?.track?.tracking && <button type="button" className="btn btn--primary" data-help="planner.follow"
            disabled={running} onClick={replan}>{track?.tracking ? "Follow this plan instead" : "Follow this plan"}</button>}
        </section>}
        {journey && !compact && track?.tracking && track.recap &&
          <WelcomeBack key={track.recap.at} recap={track.recap} />}
        {!oneOff && track && ((journey && track.tracking) || track.status === "stopped") && <TrackCard compact={compact} fraction={following?.fraction} key={track.trackingId}
          track={track} onItems={prepare} onRefresh={refresh}
          onCurrent={following && !compact ? () => { setOriginal(false); setPanel(undefined); openPart(following); } : undefined}
          other={!!route && !route.track}
          instruction={route?.track && !track.saves && !track.noteId ? result?.next : undefined} />}
        {editing && !oneOff && track?.tracking && <div className="wm-tools journey-follow">
          <span>{route?.track ? "Following" : "Following another plan"} · {track.status === "complete" ? "Complete" : track.next ?? track.skillName}</span>
          <button className="planner-link" type="button" data-help="planner.journey" onClick={() => { setOriginal(false); setPanel("journey"); }}>View journey →</button>
        </div>}
        {editing && !plan.special && <ForecastNotice range={preview} preview />}
        {editing && !plan.special && invalidReserve && <p role="alert" className="planner-error">Choose a positive whole amount to keep for each reserved item.</p>}
        {editing && !plan.special && incomplete >= 0 && <p className="planner-hint" role="status">
          Complete target {incomplete + 1} to calculate the list.{" "}
          <button className="planner-link" type="button" data-help="planner.targets" onClick={() => {
            const goal = active[incomplete];
            selectTab(tabId(goal));
            openTargetEditor(goal.id);
          }}>Edit target</button>
        </p>}
        {journey && !running && !valid && !track?.tracking && !result?.combatStopped && !stopped && !plan.special && <section className="planner-card">
          <h3>No active journey</h3>
          <div className="wm-links"><button className="btn btn--primary" type="button" data-help="planner.plan" onClick={() => setPanel(undefined)}>
            {tabs.length ? "Review goals" : "Choose a goal"}</button></div>
        </section>}
        {result?.combatStopped && <CombatStopNotice reason={result.outOfReach} />}
        {journey && !compact && track?.tracking && !route?.track && route &&
          <p className="planner-hint">Following belongs to a different plan. Open Plan to inspect the separate estimate.</p>}
        {valid && route && request && result && !compact && !(journey && track?.tracking && !route.track) && panel !== "plans" && <>
          {panel === "bank" && <FutureBank key={result.snapshotTime} route={route} openPart={openPart} />}
          {(journey || editing) && <>
            {plan.special && <ForecastNotice range={planOutlook(result)} />}
            {!oneOff && (!route.track?.tracking || plan.saved) && <div className="wm-quote planner-card" data-help="next.next">
              <div><strong>{plan.saved ? "Saved estimate" : result.tracking ? "Previous estimate" : "Plan estimate"}</strong>
                <span className="planner-hint"> · {new Date(result.snapshotTime).toLocaleString()}</span></div>
              {result.next && <div><b>{result.next.what}</b> {!route.parts[0]?.quote.note && result.next.until}</div>}
              {track?.tracking && <span className="planner-hint">Following belongs to a different plan.</span>}
            </div>}
            {result.outOfReach && !result.reached && <p className="next-out" role="status">{result.outOfReach}</p>}
            {journey && <Journey key={result.trackingId ?? result.snapshotTime} route={route} openPart={openPart}
              bank={() => setPanel("bank")} />}
            <div className="wm-tools">
              <span className="planner-hint">{request.mode === "advance"
                ? route.remaining ? "Remaining to the reference level" : planHours(request.hours) + " window · " + planHours(result.bestHours) + " saved"
                : oneOff ? "Preview" : route.remaining ? "Remaining work" : "Original estimate"}
                {" · "}{request.luck ?? "Practical"}
                {route.remaining && route.active && route.active.index < route.parts.length - 1 ? " · Later goals use the original estimates" : ""}
              </span>
              <div className="planner-header-actions">
                {editing && route.track?.tracking && (route.remaining || original) && <button className="btn btn--ghost btn--small" type="button"
                  data-help="planner.original" onClick={() => setOriginal(!original)}>{original ? "Remaining" : "Original plan"}</button>}
                <button className="btn btn--ghost btn--small" type="button" data-help="planner.report"
                  onClick={() => setPanel("report")}>Plan details</button>
                {!journey && <button className="btn btn--small" type="button" data-help={oneOff ? "planner.question" : route.track?.tracking ? "planner.recompute" : "planner.follow"} disabled={running} onClick={replan}>
                  {oneOff ? "Refresh preview" : route.track?.tracking ? "Re-plan from here" : track?.tracking ? "Follow this plan instead" : "Follow this plan"}
                </button>}
              </div>
            </div>
          </>}
          {report && <div className="wm-stack wm-report">
            <p className="planner-hint">Original calculation · {new Date(result.snapshotTime).toLocaleString()}</p>
            <PlanView request={request} result={result} since={plan.since} saved={plan.saved} onItems={prepare} enemies={enemies.value ?? []} />
          </div>}
        </>}
        {(editing || journey && !compact) && (!result || stopped || result.combatStopped) && !running && (plan.special || active.length > 0 && incomplete < 0) &&
          <div><button className="btn btn--small" data-help="planner.recompute" type="button" onClick={replan}>{oneOff ? "Retry preview" : "Plan from current save"}</button></div>}
        {editing && (!plan.special && !tabs.length ? (
          <section className="planner-card journey-start">
            <h2 className="planner-pane-title">What do you want to achieve?</h2>
            <GoalChoices skills={skills.value ?? []} ask={quick} />
            <a className="empty-state-link" data-help-open="planner#about" href="#help">How the Planner works</a>
          </section>
        ) : !plan.special && current ? (
          <GoalTabView key={current.id} tab={current} tabs={tabs} stats={stats.get(current.id)}
            route={stopped || result?.combatStopped ? undefined : route} skills={skills.value ?? []} {...common} />
        ) : route && !stopped && !result?.combatStopped && (focused ?
          <QuestionView key={focused.tabId} route={route} part={focused} {...common} />
          : <PlannerOverview route={route} tabs={plan.special ? [] : tabs} skills={skills.value ?? []} {...common} />))}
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
    <RouteViews route={route} parts={[part]} view={view} {...tools} />
  </div>;
}

function GoalTabView({ tab, tabs, stats, route, skills, ...tools }: RouteTools & {
  tab: PlanTab; tabs: PlanTab[]; stats?: TabStats; route?: PlannerRoute; skills: CalcSkill[];
}) {
  const { lookup } = useGameData();
  const [view, setView] = usePlannerView(tab.id);
  const { error } = usePlan();
  const [renaming, setRenaming] = useState(false);
  const name = tabName(tab, skills, lookup);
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
          {!done ? <PlannerViewToggle value={view} onChange={setView} /> : null}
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
                    removeTab(tab.id);
                  }}
                >
                  Remove goal
                </button>
              </>
            )}
          </Popover>
        </div>
      </div>

      <TargetStrip tab={tab} parts={parts} skills={skills} done={done} />
      {!done && tab.goals.some(g => g.kind !== "note" && g.kind !== "sell") && <GoalSettings tab={tab} />}
      {!done && view === "tree" && !route && error && tab.goals.map(goal =>
        Object.keys(goal.sources ?? {}).map(item =>
          <button type="button" className="planner-link" data-help="planner.resetSource" key={goal.id + item} onClick={() => {
            const sources = { ...goal.sources };
            const farming = { ...goal.farming };
            delete sources[item];
            delete farming[item];
            updateGoal(goal.id, { sources, farming });
          }}>Reset source for {lookup(item, "Item")?.name ?? item} · {goalTitle(goal, skills, lookup)}</button>))}
      {!done && route && <RouteViews route={route} parts={parts} view={view} {...tools} />}
    </div>
  );
}

const BANK_KINDS = new Set(["item", "level", "action", "technique"]);

/** One bank toggle for the tab, with an optional fight supply override. */
function GoalSettings({ tab }: { tab: PlanTab }) {
  const plan = usePlan();
  const banked = tab.goals.filter((g) => BANK_KINDS.has(g.kind));
  const on = banked.filter((g) => g.useBank !== false).length;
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
      {banked.length ? (
        <button
          type="button"
          className={`planner-chip${on === banked.length ? " is-on" : on === 0 ? " is-off" : ""}`}
          data-help="planner.goalBank"
          title="Use what the bank holds for this goal's targets (click to switch every target)"
          onClick={() => {
            const next = on !== banked.length;
            for (const g of banked) updateGoal(g.id, { useBank: next });
          }}
        >
          Count bank: {on === banked.length ? "on" : on === 0 ? "off" : `${on} of ${banked.length}`}
        </button>
      ) : null}
      <span className="planner-chip-wrap" data-help="planner.goalSupplies">
        {chip("Fight supplies", tab.meta.fightSupplies, plan.fightSupplies, "fightSupplies")}
      </span>
    </div>
  );
}

/** The goal's targets as cards (what each asks for, how far the save is); a card opens its editor. */
function TargetStrip({ tab, parts, skills, done }: {
  tab: PlanTab; parts: RoutePart[]; skills: CalcSkill[]; done: boolean;
}) {
  const { lookup } = useGameData();
  return (
    <div className="planner-targets" data-help="planner.targets">
      {tab.goals.map((g, gi) => {
        const step = parts.find(p => p.goal?.id === g.id);
        const fraction = step?.fraction;
        const now = step?.current;
        const item = g.item ? lookup(g.item, "Item") : undefined;
        const have = item ? (item.owned ?? 0) : undefined;
        const skill = g.kind === "level" ? skills.find((s) => s.key === g.skill) : undefined;
        const level = skill?.virtualLevel ?? skill?.level;
        const sub =
          g.kind === "note"
            ? "checklist"
            : g.kind === "drops" ? "new drops" : g.kind === "sell" ? "bank sale" : item && g.quantity
              ? g.useBank === false
                ? fraction == null ? "from scratch" : `gained ${formatNumber(Math.round(g.quantity * fraction))} of ${formatNumber(g.quantity)}`
                : `have ${formatNumber(Math.min(have ?? 0, g.quantity))} of ${formatNumber(g.quantity)}`
              : level !== undefined
                ? `${(g.target ?? 0) > SKILL_CAP ? "virtual level" : "level"} ${level} of ${g.target ?? "?"}`
                : fraction !== undefined
                  ? `${Math.round(fraction * 100)} % done`
                  : step && !done
                    ? step.hours == null ? "—" : planHours(step.hours)
                    : "";
        const stuck = !!step && !step.quote.reached && g.kind !== "note";
        return (
          <Popover
            key={g.id}
            buttonId={"planner-target-" + g.id}
            className={`planner-target${stuck ? " is-stuck" : ""}${now ? " is-now" : ""}`}
            align="left"
            panelClass="planner-target-edit"
            title="Edit this target"
            label={
              <>
                <span className="planner-step-icon" aria-hidden="true">
                  <ItemIcon icon={item?.icon ?? step?.quote.skillIcon ?? step?.rows[0]?.work?.enemy?.icon} name={goalTitle(g, skills, lookup)} size={22} />
                </span>
                <span className="planner-target-text">
                  <span className="planner-target-title">{goalTitle(g, skills, lookup)}</span>
                  <span className="planner-target-sub">
                    {now ? "▶ now · " : ""}
                    {stuck ? "not reachable · " : ""}
                    {sub}
                  </span>
                </span>
                {fraction !== undefined ? (
                  <span className="planner-target-track" aria-hidden="true">
                    <span style={{ width: `${(fraction * 100).toFixed(1)}%`, background: tab.meta.color }} />
                  </span>
                ) : null}
              </>
            }
          >
            {(close) => (
              <div className="planner-target-editor">
                <div className="planner-goal-head">
                  <span className="planner-kind">{KIND_LABEL[g.kind]}</span>
                  <div className="planner-goal-edit">
                    <GoalEditor goal={g} skills={skills} />
                  </div>
                </div>
                {g.label && g.kind !== "note" ? <div className="planner-goal-label">{g.label}</div> : null}
                {g.kind === "combat" && g.spot ? <CombatSpotView spot={g.spot} searched={false} /> : null}
                <div className="planner-target-actions">
                  {tab.goals.length > 1 ? (
                    <span className="planner-move" data-help="planner.move">
                      <button type="button" className="btn btn--ghost btn--small" disabled={gi === 0} title="Earlier in this goal" onClick={() => moveGoal(g.id, -1)}>
                        ↑ Earlier
                      </button>
                      <button type="button" className="btn btn--ghost btn--small" disabled={gi === tab.goals.length - 1} title="Later in this goal" onClick={() => moveGoal(g.id, 1)}>
                        ↓ Later
                      </button>
                    </span>
                  ) : null}
                  <button
                    type="button"
                    className="btn btn--ghost btn--small planner-pop-item--bad"
                    onClick={() => {
                      close();
                      removeGoal(g.id);
                    }}
                  >
                    Remove target
                  </button>
                  <button type="button" className="btn btn--small" onClick={close}>
                    Done
                  </button>
                </div>
              </div>
            )}
          </Popover>
        );
      })}
      {!done ? <AddGoalMenu skills={skills} tab={tab.id} label="+ Add target" className="planner-target planner-target--add" align="left" data-help="planner.addTarget" /> : null}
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
  note: "Checklist",
  drops: "Combat drop",
  sell: "Sell",
};

function SkillSelect({ skills, value, onChange }: { skills: CalcSkill[]; value?: string; onChange: (key: string) => void }) {
  return (
    <Select value={value ?? ""} onChange={(v) => onChange(v)}>
      {value ? null : <option value="">Skill…</option>}
      {skills.map((s) => (
        <option key={s.key} value={s.key}>
          {s.name} ({formatLevel(s.virtualLevel ?? s.level)})
        </option>
      ))}
    </Select>
  );
}

/** Delay before a typed number applies (each change re-plans, so not on every keystroke). */
const NUMBER_APPLY_MS = 700;

/**
 * A whole-number field that applies itself: a valid number shortly after typing stops, on Enter or leaving the field,
 * and when its editor closes; an invalid one goes back to the value on leaving.
 */
function NumberInput({ value, min = 1, max, onChange, width = 70 }: { value?: number; min?: number; max?: number; onChange: (v: number) => void; width?: number }) {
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
      className="planner-num"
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

function DropEditor({ goal }: { goal: PlanGoal }) {
  const drops = useFetch(api.worldDrops, "world-drops");
  return drops.error ? <span className="planner-error">{drops.error}</span> :
    <DropInputs drops={drops.value ?? []} item={goal.item} quantity={goal.quantity ?? 1}
      onItem={item => updateGoal(goal.id, { item })} onQuantity={quantity => updateGoal(goal.id, { quantity })} />;
}

function GoalEditor({ goal, skills }: { goal: PlanGoal; skills: CalcSkill[] }) {
  const set = (patch: Partial<PlanGoal>) => updateGoal(goal.id, patch);
  switch (goal.kind) {
    case "level":
      return (
        <>
          <SkillSelect skills={skills} value={goal.skill} onChange={(skill) => set({ skill, rows: [] })} />
          <span data-help="planner.levels">{(goal.target ?? 0) > SKILL_CAP ? "to virtual level" : "to level"}</span>
          <NumberInput value={goal.target} max={VIRTUAL_CAP} onChange={(target) => set({ target })} width={52} />
          <Select value={goal.method ?? "fastest"} data-help="planner.method" onChange={(v) => set({ method: v as PlanGoal["method"] })}>
            <option value="selfsufficient">fastest, counting inputs</option>
            <option value="fastest">highest XP/h, then supply inputs</option>
            <option value="chosen">with chosen actions</option>
          </Select>
          {goal.method === "chosen" && goal.skill ? <RowPicker skill={goal.skill} selected={goal.rows ?? []} onChange={(rows) => set({ rows })} /> : null}
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first and cost nothing when actions are compared" />
        </>
      );
    case "action":
      return (
        <>
          <SkillSelect skills={skills} value={goal.skill} onChange={(skill) => set({ skill, rowId: undefined, rowName: undefined, rows: undefined })} />
          {goal.skill && !goal.rowId && goal.rows?.length ? (
            <>
              <span>any of</span>
              <RowPicker skill={goal.skill} selected={goal.rows} onChange={(rows) => set({ rows })} />
            </>
          ) : goal.skill ? (
            <RowSelect skill={goal.skill} value={goal.rowId} onChange={(r) => set({ rowId: r.id, rowName: r.name, rows: undefined })} />
          ) : null}
          <span>×</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} />
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first" />
        </>
      );
    case "drops":
      return <DropEditor goal={goal} />;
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
                      spot: undefined,
                      label: undefined,
                    })
                  }
                />
                {name}
              </label>
            ))}
          </span>
          <span data-help="planner.levels">{(goal.target ?? 0) > SKILL_CAP ? "to virtual level" : "to level"}</span>
          <NumberInput value={goal.target} max={VIRTUAL_CAP} onChange={(target) => set({ target })} width={52} />
          {goal.xpPerHour ? (
            <span className="planner-combat-rate" title="XP per hour from the training spot it was added from">
              at {goal.label ?? "a training spot"}{" "}
              <button type="button" className="btn btn--ghost btn--small" title="Forget the spot: let the planner search one" onClick={() => set({ xpPerHour: undefined, label: undefined, spot: undefined })}>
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
      if (!goal.group && (goal.enemies?.length ?? 0) <= 1)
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
    case "technique":
      return (
        <>
          <TechniqueSelect value={goal.technique} onChange={(technique) => set({ technique })} />
          <span>technique to level</span>
          <NumberInput value={goal.target} max={40} onChange={(target) => set({ target })} width={52} />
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

/** The Agility techniques (those the courses give XP to), with their current level. */
function TechniqueSelect({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const rows = useCalcRows("agility");
  const list = useMemo(() => {
    const seen = new Map<string, { id: string; name: string; level: number; cap: number }>();
    for (const r of rows.value ?? []) for (const p of r.progress ?? []) if (p.target.type === "AgilityTechnique") seen.set(p.target.id, { id: p.target.id, name: p.target.name, level: p.level, cap: p.cap });
    return [...seen.values()].sort((a, b) => a.name.localeCompare(b.name));
  }, [rows.value]);
  return (
    <Select value={value ?? ""} data-help="planner.technique" onChange={(v) => v && onChange(v)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Technique…"}</option>}
      {value && !list.some((t) => t.id === value) ? <option value={value}>{value.slice(value.indexOf(":") + 1)}</option> : null}
      {list.map((t) => (
        <option key={t.id} value={t.id}>
          {t.name} ({t.level} / {t.cap})
        </option>
      ))}
    </Select>
  );
}

function RowSelect({ skill, value, onChange }: { skill: string; value?: string; onChange: (row: CalcRow) => void }) {
  const rows = useCalcRows(skill);
  const list = rows.value ?? [];
  return (
    <Select value={value ?? ""} onChange={(v) => list.find((r) => r.id === v) && onChange(list.find((r) => r.id === v)!)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Action…"}</option>}
      {value && !list.some((r) => r.id === value) ? <option value={value}>{value}</option> : null}
      {list.map((r) => (
        <option key={r.id} value={r.id}>
          {r.name} (lv {r.levelRequired}){r.unlocked ? "" : " — locked"}
        </option>
      ))}
    </Select>
  );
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
          onKeyDown={(e) => e.key === "Escape" && setOpen(false)}
        >
          <input autoFocus placeholder="Filter…" value={q} onChange={(e) => setQ(e.target.value)} />
          <div className="planner-rowpicker-list">
            {list.map((r) => (
              <label key={r.id} className="planner-rowpicker-row">
                <input
                  type="checkbox"
                  checked={selected.includes(r.id)}
                  onChange={(e) => onChange(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))}
                />
                <ItemIcon icon={r.icon} name={r.name} size={16} />
                {r.name} <span className="planner-hint">lv {r.levelRequired}</span>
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
  onCancel,
  children,
}: {
  title: string;
  confirm: string;
  onConfirm: () => void;
  onCancel: () => void;
  children: ReactNode;
}) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onCancel();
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
          <button type="button" className="btn btn--primary" onClick={onConfirm} autoFocus>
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
