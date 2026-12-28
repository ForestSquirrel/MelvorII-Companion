// SPDX-License-Identifier: MIT
import { useEffect, useRef, useState } from "react";
import type { PlanGoal, WorldAlt, WorldPlanRequest, WorldPlanResult, WorldStretch } from "../api/types";
import { api } from "../api/client";
import { useGameData } from "../data/GameDataContext";
import { applySourcePreview, updateGoal, usePlan } from "../data/planStore";
import { setPlannerLayout, usePlannerLayout, type PlannerView } from "../data/plannerLayout";
import { formatLevelRange } from "../lib/format";
import { AltTable, BatchNote, DropAdvice } from "./NextStepsScreen";
import { Experience, GoalLinks, Materials, type RouteTools } from "./PlannerMaterials";
import { materialCount, planHours as duration, units } from "./plannerLogic";
import { PlannerSidebar } from "./PlannerSidebar";
import { GoalTree } from "./PlannerTree";
import { Bill } from "./PlannerBill";
import { ItemSource, PlannerSprite, WorkDetails } from "./PlannerWork";
import { activity, inputs, materialsOf, outputs, readyInputs, type PlannerRoute, type RoutePart } from "./plannerRoute";

export type { RouteTools };

const DONE_KEY = "planner.stepsDone";

function readStore<T>(key: string, fallback: T): T {
  try {
    const v = localStorage.getItem(key);
    return v ? (JSON.parse(v) as T) : fallback;
  } catch {
    return fallback;
  }
}

function writeStore(key: string, value: unknown) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    /* storage full or blocked: ticks just won't persist */
  }
}

// ---- view toggle --------------------------------------------------------------------------------------------------

export function PlannerViewToggle({
  value,
  onChange,
}: {
  value: PlannerView;
  onChange: (v: PlannerView) => void;
}) {
  const btn = (v: PlannerView, label: string, title: string) => (
    <button
      type="button"
      className={`segmented-btn${value === v ? " segmented-btn--active" : ""}`}
      aria-pressed={value === v}
      title={title}
      onClick={() => onChange(v)}
    >
      {label}
    </button>
  );
  return (
    <span className="segmented planner-view-toggle" data-help="planner.view">
      {btn(
        "steps",
        "Steps",
        "The planned order, with supplies before the activities that need them",
      )}
      {btn(
        "tree",
        "Tree",
        "Every step under the item it makes; pick how each item is got",
      )}
      {btn(
        "materials",
        "Materials",
        "What this goal spends, starts with, makes and leaves",
      )}
    </span>
  );
}

// ---- ticks --------------------------------------------------------------------------------------------------------

function useTicks(tabId: string) {
  const { preview } = usePlan();
  const [done, setDone] = useState<Set<string>>(
    () =>
      new Set(preview ? [] : readStore<Record<string, string[]>>(DONE_KEY, {})[tabId] ?? []),
  );
  const save = (next: Set<string>) => {
    setDone(next);
    if (preview) return;
    const all = readStore<Record<string, string[]>>(DONE_KEY, {});
    if (next.size) all[tabId] = [...next];
    else delete all[tabId];
    writeStore(DONE_KEY, all);
  };
  return {
    done,
    toggle: (key: string) => {
      const next = new Set(done);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      save(next);
    },
    clear: () => save(new Set()),
  };
}

const milestone = (s: WorldStretch) => s.kind === "get" && s.rowId?.startsWith("guild:") && s.to === s.from;

function phase(s: WorldStretch) {
  if (milestone(s)) return "Milestone";
  if (s.outside) return "Shopping";
  if (s.kind === "equip" || s.kind === "detour" || s.equipItems || s.payment || s.work?.forUpgrade) return "Upgrade";
  if (s.kind === "manual") return "Manual step";
  if (s.kind === "idle" || s.kind === "wait") return "Wait";
  if (s.fight || s.loot) return "Fight";
  if (s.kind === "get") return s.production?.conversion ? "Convert" : "Set up";
  if (s.production?.main) return "Work on goal";
  if (s.work?.supplyItem) return "Gather supplies";
  return inputs(s).length ? "Process" : "Train";
}

