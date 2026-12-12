import { useCallback, useMemo, useState, type ReactNode } from "react";
import type { PlanQuantity, PlanStep } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { formatHours, formatNumber } from "../lib/format";

/**
 * Steps view: an alternate way to read a computed plan. Each goal's step tree is walked inputs-first and flattened
 * into one checklist; steps doing the same thing (same calculator rows, same enemy) are merged into one row with the
 * totals added up. A plan-wide ledger shows what is needed, started with, made, and left over. It is the default;
 * the tree view is the toggle's other side. This only reads PlanStep data.
 */

export type PlannerView = "tree" | "steps" | "materials";

const VIEW_KEY = "planner.view";
const DONE_KEY = "planner.stepsDone";

type Ref = PlanQuantity["item"];
type EnemyRef = Parameters<typeof ObjectRefChip>[0]["objectRef"];
type Segment = PlanStep["segments"][number];
type SkillRef = PlanStep["skills"][number]["skill"];

/** What the save says now (structurally the Planner's LiveInfo). */
export interface FlatLive {
  bank: (itemId: string) => number;
  startBank: Record<string, number>;
  action?: string;
}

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

function qty(v: number): number {
  return Math.ceil(v - 1e-9);
}

function clamp01(v: number): number {
  return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0;
}

// ---- view toggle --------------------------------------------------------------------------------------------------

export function usePlannerView(): [PlannerView, (v: PlannerView) => void] {
  const [view, setView] = useState<PlannerView>(() => {
    const v = readStore<string>(VIEW_KEY, "steps");
    return v === "tree" || v === "materials" ? v : "steps";
  });
  const set = useCallback((v: PlannerView) => {
    setView(v);
    writeStore(VIEW_KEY, v);
  }, []);
  return [view, set];
}

export function PlannerViewToggle({ value, onChange }: { value: PlannerView; onChange: (v: PlannerView) => void }) {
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
      {btn("steps", "Steps", "One checklist per goal, inputs first, same steps merged")}
      {btn("tree", "Tree", "Every step under the item it makes")}
      {btn("materials", "Materials", "What this goal spends, starts with, makes and leaves")}
    </span>
  );
}

// ---- flattening ---------------------------------------------------------------------------------------------------

interface FlatRow {
  key: string;
  kind: "action" | "fight" | "train" | "missing";
  title: string;
  firstSeg?: Segment;
  enemy?: EnemyRef;
  /** The plan steps merged into this row, in plan order. */
  steps: PlanStep[];
  hours: number;
  actions: number;
  kills: number;
  levels: Map<string, { skill: SkillRef; from: number; to: number }>;
  /** Items the merged steps exist to make (step.item). */
  mains: Map<string, Ref>;
  consumed: Map<string, PlanQuantity>;
  produced: Map<string, PlanQuantity>;
  missing: Map<string, PlanQuantity>;
  /** Whitelisted inputs (free). */
  free: Map<string, PlanQuantity>;
  rowNames: Set<string>;
}

function addAll(map: Map<string, PlanQuantity>, list: PlanQuantity[]) {
  for (const q of list) map.set(q.item.id, { item: q.item, quantity: (map.get(q.item.id)?.quantity ?? 0) + q.quantity });
}

/** What a step does itself (not its children); null for steps that only group their children. */
function ownKind(s: PlanStep): { key: string; kind: FlatRow["kind"]; title: string; enemy?: EnemyRef } | null {
  if (s.segments.length) {
    const ids = [...new Set(s.segments.map((g) => `${g.skill}:${g.row.id}`))].sort();
    return { key: `seg:${ids.join("+")}`, kind: "action", title: [...new Set(s.segments.map((g) => g.row.name))].join(" / ") };
  }
  if (s.enemy) return { key: `fight:${s.enemy.id}`, kind: "fight", title: s.enemy.name ?? s.title, enemy: s.enemy };
  if (s.combat) return { key: `train:${s.combat.enemy.id}`, kind: "train", title: s.combat.enemy.name ?? s.title, enemy: s.combat.enemy };
  if (s.missing.length) return { key: `missing:${s.item?.id ?? s.title}`, kind: "missing", title: s.title };
  return null;
}

/** Hours the step takes itself: its segments, else its total minus its children's. */
function ownHours(s: PlanStep): number {
  if (s.segments.length) return s.segments.reduce((h, g) => h + g.hours, 0);
  return Math.max(0, s.totalHours - s.children.reduce((h, c) => h + c.totalHours, 0));
}

/** A level/action step that first runs on the bank's inputs, then on inputs its sub-steps get: its bank stretches, else null. */
function bankPart(s: PlanStep): Segment[] | null {
  const bank = s.segments.filter((g) => g.bankInputs === true);
  return bank.length && s.segments.some((g) => g.bankInputs === false) ? bank : null;
}