function groups(part: RoutePart, phases: boolean) {
  const result: { label: string; rows: number[] }[] = [];
  part.rows.forEach((s, i) => {
    const label = phases ? phase(s) : "Steps";
    const previous = result.at(-1);
    if (previous?.label === label) previous.rows.push(i);
    else result.push({ label, rows: [i] });
  });
  return result;
}

function Hint({ part, step }: { part: RoutePart; step: WorldStretch }) {
  const materials = readyInputs(step);
  const target = step.work?.supplyItem ?? part.inventory?.item ?? part.goal?.item;
  const receipts = [...outputs(step)].sort((a, b) => Number(b.item.id === target) - Number(a.item.id === target));
  const upgrade = part.quote.upgrades?.find(u => u.id === step.work?.forUpgrade || u.id === step.rowId);
  const flow = (lines: typeof receipts) => lines.slice(0, 2).map(p => materialCount(p.quantity) + " × " + p.item.name).join(", ") +
    (lines.length > 2 ? " +" + (lines.length - 2) : "");
  return <div className="planner-step-sub">
    {step.rankCredits?.map(t => <div key={t.taskId} className="planner-guild-credit" data-help="planner.guildRank">
      +{t.points} {t.points === 1 ? "pt" : "pts"} · {t.label}
    </div>)}
    {step.work?.forUpgrade && upgrade && <>For {upgrade.name} · </>}
    {step.fromLevel > 0 && step.toLevel !== step.fromLevel && <>{formatLevelRange(step.fromLevel, step.toLevel)} · </>}
    {materials.length > 0 && <>{step.equipItems ? "Equip " : step.payment ? "Pay " : "Have ready "}{flow(materials)}{receipts.length > 0 && " → "}</>}
    {upgrade?.effect && <>{upgrade.effect}{receipts.length > 0 && " · "}</>}
    {receipts.length > 0 && <>{step.outside ? "Get separately " : step.loot || step.fight ? "Expected " : ""}{flow(receipts)}</>}
    {!step.online && " · Offline"}
  </div>;
}

function stepId(p: RoutePart, i: number) {
  return "wm-step-" + p.index + "-" + i;
}

type ViewProps = RouteTools & { route: PlannerRoute; part: RoutePart };

export function GoalSteps({ route, part, onOpenCalc, openPart, saveReadAt, combined }: ViewProps & { combined?: boolean }) {
  const layout = usePlannerLayout();
  const ticks = useTicks(part.goal?.id ?? part.tabId);
  const [detail, setDetail] = useState<number>();
  const ids = part.rows.map((s, i) => JSON.stringify([route.result.trackingId ?? route.result.snapshotTime,
    i, s.rowId, s.kind, s.name, s.work?.actions, s.from, s.to]));
  const manual = ids.filter((_, i) => !milestone(part.rows[i]));
  const done = manual.filter(k => ticks.done.has(k)).length;
  const remaining = part.current && (!route.track?.saves || route.remaining);
  const until = remaining && part.updated ? route.track?.remaining?.next
    : part.index === 0 && !route.track?.saves ? route.result.next : undefined;
  const changes = combined ? [] : materialsOf(route, [part]);
  const [source, setSource] = useState<string>();
  const editable = part.number && part.question?.mode !== "sell" && part.question?.mode !== "note"
    ? changes.filter(m => m.item.type === "Item" && (m.target > 0 || m.used > 0 || m.outside > 0 || m.ready > 0)) : [];
  const hasXp = !!part.ledger?.skills.length || !!part.ledger?.techniques.length;
  const hasSidebar = !combined && (changes.length > 0 || hasXp);
  if (part.waiting) return null;
  if (!part.rows.length && !part.done && part.quote.reached && !part.quote.note && part.index > 0) {
    const earlier = route.parts.slice(0, part.index).find(p => p.rows.some(s =>
      part.quote.production?.rankId ? s.rowId === "guild:" + part.quote.production.rankId
        : part.inventory ? outputs(s).some(line => line.item.id === part.inventory!.item)
        : part.quote.targetLevel > 0 && s.toLevel >= part.quote.targetLevel && (s.work?.skill === part.goal?.skill || p.quote.skill === part.quote.skill || s.name?.includes(part.quote.skillName))));
    return <p className="planner-hint">{earlier ? "Earlier work should cover this goal. " : "No additional work projected at this point in the plan. "}
      {earlier && <button type="button" className="planner-link" data-help="planner.link" onClick={() => openPart(earlier)}>See {earlier.title}</button>}</p>;
  }
  if (!part.rows.length) return <p className="planner-hint">{part.quote.note
    ? part.done ? "Checklist entry complete." : part.current ? "Mark this line done in Following when you’re ready." : "Manual checklist step · No time added to the estimate."
    : part.done || part.quote.reached ? "No more steps for this goal." : "No available steps."}</p>;
  const rank = part.quote.production?.rankId && part.quote.production;
  const points = part.current && route.remaining ? route.track?.production?.done : undefined;
  return <div className="planner-steps-wrap">
    <div className={"planner-steps" + (layout.compact ? " is-compact" : "")} data-help="planner.steps">
      {rank && <p className="planner-hint" data-help="planner.guildRank">
        {points ?? rank.done} / {rank.target} Guild points at the start of these steps · Estimated by time per point. Random drops and course outcomes can change the route.
      </p>}
      {!combined && <div className="planner-flat-head" data-help="planner.ticks">
        <span>My checklist · {done} of {manual.length}</span>
        {hasSidebar && changes.length > 0 && <button type="button" className="planner-link planner-supply-jump" data-help="planner.suppliesJump"
          onClick={e => {
            const panel = e.currentTarget.closest(".planner-steps-wrap")?.querySelector<HTMLElement>(".planner-sidebar");
            setPlannerLayout({ side: true });
            requestAnimationFrame(() => { panel?.scrollIntoView({ block: "start" }); panel?.querySelector("button")?.focus({ preventScroll: true }); });
          }}>Supplies ↓</button>}
        <span className="planner-flat-track" aria-hidden="true"><span style={{ width: (100 * done / Math.max(1, manual.length)) + "%", background: "var(--accent)" }} /></span>
        <span>{duration(part.hours)} {part.updated ? "left" : "estimated"}</span>
        {done > 0 && <button className="planner-link" type="button" onClick={ticks.clear}>Clear checks</button>}
      </div>}
      <div className="planner-phases">
        {groups(part, !combined && layout.phases).map(g => <section key={g.rows[0]} className="planner-phase">
          {!combined && <div className="planner-phase-head">
            <span>{g.label}</span>
            <span className="planner-hint">{duration(g.rows.reduce((sum, i) => sum + part.rows[i].to - part.rows[i].from, 0))}</span>
          </div>}
          <ol className="planner-phase-rows">
            {g.rows.map(i => {
              const step = part.rows[i];
              const name = activity(step);
              const now = remaining && i === 0;
              const checked = ticks.done.has(ids[i]);
              const next = part.rows[i + 1];
              return <li id={stepId(part, i)} key={ids[i]} aria-current={now ? "step" : undefined}>
                <div className={"planner-step-row" + (now ? " is-now" : "") + (checked ? " is-done" : "")}>
                  {milestone(step) ? <span className="planner-milestone" aria-label="Automatic milestone">◆</span> :
                  <input type="checkbox" className="planner-flat-check" data-help="planner.ticks" aria-label={`Check step ${i + 1} · ${name}`}
                    checked={checked} onChange={() => ticks.toggle(ids[i])} />}
                  <PlannerSprite part={part} step={step} />
                  <div className="planner-step-main">
                    <div className="planner-step-titleline">
                      <span className="planner-flat-no">{i + 1}</span>
                      {now && <strong className="wm-now">Now</strong>}
                      <b>{name}</b>
                      <span className="planner-step-qty">{units(step)}</span>
                    </div>
                    <Hint part={part} step={step} />
                    {i === 0 && until?.kind === "run" && until.until && <span className="planner-hint">Until {until.until}</span>}
                  </div>
                  <div className="planner-step-side">
                    <span>{duration(step.to - step.from)}</span>
                    <button className="btn btn--ghost btn--small" type="button" aria-expanded={detail === i}
                      data-help="planner.stepDetail" aria-label={`Details of step ${i + 1} · ${name}`}
                      onClick={() => setDetail(detail === i ? undefined : i)}>{detail === i ? "Less" : "Details"}</button>
                  </div>
                </div>
                {detail === i && <div className="wm-step-detail">
                  <WorkDetails step={step} part={part} onOpenCalc={onOpenCalc} />
                  {next && <p className="planner-hint">Then {activity(next)} · {duration(step.to - part.rows[0].from)} into this goal</p>}
                </div>}
              </li>;
            })}
          </ol>
        </section>)}
      </div>
    </div>
    {hasSidebar && <PlannerSidebar label={changes.length ? hasXp ? "Supplies & XP" : "Supplies" : "Experience"}>
      {changes.length > 0 && <section className="planner-card">
        <div className="planner-card-head"><h3>Supplies</h3></div>
        {changes.some(m => m.ready > 0) ? <Bill label="Have ready" lines={changes.filter(m => m.ready).slice(0, 5).map(m => ({ item: m.item, quantity: m.ready }))} />
          : <p className="planner-hint">No supplies spent.</p>}
        <Bill label="Net gains" lines={changes.filter(m => m.change > 0).slice(0, 4).map(m => ({ item: m.item, quantity: m.change }))} />
        {editable.length > 0 && <>
          <h4>Change source</h4>
          <div className="wm-links">{editable
            .map(({ item }) => <button key={item.id} type="button" data-help="planner.changeSource" className="planner-link"
              aria-expanded={source === item.id} onClick={() => setSource(source === item.id ? undefined : item.id)}>{item.name}</button>)}</div>
          {source && <ItemSource key={source} part={part} route={route} item={source} saveReadAt={saveReadAt} />}
        </>}
        {changes.length > 5 && <p className="planner-hint">See Materials for all {changes.length} changes.</p>}
      </section>}
      <Experience parts={[part]} />
    </PlannerSidebar>}
  </div>;
}