/** Inputs-first (post-order) walk; a repeated step merges into its first row, which comes before every later use. */
export function flattenStep(root: PlanStep): FlatRow[] {
  const rows = new Map<string, FlatRow>();
  const visit = (s: PlanStep) => {
    // The stretch the bank's inputs cover comes first: nothing needs making for it.
    const bank = bankPart(s);
    if (bank) {
      const hours = bank.reduce((h, g) => h + g.hours, 0);
      const skill = s.skills.length === 1 ? s.skills[0].skill : undefined;
      const key = `bank:${s.goalId}:${bank[0].row.id}`;
      rows.set(key, {
        key,
        kind: "action",
        title: `${[...new Set(bank.map((g) => g.row.name))].join(" / ")} — with bank contents (lasts ${formatHours(hours)})`,
        firstSeg: bank[0],
        steps: [s],
        hours,
        actions: bank.reduce((a, g) => a + g.actions, 0),
        kills: 0,
        levels: skill ? new Map([[skill.id, { skill, from: bank[0].fromLevel, to: bank[bank.length - 1].toLevel }]]) : new Map(),
        mains: new Map(),
        consumed: new Map(),
        produced: new Map(),
        missing: new Map(),
        free: new Map(),
        rowNames: new Set(bank.map((g) => g.row.name)),
      });
    }
    s.children.forEach(visit);
    const k = ownKind(s);
    if (!k) return;
    // A split step: the bank row above has its bank stretches.
    const rest = bank ? s.segments.filter((g) => g.bankInputs !== true) : s.segments;
    let r = rows.get(k.key);
    if (!r) {
      r = {
        key: k.key,
        kind: k.kind,
        title: k.title,
        firstSeg: rest[0],
        enemy: k.enemy,
        steps: [],
        hours: 0,
        actions: 0,
        kills: 0,
        levels: new Map(),
        mains: new Map(),
        consumed: new Map(),
        produced: new Map(),
        missing: new Map(),
        free: new Map(),
        rowNames: new Set(),
      };
      rows.set(k.key, r);
    }
    r.steps.push(s);
    r.hours += bank ? rest.reduce((h, g) => h + g.hours, 0) : ownHours(s);
    for (const g of rest) {
      r.actions += g.actions;
      r.rowNames.add(g.row.name);
    }
    if (k.kind === "fight") r.kills += s.kills || 0;
    for (const sk of s.skills) {
      const l = r.levels.get(sk.skill.id);
      r.levels.set(
        sk.skill.id,
        l ? { ...l, from: Math.min(l.from, sk.fromLevel), to: Math.max(l.to, sk.toLevel) } : { skill: sk.skill, from: sk.fromLevel, to: sk.toLevel },
      );
    }
    if (s.item) r.mains.set(s.item.id, s.item);
    addAll(r.consumed, s.consumed);
    addAll(r.produced, s.produced);
    addAll(r.missing, s.missing);
    addAll(r.free, s.free ?? []);
  };
  visit(root);
  return [...rows.values()];
}

/** Share done by the save: bank gained toward what the row makes (lowest of its main items). */
function rowFraction(row: FlatRow, live: FlatLive | undefined): number | undefined {
  if (!live) return undefined;
  let f: number | undefined;
  for (const id of row.mains.keys()) {
    const made = row.produced.get(id)?.quantity ?? 0;
    if (made <= 0) continue;
    const share = clamp01((live.bank(id) - (live.startBank[id] ?? 0)) / made);
    f = f === undefined ? share : Math.min(f, share);
  }
  return f;
}

function hasSettings(s: PlanStep): boolean {
  return !!(s.item && (s.sources?.length || s.source)) || !!s.enemy || !!s.droppedBy?.length || !!s.options?.length;
}

// ---- ticks --------------------------------------------------------------------------------------------------------