function Advice({ part, route, steps, prepare }: ViewProps & { steps: boolean }) {
  const { bestWays = [], upgrades = [], confidence, production } = part.quote;
  if (part.done && route.remaining) return null;
  const responses = part.current && route.remaining ? route.track?.responses : confidence?.responses;
  const needed = part.current && route.remaining ? route.track?.remaining?.next?.neededItems
    : !part.index && !route.remaining && route.result.next?.neededItems;
  const choose = (a: WorldAlt) => {
    const goal = part.goal;
    if (!goal || a.hours == null) return;
    if (goal.kind === "level" && !a.variant && a.id !== goal.openingRow) {
      if (goal.method === "chosen" && goal.rows?.length === 1) return;
      return () => {
        updateGoal(goal.id, { openingRow: a.id, openingName: a.name });
        requestAnimationFrame(() => document.getElementById("calculate-plan")?.focus());
      };
    }
  };
  const firstSkill = part.goal?.kind === "level" ? part.quote.skillName : undefined;
  const firstTraining = firstSkill ? part.rows.findIndex(s => s.kind === "run" &&
    s.work?.skill === part.goal?.skill && !s.work?.supplyItem && !s.work?.forUpgrade) : -1;
  const where = (a: WorldAlt) => {
    const row = part.rows.findIndex(s => (s.rowId === a.id && (a.kind === "buy" || s.work?.variant === a.variant)) || s.work?.forUpgrade === a.id);
    if (row === -1 || (firstSkill && a.kind === "row" && row !== firstTraining)) return null;
    return steps && a.kind === "buy"
      ? <button className="planner-link" data-help="planner.jumpStep" type="button" onClick={() =>
        document.getElementById(stepId(part, row))?.scrollIntoView({ block: "center" })}>Step {row + 1}</button>
      : <span className="planner-hint">{firstSkill && a.kind === "row" ? " · Current step " : "Step "}{row + 1}</span>;
  };
  return <>
    {confidence?.forked && <div className="wm-stack wm-odds" data-help="next.confidence">
      <span>{part.updated ? "Original estimate · " : ""}{confidence.luckLabel} · {duration(confidence.atLuckHours)}
        {" · "}Median {duration(confidence.medianHours)}</span>
      {!!responses?.length && <DropAdvice responses={responses} />}
    </div>}
    {needed && needed.length > 0 && <div className="wm-tools">
      <Bill label="Needed for the next upgrade" lines={needed} />
      <button type="button" className="btn btn--small" data-help="planner.prepare" onClick={() => prepare(needed)}>Plan supplies</button>
    </div>}
    {(bestWays.length > 0 || upgrades.length > 0) && <details className="wm-advice">
      <summary data-help="planner.advice">{[bestWays.length ? "Compare activities" : "", upgrades.length ? "Compare upgrades" : ""].filter(Boolean).join(" · ")}
        {part.updated && " · original comparison"}</summary>
      <div className="wm-comparisons">
        {bestWays.length > 0 && (part.goal?.kind === "item" && part.goal.item && part.number && route.request.sequence
          ? <SourceComparison key={part.goal.id + route.result.snapshotTime} part={part} route={route} goal={part.goal} />
          : <AltTable title="Best ways" alts={bestWays} choose={choose} firstSkill={firstSkill}
          pet={!!production?.pet} empty="" link={where} />)}
        {upgrades.length > 0 && <AltTable title="Next upgrades" alts={upgrades} pet={!!production?.pet} empty="" link={where} />}
      </div>
    </details>}
  </>;
}

export function RouteViews({ route, parts, view, ...tools }: RouteTools & {
  route: PlannerRoute; parts: RoutePart[]; view: PlannerView;
}) {
  const combined = parts.length > 1 && view === "steps";
  const prep = combined ? [] : route.parts.filter(p => p.quote.sharedFor?.some(n => parts.some(g => g.number === n)));
  return <div className="wm-stack">
    {prep.length > 0 && <div className="wm-tools planner-hint">
      <span>Shared preparation · counted once in Overview</span>
      {prep.map(p => <button key={p.index} className="planner-link" data-help="planner.link" type="button"
        onClick={() => tools.openPart(p)}>{p.title} · {duration(p.hours)}</button>)}
    </div>}
    {view === "materials" && <Materials route={route} parts={parts} openPart={tools.openPart} />}
    {parts.map(part => <div key={part.index} className="wm-stack">
      {parts.length > 1 && <div className="wm-tools"><strong>{part.number ? "Goal " + part.number : "Shared preparation"} · {part.title}</strong>
        <span>{duration(part.hours)}</span></div>}
      {part.quote.sharedFor && <div>For <GoalLinks route={route} numbers={part.quote.sharedFor} openPart={tools.openPart} /></div>}
      {part.quote.outOfReach && part.quote.outOfReach !== route.result.outOfReach && <p className="next-out">{part.quote.outOfReach}</p>}
      {part.waiting && <p className="next-out">{part.waiting}</p>}
      {part.truncated && <p className="planner-hint">Showing the first {part.rows.length} steps. Materials covers the full example.</p>}
      <BatchNote batch={part.quote.batching} />
      {part.done && route.remaining ? <p className="planner-hint">Completed on the save. Choose Original plan to see these steps.</p>
        : view === "tree" ? <GoalTree part={part} route={route} {...tools} />
        : view === "steps" ? <GoalSteps combined={combined} part={part} route={route} {...tools} /> : null}
      {!combined && <Advice part={part} route={route} steps={view === "steps"} {...tools} />}
    </div>)}
  </div>;
}