function useTicks(goalId: string) {
  const [done, setDone] = useState<Set<string>>(() => new Set(readStore<Record<string, string[]>>(DONE_KEY, {})[goalId] ?? []));
  const save = (next: Set<string>) => {
    setDone(next);
    const all = readStore<Record<string, string[]>>(DONE_KEY, {});
    if (next.size) all[goalId] = [...next];
    else delete all[goalId];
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

// ---- per-goal checklist -------------------------------------------------------------------------------------------

function Chips({ list, className }: { list: PlanQuantity[]; className?: string }) {
  return (
    <>
      {list.map((q) => (
        <span key={q.item.id} className={className}>
          <ObjectRefChip objectRef={q.item} quantity={qty(q.quantity)} />
        </span>
      ))}
    </>
  );
}

export function FlatSteps({
  step,
  live,
  onOpenCalc,
  renderSettings,
}: {
  step: PlanStep;
  live?: FlatLive;
  onOpenCalc: (skill: string, row: string) => void;
  /** The tree view's source / fight / setup controls for one step, shown behind a row's gear button. */
  renderSettings: (step: PlanStep) => ReactNode;
}) {
  const rows = useMemo(() => flattenStep(step), [step]);
  const ticks = useTicks(step.goalId);
  const [open, setOpen] = useState<string | undefined>();
  const notes = useMemo(() => {
    const all = new Set<string>();
    const walk = (s: PlanStep) => {
      s.children.forEach(walk);
      s.notes.forEach((t) => all.add(t));
    };
    walk(step);
    return [...all];
  }, [step]);

  if (!rows.length) return null;

  const state = rows.map((r) => {
    const fraction = rowFraction(r, live);
    const auto = fraction !== undefined && fraction >= 0.999;
    return { fraction, auto, done: ticks.done.has(r.key) || auto };
  });
  const doneCount = state.filter((s) => s.done).length;
  const hoursLeft = rows.reduce((h, r, i) => h + (state[i].done ? 0 : r.hours), 0);

  return (
    <div className="planner-flat" data-help="planner.steps">
      <div className="planner-flat-head">
        <span>
          {doneCount} of {rows.length} steps
        </span>
        <span className="planner-flat-track" aria-hidden="true">
          <span style={{ width: `${((doneCount / rows.length) * 100).toFixed(1)}%` }} />
        </span>
        <span>{formatHours(hoursLeft)} left</span>
        {ticks.done.size ? (
          <button type="button" className="btn btn--ghost btn--small" title="Untick every step of this goal" onClick={ticks.clear}>
            Clear ticks
          </button>
        ) : null}
      </div>
      <ol className="planner-flat-list">
        {rows.map((r, i) => {
          const { fraction, auto, done } = state[i];
          const now = !!live?.action && (r.rowNames.has(live.action) || r.title === live.action);
          const outputs = [...r.produced.values()];
          const mains = outputs.filter((q) => r.mains.has(q.item.id));
          const extras = outputs.filter((q) => !r.mains.has(q.item.id));
          const inputs = [...r.consumed.values()];
          const free = [...r.free.values()];
          const settingsStep = r.steps.find(hasSettings);
          const levels = [...r.levels.values()].filter((l) => l.to > l.from);
          return (
            <li
              key={r.key}
              className={`planner-flat-row${done ? " is-done" : ""}${now ? " is-now" : ""}${r.kind === "missing" || r.missing.size ? " is-missing" : ""}`}
            >
              <input
                type="checkbox"
                className="planner-flat-check"
                checked={done}
                disabled={auto}
                title={auto ? "Done, by your save" : "Tick when done"}
                aria-label={`${r.title} done`}
                onChange={() => ticks.toggle(r.key)}
              />
              <div className="planner-flat-main">
                <div className="planner-flat-title">
                  <span className="planner-flat-no">{i + 1}</span>
                  {r.kind === "action" && r.firstSeg ? (
                    <button type="button" className="planner-link" title="Open in Calculators" onClick={() => onOpenCalc(r.firstSeg!.skill, r.firstSeg!.row.id)}>
                      <ItemIcon icon={r.firstSeg.row.icon} name={r.firstSeg.row.name} size={16} />
                      {r.title}
                    </button>
                  ) : r.enemy ? (
                    <>
                      <span className="planner-flat-verb">{r.kind === "train" ? "Train at" : "Fight"}</span>
                      <ObjectRefChip objectRef={r.enemy} />
                    </>
                  ) : (
                    <span>{r.title}</span>
                  )}
                  {levels.map((l) => (
                    <span key={l.skill.id} className="planner-level-chip" title={`${l.skill.name} ${l.from}→${l.to}`}>
                      <ItemIcon icon={l.skill.icon} name={l.skill.name} size={14} />
                      {l.from}→{l.to}
                    </span>
                  ))}
                  <span className="planner-hint">
                    {r.actions ? `${formatNumber(Math.round(r.actions))} actions` : r.kills ? `${formatNumber(Math.round(r.kills))} kills` : ""}
                    {r.steps.length > 1 ? ` · ${r.steps.length} merged` : ""}
                    {auto ? " · done by your save" : ""}
                  </span>
                </div>
                {inputs.length || free.length || outputs.length || r.missing.size ? (
                  <div className="planner-flat-flow">
                    <Chips list={inputs} className="planner-flat-in" />
                    {free.length ? (
                      <span className="planner-flat-free" title="Whitelisted: taken as free">
                        <span className="planner-flat-free-k">free</span>
                        <Chips list={free} className="planner-flat-in" />
                      </span>
                    ) : null}
                    {(inputs.length || free.length) && outputs.length ? (
                      <span className="planner-flat-arrow" aria-label="makes">
                        →
                      </span>
                    ) : null}
                    <Chips list={mains} className="planner-flat-out" />
                    <Chips list={extras} className="planner-flat-extra" />
                    {r.missing.size ? (
                      <>
                        <span className="planner-flat-short-k">Missing</span>
                        <Chips list={[...r.missing.values()]} className="planner-flat-short" />
                      </>
                    ) : null}
                  </div>
                ) : null}
                {open === r.key && settingsStep ? <div className="planner-flat-settings">{renderSettings(settingsStep)}</div> : null}
              </div>
              <div className="planner-flat-side">
                {fraction !== undefined && !done ? (
                  <span className={`planner-flat-bar${now ? " is-now" : ""}`} title={`${Math.round(fraction * 100)} % done, by your save`}>
                    <span style={{ width: `${(fraction * 100).toFixed(1)}%` }} />
                  </span>
                ) : null}
                <span className="planner-flat-time">{r.kind === "missing" ? "—" : formatHours(r.hours)}</span>
                {settingsStep ? (
                  <button
                    type="button"
                    className={`btn btn--ghost btn--small${open === r.key ? " is-open" : ""}`}
                    title="How this step is done (source, setup, gear)"
                    aria-expanded={open === r.key}
                    onClick={() => setOpen(open === r.key ? undefined : r.key)}
                  >
                    ⚙
                  </button>
                ) : null}
              </div>
            </li>
          );
        })}
      </ol>
      {notes.length ? (
        <ul className="planner-step-notes">
          {notes.map((t) => (
            <li key={t}>{t}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

// ---- plan-wide ledger ---------------------------------------------------------------------------------------------

export function PlanLedger({ steps, startBank }: { steps: PlanStep[]; startBank?: Record<string, number> }) {
  const data = useMemo(() => {
    const refs = new Map<string, Ref>();
    const order: string[] = [];
    const need = new Map<string, number>();
    const make = new Map<string, number>();
    const short = new Map<string, number>();
    const mains = new Set<string>();
    const note = (item: Ref, listed: boolean) => {
      if (!refs.has(item.id)) refs.set(item.id, item);
      if (listed && !order.includes(item.id)) order.push(item.id);
    };
    const add = (m: Map<string, number>, q: PlanQuantity) => m.set(q.item.id, (m.get(q.item.id) ?? 0) + q.quantity);
    const walk = (s: PlanStep) => {
      s.children.forEach(walk);
      s.consumed.forEach((q) => (note(q.item, true), add(need, q)));
      s.missing.forEach((q) => (note(q.item, true), add(short, q)));
      s.produced.forEach((q) => (note(q.item, false), add(make, q)));
      if (s.item) {
        mains.add(s.item.id);
        note(s.item, false);
      }
    };
    steps.forEach(walk);
    for (const id of mains) if (!order.includes(id)) order.push(id);
    const byproducts = [...make.keys()].filter((id) => !need.has(id) && !mains.has(id));
    return { refs, order, need, make, short, byproducts };
  }, [steps]);

  if (!data.order.length) return null;

  return (
    <details className="planner-summary planner-ledger" open data-help="planner.ledger">
      <summary>Materials ledger</summary>
      <table className="planner-ledger-table">
        <thead>
          <tr>
            <th>Item</th>
            <th title="Spent by the plan's steps">Need</th>
            <th title="In your bank when the plan was worked out">Start</th>
            <th title="Made by the plan's steps">Make</th>
            <th title="Start + make − need">Left</th>
          </tr>
        </thead>
        <tbody>
          {data.order.map((id) => {
            const need = data.need.get(id) ?? 0;
            const make = data.make.get(id) ?? 0;
            const start = startBank?.[id];
            const short = data.short.get(id) ?? 0;
            const left = start === undefined ? undefined : start + make - need;
            return (
              <tr key={id} className={short > 0 ? "is-short" : undefined}>
                <td>
                  <ObjectRefChip objectRef={data.refs.get(id)!} />
                </td>
                <td className="num">{need ? formatNumber(qty(need)) : "—"}</td>
                <td className="num">{start === undefined ? "—" : formatNumber(start)}</td>
                <td className="num">{make ? formatNumber(qty(make)) : "—"}</td>
                <td className={`num${short > 0 || (left !== undefined && left < -1e-9) ? " planner-ledger-neg" : ""}`}>
                  {short > 0 ? `−${formatNumber(qty(short))} short` : left === undefined ? "—" : formatNumber(Math.floor(left + 1e-9))}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      {data.byproducts.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Byproducts</span>
          <span className="planner-qty">
            {data.byproducts.map((id) => (
              <ObjectRefChip key={id} objectRef={data.refs.get(id)!} quantity={qty(data.make.get(id) ?? 0)} />
            ))}
          </span>
        </div>
      ) : null}
    </details>
  );
}