// A source is a whole-goal constraint. A first-move quote can switch activities
// later, so only show a time obtained with the actual override in place.
function SourceComparison({ route, part, goal }: { route: PlannerRoute; part: RoutePart; goal: PlanGoal }) {
  type Quote = { request: WorldPlanRequest; result: WorldPlanResult; goal: PlanGoal; hours?: number | null };
  const { status: { saveId } } = useGameData();
  const [quote, setQuote] = useState<Quote>();
  const [pending, setPending] = useState<string>();
  const [error, setError] = useState("");
  const controller = useRef<AbortController | undefined>(undefined);
  const busy = usePlan().status;
  useEffect(() => () => controller.current?.abort(), []);
  function cancel() {
    controller.current?.abort();
    setPending(undefined);
  }
  async function check(alt: WorldAlt) {
    const item = goal.item!, index = part.number! - 1;
    const source = alt.sourceKey!;
    const sequence = route.request.sequence!.slice();
    const previous = sequence[index];
    const farming = { ...previous.farming };
    delete farming[item];
    sequence[index] = { ...previous, sources: { ...previous.sources, [item]: source }, farming };
    const request = { ...route.request, sequence };
    const draft = { ...goal, sources: { ...goal.sources, [item]: source }, farming: { ...goal.farming } };
    delete draft.farming[item];
    const token = new AbortController();
    controller.current = token;
    setQuote(undefined);
    setPending(source);
    setError("");
    try {
      let job = await api.worldPreview(request);
      while (!job.finished) {
        if (token.signal.aborted) { void api.worldPreviewCancel(job.jobId).catch(() => undefined); return; }
        await new Promise(resolve => window.setTimeout(resolve, 250));
        job = await api.worldPreviewStatus(job.jobId);
      }
      if (!job.result || job.error) throw new Error(job.error || "No forecast returned.");
      const result = job.result;
      const chosen = result.parts?.filter(p => !p.sharedFor?.length)[index];
      if (!chosen?.reached) throw new Error(chosen?.outOfReach ?? result.outOfReach ?? "Source unavailable.");
      if (!token.signal.aborted) setQuote({ request, goal: draft, result, hours: chosen.hours });
    } catch (e) {
      if (!token.signal.aborted) setError(e instanceof Error ? e.message : "Could not preview this source.");
    } finally {
      if (!token.signal.aborted) setPending(undefined);
    }
  }
  return <section className="planner-card">
    <h3>Source for {part.title}</h3>
    <p className="planner-hint">Preview the full plan with one source for this goal. Following stays unchanged.</p>
    <div className="wm-tools">Original estimate · Goal {duration(part.quote.hours)} · Plan {duration(route.result.bestHours)}</div>
    {part.quote.bestWays?.map((a, i) => {
      const current = a.sourceKey && goal.sources?.[goal.item!] === a.sourceKey;
      const choice = a.sourceKey && quote?.goal.sources?.[goal.item!] === a.sourceKey ? quote : undefined;
      return <div key={a.id + i} className="wm-tools source-quote">
        <span>{a.name}{a.reason && <small className="planner-hint"> · {a.reason}</small>}</span>
        {current ? <strong>Selected</strong> : choice ? <>
          <span role="status">Goal {duration(choice.hours)} · Plan {duration(choice.result.bestHours)}</span>
          <button type="button" className="btn btn--small btn--primary" data-help="planner.chooseMethod"
            onClick={() => {
              applySourcePreview(choice.goal, choice.request, choice.result, saveId);
              requestAnimationFrame(() => document.getElementById("calculate-plan")?.focus());
            }}>Use source</button>
        </> : a.sourceKey && a.hours != null && a.sourceKey !== "farm:choose" && (
          pending === a.sourceKey
            ? <button className="btn btn--small" type="button" data-help="next.cancel" onClick={cancel}>Cancel preview</button>
            : <button type="button" className="btn btn--small" data-help="planner.previewSource"
                disabled={!!pending || (!!busy && !busy.finished)} aria-label={"Preview source · " + a.name}
                onClick={() => void check(a)}>Preview source</button>)}
      </div>;
    })}
    {error && <p role="alert" className="planner-error">{error}</p>}
  </section>;
}
