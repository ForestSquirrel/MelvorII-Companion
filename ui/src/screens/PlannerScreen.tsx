import { createContext, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { CalcRow, CalcSkill, ItemSummary, PlanGoal, PlanQuantity, PlanResult, PlanSource, PlanStep, TrainSpot } from "../api/types";
import { CandidateGear } from "../components/combat/CandidateGear";
import { IconPicker, itemChoice } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { JobProgress } from "../components/combat/JobProgress";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { useFetch } from "../data/useFetch";
import {
  addGoals,
  cancelPlan,
  checkSave,
  clearPlan,
  computePlan,
  moveBlock,
  moveGoal,
  newGoalId,
  planBlocks,
  planKey,
  removeGoal,
  removeGroup,
  updateGoal,
  usePlan,
  bestLoadoutEnemies,
  setBestLoadout,
  setAlwaysBestLoadout,
  setOvernight,
  setFightSupplies,
  setFarming,
  ensureLists,
  resetLists,
  setLists,
} from "../data/planStore";
import { formatHours, formatNumber } from "../lib/format";
import { FlatSteps, PlanLedger, PlannerViewToggle, usePlannerView, type PlannerView } from "./PlannerSteps";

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
const COMBAT_NAME = Object.fromEntries(COMBAT_SKILLS);

function n(v: number): string {
  return formatNumber(Math.round(v));
}

function qty(v: number): string {
  return formatNumber(Math.ceil(v - 1e-9));
}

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

/** What the save says now, for progress bars drawn over a computed plan without recomputing it. */
interface LiveInfo {
  xp: Record<string, number>;
  bank: (itemId: string) => number;
  startBank: Record<string, number>;
  /** The save's current action name and skill name (header), e.g. "Ironsteel Bar" / "Smithing". */
  action?: string;
  skillName?: string;
}
const LiveContext = createContext<LiveInfo | undefined>(undefined);

/** Share done of a step (0–1) by what the save shows now: bank gained toward an item, else XP toward its levels. */
function stepFraction(step: PlanStep, goal: PlanGoal | undefined, live: LiveInfo): number | undefined {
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

function clamp01(v: number): number {
  return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0;
}

/** The step is what the character is doing right now (an action of one of its segments, or its training enemy). */
function stepIsNow(step: PlanStep, live: LiveInfo, spot?: TrainSpot): boolean {
  if (!live.action) return false;
  if ((step.combat ?? spot)?.enemy.name === live.action || step.enemy?.name === live.action) return true;
  return step.segments.some((s) => s.row.name === live.action) || step.children.some((c) => stepIsNow(c, live));
}

function ProgressBar({ fraction, now }: { fraction: number; now: boolean }) {
  const done = fraction >= 0.999;
  return (
    <span
      className={`planner-bar${done ? " planner-bar--done" : ""}${now ? " planner-bar--now" : ""}`}
      data-help="planner.progress"
      title={done ? "Done, by your save" : `${Math.round(fraction * 100)} % done, by your save${now ? " — doing it now" : ""}`}
    >
      <span className="planner-bar-fill" style={{ width: `${(fraction * 100).toFixed(1)}%` }} />
      <span className="planner-bar-label">{done ? "✓ done" : `${now ? "▶ " : ""}${Math.round(fraction * 100)} %`}</span>
    </span>
  );
}

/**
 * Planner: an ordered list of goals (reach a level, do an action N times, get items, train combat, checklist lines),
 * worked out on the host one after another (each starts from the levels and bank the previous left): time, the
 * actions level by level, what is spent and made, and a shopping list of what no step makes. Goals come from here or
 * from "+ Plan" on other tabs (Mastery tasks, calculator rows, items, training spots).
 */
export function PlannerScreen({
  hostConnected,
  onOpenCalc,
}: {
  hostConnected: boolean;
  onOpenCalc: (skill: string, row: string) => void;
}) {
  const plan = usePlan();
  const { version, lookup, status } = useGameData();
  const progress = useFetch(hostConnected && plan.result ? () => api.planProgress() : null, `progress|${version}|${plan.computedVersion ?? ""}`);
  const live: LiveInfo | undefined =
    plan.result && progress.value
      ? {
          xp: progress.value.xp,
          bank: (id) => lookup(id, "Item")?.owned ?? 0,
          startBank: plan.result.startBank ?? {},
          action: status.activeAction,
          skillName: status.activeSkill,
        }
      : undefined;
  const skills = useFetch(hostConnected ? () => api.calcSkills() : null, `skills|${version}`);
  const key = planKey(plan.goals, plan.alwaysBestLoadout, plan.whitelist, plan.blacklist, plan.overnight, plan.fightSupplies, plan.farming);
  const [confirmBest, setConfirmBest] = useState(false);
  const [listsOpen, setListsOpen] = useState(false);
  const [farmOpen, setFarmOpen] = useState(false);
  useEffect(() => {
    if (hostConnected) void ensureLists();
  }, [hostConnected]);
  const [view, setView] = usePlannerView();
  const stale = plan.computedFor !== key;
  const running = !!plan.status && !plan.status.finished;
  const saveChanged = !stale && !!plan.result && !!plan.computedVersion && plan.computedVersion !== version;

  // Recompute shortly after the goals change (a running job is replaced). The latest version is read when it fires.
  const versionRef = useRef(version);
  versionRef.current = version;
  useEffect(() => {
    if (!hostConnected || !stale) return;
    const t = window.setTimeout(() => void computePlan(versionRef.current), 350);
    return () => window.clearTimeout(t);
  }, [hostConnected, stale, key]);

  // A new save read: recompute only if it changed what the plan used (levels, combat setup), not for bank changes.
  useEffect(() => {
    if (hostConnected && !stale) void checkSave(version);
  }, [hostConnected, stale, version]);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">The Planner needs the tool running</div>
          <div className="empty-state-text">It works plans out with the calculators and your save.</div>
        </div>
      </div>
    );
  }

  const steps = new Map((plan.result?.steps ?? []).map((s) => [s.goalId, s]));
  const blocks = planBlocks(plan.goals);

  return (
    <div className="screen planner-screen">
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
      {farmOpen ? <FarmingDialog onClose={() => setFarmOpen(false)} /> : null}
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Planner</h1>
          <p className="screen-subtitle">
            Goals in order, each from the levels and bank the previous ones leave. Add goals here or with “+ Plan” on other tabs.
          </p>
        </div>
        <div className="planner-header-actions">
          <label className="planner-always" data-help="planner.alwaysBest">
            <input
              type="checkbox"
              checked={plan.alwaysBestLoadout}
              onChange={(e) => (e.target.checked ? setConfirmBest(true) : setAlwaysBestLoadout(false))}
            />
            Always use best loadout
          </label>
          <label className="planner-always" data-help="planner.overnight" title="Fewer, longer jobs: may take a little longer in total">
            <input type="checkbox" checked={plan.overnight} onChange={(e) => setOvernight(e.target.checked)} />
            Overnight friendly (WIP)
          </label>
          <label className="planner-always" data-help="planner.fightSupplies" title="Food, ammo, runes and potions a fight uses: made or bought as steps">
            <input type="checkbox" checked={plan.fightSupplies} onChange={(e) => setFightSupplies(e.target.checked)} />
            Plan fight supplies
          </label>
          {plan.goals.length ? <PlannerViewToggle value={view} onChange={setView} /> : null}
          <button
            type="button"
            className="btn btn--ghost"
            data-help="planner.lists"
            title="Items the planner takes as free, and items it ignores"
            onClick={() => setListsOpen(true)}
          >
            Item lists ({plan.whitelist.length} / {plan.blacklist.length})
          </button>
          <button
            type="button"
            className="btn btn--ghost"
            data-help="planner.farming"
            title="Plots and compost the plan may use; your pastures as they are"
            onClick={() => setFarmOpen(true)}
          >
            Farming &amp; ranching
          </button>
          <AddGoalMenu skills={skills.value ?? []} />
          {plan.goals.length ? (
            <button type="button" className="btn btn--ghost" data-help="planner.clear" onClick={() => clearPlan()}>
              Clear plan
            </button>
          ) : null}
        </div>
      </header>
      <div className="planner-scroll">
        {plan.goals.length === 0 ? (
          <div className="empty-state planner-empty">
            <div className="empty-state-title">No goals yet</div>
            <div className="empty-state-text">
              Add one above, or press “+ Plan” on a Mastery task (Live &amp; Stats → Masteries), a calculator row, an item or a
              training spot.
            </div>
          </div>
        ) : (
          <>
            <PlanSummary result={plan.result} stale={stale} />
            {view === "steps" && plan.result && !stale ? <PlanLedger steps={plan.result.steps} startBank={plan.result.startBank} /> : null}
            {saveChanged && !running ? (
              <div className="planner-savechanged" data-help="planner.refresh">
                Save changed since this plan — the progress bars follow it; Refresh plans again from where you are now.
                <button type="button" className="btn btn--ghost btn--small" onClick={() => void computePlan(version)}>
                  Refresh
                </button>
              </div>
            ) : null}
            {running ? (
              <div className="planner-progress">
                <JobProgress fraction={plan.status!.fraction}>
                  {plan.status!.phase === "training"
                    ? `Finding where to train… ${plan.status!.done} / ${plan.status!.total}`
                    : plan.status!.phase === "fighting"
                      ? `Fighting every enemy for drops… ${plan.status!.done} / ${plan.status!.total}`
                      : plan.status!.phase === "optimizing"
                        ? `Finding the best loadout… ${plan.status!.done} / ${plan.status!.total}`
                      : `Planning… ${plan.status!.done} / ${plan.status!.total} goals`}{" "}
                  <button type="button" className="btn btn--ghost btn--small" onClick={() => cancelPlan()}>
                    Cancel
                  </button>
                </JobProgress>
              </div>
            ) : null}
            {plan.error ? <p className="planner-error">{plan.error}</p> : null}
            <LiveContext.Provider value={stale ? undefined : live}>
            <ol className="planner-goals" data-help="planner.goals">
              {blocks.map((block, bi) =>
                block[0].group ? (
                  <li key={block[0].group} className="planner-group">
                    <div className="planner-group-head">
                      <strong>{block[0].groupLabel}</strong>
                      <span className="planner-group-time">
                        {formatHours(block.reduce((h, g) => h + (steps.get(g.id)?.totalHours ?? 0), 0))}
                      </span>
                      <BlockButtons id={block[0].id} first={bi === 0} last={bi === blocks.length - 1} />
                      <button type="button" className="btn btn--ghost btn--small" title="Remove this task's goals" onClick={() => removeGroup(block[0].group!)}>
                        ✕
                      </button>
                    </div>
                    <ol className="planner-goals planner-goals--inner">
                      {block.map((g, gi) => (
                        <GoalCard
                          key={g.id}
                          goal={g}
                          step={steps.get(g.id)}
                          skills={skills.value ?? []}
                          onOpenCalc={onOpenCalc}
                          view={view}
                          move={
                            <span className="planner-move">
                              <button type="button" className="btn btn--ghost btn--small" disabled={gi === 0} title="Earlier in the task" onClick={() => moveGoal(g.id, -1)}>
                                ↑
                              </button>
                              <button type="button" className="btn btn--ghost btn--small" disabled={gi === block.length - 1} title="Later in the task" onClick={() => moveGoal(g.id, 1)}>
                                ↓
                              </button>
                            </span>
                          }
                        />
                      ))}
                    </ol>
                  </li>
                ) : (
                  <GoalCard
                    key={block[0].id}
                    goal={block[0]}
                    step={steps.get(block[0].id)}
                    skills={skills.value ?? []}
                    onOpenCalc={onOpenCalc}
                    view={view}
                    move={<BlockButtons id={block[0].id} first={bi === 0} last={bi === blocks.length - 1} />}
                  />
                ),
              )}
            </ol>
            </LiveContext.Provider>
            {plan.result?.notes.length ? (
              <ul className="planner-notes">
                {plan.result.notes.map((t) => (
                  <li key={t}>{t}</li>
                ))}
              </ul>
            ) : null}
          </>
        )}
      </div>
    </div>
  );
}

function BlockButtons({ id, first, last }: { id: string; first: boolean; last: boolean }) {
  return (
    <span className="planner-move" data-help="planner.move">
      <button type="button" className="btn btn--ghost btn--small" disabled={first} title="Move earlier in the plan" onClick={() => moveBlock(id, -1)}>
        ↑
      </button>
      <button type="button" className="btn btn--ghost btn--small" disabled={last} title="Move later in the plan" onClick={() => moveBlock(id, 1)}>
        ↓
      </button>
    </span>
  );
}

// ---- summary ----------------------------------------------------------------------------------------------------

function PlanSummary({ result, stale }: { result?: PlanResult; stale: boolean }) {
  if (!result) return null;
  return (
    <section className={`planner-summary${stale ? " planner-summary--stale" : ""}`} data-help="planner.summary">
      <div className="planner-total">
        <span className="planner-total-label">Total time</span>
        <span className="planner-total-value">{formatHours(result.totalHours)}</span>
        {result.skills.length || result.techniques?.length ? (
          <span className="planner-levels">
            {result.skills.map((s) => (
              <span key={s.skill.id} className="planner-level-chip" title={`${n(s.xpGained)} XP`}>
                <ItemIcon icon={s.skill.icon} name={s.skill.name} size={16} />
                {s.skill.name} {s.fromLevel}→{s.toLevel}
              </span>
            ))}
            {(result.techniques ?? []).map((s) => (
              <span key={s.skill.id} className="planner-level-chip" data-help="planner.techniques" title={`${n(s.xpGained)} technique XP`}>
                <ItemIcon icon={s.skill.icon} name={s.skill.name} size={16} />
                {s.skill.name} technique {s.fromLevel}→{s.toLevel}
              </span>
            ))}
          </span>
        ) : null}
      </div>
      {result.shopping.length ? (
        <div className="planner-shopping" data-help="planner.shopping">
          <h3>Shopping list — not made by any step</h3>
          <table className="planner-table">
            <tbody>
              {result.shopping.map((l) => (
                <tr key={l.item.id}>
                  <td>
                    <ObjectRefChip objectRef={l.item} quantity={Math.ceil(l.quantity - 1e-9)} />
                  </td>
                  <td className="num">{l.hours !== undefined && l.hours !== null ? `≈ ${formatHours(l.hours)} from scratch` : "no skilling source"}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn--ghost btn--small"
                      title="Add a goal to get these (its inputs first)"
                      onClick={() =>
                        addGoals([{ id: newGoalId(), kind: "item", item: l.item.id, quantity: Math.ceil(l.quantity - 1e-9), useBank: true }])
                      }
                    >
                      + Get these
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
      {result.passive?.length ? (
        <div className="planner-shopping" data-help="planner.passive">
          <h3>Farming &amp; Ranching — alongside the plan</h3>
          <table className="planner-table">
            <tbody>
              {result.passive.map((p) => (
                <tr key={p.lane}>
                  <td>{p.name}</td>
                  <td className="num" title="Hours of growing or production the plan used">
                    {formatHours(p.hours)}
                  </td>
                  <td className="num" title="Hours steps waited on it">
                    {p.waited > 1e-6 ? `waited ${formatHours(p.waited)}` : "no wait"}
                  </td>
                  <td>
                    <Quantities list={p.gave} />
                  </td>
                  <td>{p.took.length ? <Quantities list={p.took.map((q) => ({ ...q, quantity: -q.quantity }))} signed /> : null}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
      {result.ranchUpkeep?.length ? (
        <details className="planner-bank" data-help="planner.upkeep" open>
          <summary>Ranching upkeep over the plan ({formatHours(result.totalHours)}) — not in the steps</summary>
          {result.ranchUpkeep.map((u) => (
            <div key={u.kind} className="planner-line">
              <span className="planner-hint">{u.kind}</span> <Quantities list={u.items} />
            </div>
          ))}
        </details>
      ) : null}
      {result.currencies?.length ? (
        <details className="planner-bank" data-help="planner.currencies">
          <summary>Spent in the shop (GP taken as free)</summary>
          <Quantities list={result.currencies} />
        </details>
      ) : null}
      {result.free?.length ? (
        <details className="planner-bank" data-help="planner.free">
          <summary>Free items used (whitelist)</summary>
          <Quantities list={result.free} />
        </details>
      ) : null}
      {result.bankChange.length ? (
        <details className="planner-bank">
          <summary>Bank change over the plan</summary>
          <Quantities list={result.bankChange} signed />
        </details>
      ) : null}
    </section>
  );
}

function Quantities({ list, signed }: { list: PlanQuantity[]; signed?: boolean }) {
  return (
    <span className="planner-qty">
      {list.map((q) => (
        <span key={q.item.id} className={signed ? (q.quantity < 0 ? "planner-neg" : "planner-pos") : undefined}>
          <ObjectRefChip objectRef={q.item} />
          <span className="planner-qty-n">
            {signed && q.quantity > 0 ? "+" : ""}
            {signed && q.quantity < 0 ? "−" + qty(-q.quantity) : qty(q.quantity)}
          </span>
        </span>
      ))}
    </span>
  );
}

// ---- goal cards -------------------------------------------------------------------------------------------------

function GoalCard({
  goal,
  step,
  skills,
  move,
  onOpenCalc,
  view = "tree",
}: {
  goal: PlanGoal;
  step?: PlanStep;
  skills: CalcSkill[];
  move: ReactNode;
  onOpenCalc: (skill: string, row: string) => void;
  view?: PlannerView;
}) {
  const kindLabel = { level: "Level", action: "Action", item: "Get item", combat: "Combat", kill: "Fight", technique: "Technique", note: "Checklist" }[goal.kind];
  const live = useContext(LiveContext);
  const fraction = step && live ? stepFraction(step, goal, live) : undefined;
  const now = !!step && !!live && stepIsNow(step, live, goal.spot);
  return (
    <li className={`planner-goal${step && !step.reached ? " planner-goal--stuck" : ""}${now ? " planner-goal--now" : ""}`}>
      <div className="planner-goal-head">
        <span className="planner-kind">{kindLabel}</span>
        <div className="planner-goal-edit">
          <GoalEditor goal={goal} skills={skills} />
        </div>
        {fraction !== undefined ? <ProgressBar fraction={fraction} now={now} /> : null}
        {step && goal.kind !== "note" ? <span className="planner-goal-time">{formatHours(step.totalHours)}</span> : null}
        {move}
        <button type="button" className="btn btn--ghost btn--small" title="Remove this goal" onClick={() => removeGoal(goal.id)}>
          ✕
        </button>
      </div>
      {goal.label && goal.kind !== "note" ? <div className="planner-goal-label">{goal.label}</div> : null}
      {step ? (
        // Combat goals are one training spot: the tree view already shows them flat, with the loadout.
        view === "steps" && goal.kind !== "combat" ? (
          <FlatSteps step={step} live={live} onOpenCalc={onOpenCalc} renderSettings={(s) => <StepSettings step={s} />} />
        ) : (
          <StepView step={step} onOpenCalc={onOpenCalc} spot={goal.spot} />
        )
      ) : null}
    </li>
  );
}

function SkillSelect({ skills, value, onChange }: { skills: CalcSkill[]; value?: string; onChange: (key: string) => void }) {
  return (
    <select value={value ?? ""} onChange={(e) => onChange(e.target.value)}>
      {value ? null : <option value="">Skill…</option>}
      {skills.map((s) => (
        <option key={s.key} value={s.key}>
          {s.name} ({s.level})
        </option>
      ))}
    </select>
  );
}

function NumberInput({ value, min = 1, max, onChange, width = 70 }: { value?: number; min?: number; max?: number; onChange: (v: number) => void; width?: number }) {
  const [text, setText] = useState(String(value ?? ""));
  useEffect(() => setText(String(value ?? "")), [value]);
  const commit = () => {
    const v = Math.round(Number(text));
    if (Number.isFinite(v) && v >= min && (max === undefined || v <= max)) onChange(v);
    else setText(String(value ?? ""));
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

function GoalEditor({ goal, skills }: { goal: PlanGoal; skills: CalcSkill[] }) {
  const set = (patch: Partial<PlanGoal>) => updateGoal(goal.id, patch);
  switch (goal.kind) {
    case "level":
      return (
        <>
          <SkillSelect skills={skills} value={goal.skill} onChange={(skill) => set({ skill, rows: [] })} />
          <span>to level</span>
          <NumberInput value={goal.target} max={120} onChange={(target) => set({ target })} width={52} />
          <select value={goal.method ?? "fastest"} data-help="planner.method" onChange={(e) => set({ method: e.target.value as PlanGoal["method"] })}>
            <option value="selfsufficient">fastest, counting inputs</option>
            <option value="fastest">fastest XP/h (inputs free)</option>
            <option value="chosen">with chosen actions</option>
          </select>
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
    case "item":
      return (
        <>
          <ItemPicker value={goal.item} onChange={(item) => set({ item })} />
          <span>×</span>
          <NumberInput value={goal.quantity} onChange={(quantity) => set({ quantity })} />
          <CountBank goal={goal} set={set} title="Off: from scratch, the item and its inputs all made (your bank is ignored)" />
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
          <span>to level</span>
          <NumberInput value={goal.target} max={120} onChange={(target) => set({ target })} width={52} />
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
      return (
        <>
          <span>Fight:</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} width={72} />
          <span data-help="planner.killGoal" title={goal.enemies?.length ? `${goal.enemies.length} eligible enemies` : undefined}>
            {goal.measure === "damage" ? "damage" : goal.measure === "hits" ? `hits of ≥ ${goal.minHit ?? 0} damage` : "kills"} on {goal.enemies?.length === 1 ? "its enemy" : `any of ${goal.enemies?.length ?? 0} eligible enemies`}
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

/** The Agility techniques (those the courses give XP to), with their current level. */
function TechniqueSelect({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const rows = useCalcRows("agility");
  const list = useMemo(() => {
    const seen = new Map<string, { id: string; name: string; level: number; cap: number }>();
    for (const r of rows.value ?? []) for (const p of r.progress ?? []) if (p.target.type === "AgilityTechnique") seen.set(p.target.id, { id: p.target.id, name: p.target.name, level: p.level, cap: p.cap });
    return [...seen.values()].sort((a, b) => a.name.localeCompare(b.name));
  }, [rows.value]);
  return (
    <select value={value ?? ""} data-help="planner.technique" onChange={(e) => e.target.value && onChange(e.target.value)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Technique…"}</option>}
      {value && !list.some((t) => t.id === value) ? <option value={value}>{value.slice(value.indexOf(":") + 1)}</option> : null}
      {list.map((t) => (
        <option key={t.id} value={t.id}>
          {t.name} ({t.level} / {t.cap})
        </option>
      ))}
    </select>
  );
}

function RowSelect({ skill, value, onChange }: { skill: string; value?: string; onChange: (row: CalcRow) => void }) {
  const rows = useCalcRows(skill);
  const list = rows.value ?? [];
  return (
    <select value={value ?? ""} onChange={(e) => list.find((r) => r.id === e.target.value) && onChange(list.find((r) => r.id === e.target.value)!)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Action…"}</option>}
      {value && !list.some((r) => r.id === value) ? <option value={value}>{value}</option> : null}
      {list.map((r) => (
        <option key={r.id} value={r.id}>
          {r.name} (lv {r.levelRequired}){r.unlocked ? "" : " — locked"}
        </option>
      ))}
    </select>
  );
}

function RowPicker({ skill, selected, onChange }: { skill: string; selected: string[]; onChange: (rows: string[]) => void }) {
  const rows = useCalcRows(skill);
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState("");
  const list = (rows.value ?? []).filter((r) => r.name.toLowerCase().includes(q.toLowerCase()));
  const names = (rows.value ?? []).filter((r) => selected.includes(r.id)).map((r) => r.name);
  return (
    <span className="planner-rowpicker">
      <button type="button" className="btn btn--small" data-help="planner.rows" onClick={() => setOpen((o) => !o)}>
        {selected.length ? `${selected.length} chosen: ${names.slice(0, 2).join(", ")}${names.length > 2 ? "…" : ""}` : "Choose actions…"}
      </button>
      {open ? (
        <div className="planner-rowpicker-pop">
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
      ) : null}
    </span>
  );
}

function ItemPicker({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const { items, lookup } = useGameData();
  const current = value ? lookup(value, "Item") : undefined;
  const [q, setQ] = useState("");
  const [open, setOpen] = useState(!value);
  const matches = useMemo(() => rankItems(items, q), [items, q]);
  if (!open && current)
    return (
      <button type="button" className="btn btn--small planner-item-current" title="Change the item" onClick={() => setOpen(true)}>
        <ItemIcon icon={current.icon} name={current.name} size={16} />
        {current.name}
      </button>
    );
  return (
    <span className="planner-itempicker">
      <input autoFocus placeholder="Item…" value={q} onChange={(e) => setQ(e.target.value)} onBlur={() => window.setTimeout(() => current && setOpen(false), 150)} />
      {matches.list.length ? (
        <div className="planner-itempicker-pop">
          {matches.list.map((i) => (
            <button
              key={i.id}
              type="button"
              className="planner-itempicker-row"
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => {
                onChange(i.id);
                setQ("");
                setOpen(false);
              }}
            >
              <ItemIcon icon={i.icon} name={i.name} size={16} />
              {i.name}
              {i.owned ? <span className="planner-hint">{formatNumber(i.owned)} owned</span> : null}
            </button>
          ))}
          {matches.more > 0 ? <div className="planner-hint planner-itempicker-more">{matches.more} more — keep typing</div> : null}
        </div>
      ) : null}
    </span>
  );
}

const PICKER_MAX = 200;

/**
 * Items whose name contains every word typed, best first: the whole name starts with the text, then a word starts with
 * it, then anywhere; then by name. At most PICKER_MAX shown (the rest counted).
 */
function rankItems(items: ItemSummary[], q: string): { list: ItemSummary[]; more: number } {
  const s = q.trim().toLowerCase();
  if (!s) return { list: [], more: 0 };
  const words = s.split(/\s+/);
  const scored: { item: ItemSummary; rank: number }[] = [];
  for (const i of items) {
    if (i.type !== "Item") continue;
    const name = i.name.toLowerCase();
    if (!words.every((w) => name.includes(w))) continue;
    const rank = name.startsWith(s) ? 0 : name.split(/[\s(-]+/).some((w) => w.startsWith(words[0])) ? 1 : 2;
    scored.push({ item: i, rank });
  }
  scored.sort((a, b) => a.rank - b.rank || a.item.name.localeCompare(b.item.name));
  return { list: scored.slice(0, PICKER_MAX).map((x) => x.item), more: Math.max(0, scored.length - PICKER_MAX) };
}

// ---- step results -----------------------------------------------------------------------------------------------

function StepView({
  step,
  onOpenCalc,
  child,
  spot,
}: {
  step: PlanStep;
  onOpenCalc: (skill: string, row: string) => void;
  child?: boolean;
  /** A combat goal's training spot it was added from (else the one the planner found). */
  spot?: TrainSpot;
}) {
  const nav = useNavigation();
  const live = useContext(LiveContext);
  const combat = step.combat ?? spot;
  const childFraction = child && live ? stepFraction(step, undefined, live) : undefined;
  return (
    <div className={child ? "planner-step planner-step--child" : "planner-step"}>
      {combat ? <CombatSpotView spot={combat} searched={!!step.combat} /> : null}
      {child ? (
        <div className="planner-step-title">
          {step.item ? <ObjectRefChip objectRef={step.item} /> : null}
          <span>{step.title}</span>
          {childFraction !== undefined && live ? <ProgressBar fraction={childFraction} now={stepIsNow(step, live)} /> : null}
          {step.wait ? <WaitTag hours={step.wait} /> : null}
          <span className="planner-goal-time">{formatHours(step.totalHours)}</span>
        </div>
      ) : step.wait ? (
        <div className="planner-step-title">
          <WaitTag hours={step.wait} />
        </div>
      ) : null}
      {step.item && (step.sources?.length || step.source) ? <SourcePicker step={step} /> : null}
      <FightView step={step} />
      {step.options?.length ? <SetupView step={step} skill="hunting" /> : null}
      {step.children.length ? (
        <div className="planner-children">
          {step.children.map((c, i) => (
            <StepView key={i} step={c} onOpenCalc={onOpenCalc} child />
          ))}
        </div>
      ) : null}
      {step.segments.length ? (
        <table className="planner-table planner-segments">
          <tbody>
            {step.segments.map((s, i) => (
              <tr key={i} className={live?.action === s.row.name ? "planner-seg--now" : undefined} title={live?.action === s.row.name ? "Doing this now" : undefined}>
                <td className="planner-seg-lv">
                  {s.fromLevel === s.toLevel ? `Lv ${s.fromLevel}` : `Lv ${s.fromLevel}→${s.toLevel}`}
                </td>
                <td>
                  <button type="button" className="planner-link" title="Open in Calculators" onClick={() => onOpenCalc(s.skill, s.row.id)}>
                    <ItemIcon icon={s.row.icon} name={s.row.name} size={16} />
                    {s.row.name}
                  </button>
                  {s.bankInputs !== undefined && s.bankInputs !== null ? (
                    <span
                      className={`planner-seg-tag${s.bankInputs ? " planner-seg-tag--bank" : ""}`}
                      data-help="planner.segmentInputs"
                      title={s.bankInputs ? "Runs on what the bank already holds" : "Runs on inputs the sub-steps below get for it"}
                    >
                      {s.bankInputs ? "bank inputs" : "inputs made"}
                    </span>
                  ) : null}
                </td>
                <td className="num">{n(s.actions)} actions</td>
                <td className="num">{n(s.xpPerHour)} XP/h</td>
                <td className="num">{formatHours(s.hours)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : null}
      {step.fromBank.length ? (
        <div className="planner-line">
          <span className="planner-line-k">From bank</span>
          <Quantities list={step.fromBank} />
        </div>
      ) : null}
      {step.consumed.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Spends</span>
          <Quantities list={step.consumed} />
        </div>
      ) : null}
      {step.free?.length ? (
        <div className="planner-line planner-line--free" title="Whitelisted: taken as free">
          <span className="planner-line-k">Free</span>
          <Quantities list={step.free} />
        </div>
      ) : null}
      {step.currencies?.length ? (
        <div className="planner-line" data-help="planner.currencies" title="Shop purchases: GP is taken as free">
          <span className="planner-line-k">Costs</span>
          <Quantities list={step.currencies} />
        </div>
      ) : null}
      {step.produced.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Makes</span>
          <Quantities list={step.produced} />
        </div>
      ) : null}
      {step.missing.length ? (
        <div className="planner-line planner-line--missing">
          <span className="planner-line-k">Missing</span>
          <Quantities list={step.missing} />
          {step.item && step.missing.some((m) => m.item.id === step.item!.id) ? (
            <button type="button" className="btn btn--ghost btn--small" title="See every way to get it" onClick={() => nav.openItem(step.item!.id)}>
              Ways to get it
            </button>
          ) : null}
        </div>
      ) : null}
      {!child && step.skills.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Levels</span>
          {step.skills.map((s) => (
            <span key={s.skill.id} className="planner-level-chip" title={`${n(s.xpGained)} XP`}>
              <ItemIcon icon={s.skill.icon} name={s.skill.name} size={14} />
              {COMBAT_NAME[s.skill.id] ?? s.skill.name} {s.fromLevel}→{s.toLevel}
            </span>
          ))}
        </div>
      ) : null}
      {step.notes.length ? (
        <ul className="planner-step-notes">
          {step.notes.map((t, i) => (
            <li key={i}>{t}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

/** A step's own controls (source, fight, setup), for the Steps view's gear button. */
function StepSettings({ step }: { step: PlanStep }) {
  return (
    <>
      {step.item && (step.sources?.length || step.source) ? <SourcePicker step={step} /> : null}
      <FightView step={step} />
      {step.options?.length ? <SetupView step={step} skill="hunting" /> : null}
    </>
  );
}

/**
 * The whitelist (free, unlimited: empty by default) and blacklist (ignored: geode pickaxes by default). An
 * item is on one list at most; the plan recomputes when either changes.
 */
/** "waits X": hours a step waits on plots or pastures to finish what it takes. */
function WaitTag({ hours }: { hours: number }) {
  return (
    <span className="planner-seg-tag" data-help="planner.wait" title="Waiting on plots or pastures (they grow alongside the plan from its start)">
      waits {formatHours(hours)}
    </span>
  );
}

/** The plan's farming (compost, plots per category) and the save's pastures, which the plan uses as they are. */
function FarmingDialog({ onClose }: { onClose: () => void }) {
  const { farming } = usePlan();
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
                  Plots grow alongside the plan from its start; a step only waits when they haven&apos;t grown enough yet. Seeds are inputs (got first);
                  compost only when you pick one.
                </p>
                <label className="planner-line">
                  Compost{" "}
                  <select className="select" value={farming.compost ?? ""} onChange={(e) => setFarming({ ...farming, compost: e.target.value || undefined })}>
                    <option value="">No compost</option>
                    {s.composts.map((c) => (
                      <option key={c.item.id} value={c.item.id}>
                        {c.item.name} ({formatNumber(c.quantity)} in bank)
                      </option>
                    ))}
                  </select>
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
                  The plan uses only these animals; it never assumes a pasture built or an animal bought (a source may hint at one change). Their food,
                  treats and maintenance are listed under the plan, not in its steps.
                </p>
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
  const { whitelist, blacklist } = usePlan();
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
          <div data-help="planner.whitelist">
          <ItemList
            title="Whitelist — free"
            hint="Always available, as many as needed: never made, bought or taken from your bank. Default: empty (Farming produce comes from your plots, alongside the plan)."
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

function ItemList({ title, hint, ids, onChange }: { title: string; hint: string; ids: string[]; onChange: (ids: string[]) => void }) {
  const { lookup } = useGameData();
  const [adding, setAdding] = useState(0);
  const sorted = useMemo(
    () => [...ids].sort((a, b) => (lookup(a, "Item")?.name ?? a).localeCompare(lookup(b, "Item")?.name ?? b)),
    [ids, lookup],
  );
  return (
    <section className="planner-list">
      <h3>
        {title} <span className="planner-hint">{ids.length}</span>
      </h3>
      <p className="sim-hint">{hint}</p>
      <ItemPicker key={adding} onChange={(id) => (ids.includes(id) ? undefined : onChange([...ids, id]), setAdding((n) => n + 1))} />
      <div className="planner-list-items">
        {sorted.map((id) => {
          const it = lookup(id, "Item");
          return (
            <span key={id} className="planner-list-item">
              <ItemIcon icon={it?.icon} name={it?.name ?? id} size={16} />
              {it?.name ?? id}
              <button type="button" className="btn btn--ghost btn--small" title="Remove from the list" onClick={() => onChange(ids.filter((x) => x !== id))}>
                ✕
              </button>
            </span>
          );
        })}
      </div>
    </section>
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
        <footer className="update-modal-actions">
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

/**
 * How the step gets its item: the fastest by default, or your choice of any calculator row or enemy that gives it, or
 * "outside the plan" (shopping list). Saved on the goal, for this item wherever the goal needs it.
 */
function SourcePicker({ step }: { step: PlanStep }) {
  const { goals } = usePlan();
  const goal = goals.find((g) => g.id === step.goalId);
  const itemId = step.item!.id;
  const chosen = goal?.sources?.[itemId];
  const set = (key: string) => {
    if (!goal) return;
    const next = { ...(goal.sources ?? {}) };
    if (key) next[itemId] = key;
    else delete next[itemId];
    updateGoal(goal.id, { sources: Object.keys(next).length ? next : undefined });
  };
  const rate = (v: number) => (v >= 10 ? n(v) : v.toFixed(2));
  const kind = (o: PlanSource) => o.kind ?? (o.key.startsWith("enemy:") ? "enemy" : "row");
  const prefix = (o: PlanSource) => (o.skill ? `${o.skill.name}: ` : kind(o) === "enemy" ? "Fight: " : "");
  // Shop, openables and upgrades take no time of their own: their cost is their inputs' time.
  const takes = (o: PlanSource) =>
    o.takes?.length && kind(o) !== "open" ? ` (${o.takes.map((q) => `${formatNumber(Math.round(q.quantity * 100) / 100)} ${q.item.name}`).join(" + ")} each)` : "";
  const what = (o: PlanSource) => {
    const k = kind(o);
    if (!o.available) return o.note ?? (o.perHour > 0 || o.skill || k !== "enemy" ? "locked" : "your gear kills none");
    const per = o.hoursPerUnit !== undefined && o.hoursPerUnit !== null ? ` · ${formatHours(o.hoursPerUnit)} per item with inputs` : "";
    const base = k === "row" || k === "enemy" ? `${rate(o.perHour)}/h` : "instant";
    return base + per + (o.note ? ` · ${o.note}` : "");
  };
  return (
    <div className="planner-line" data-help="planner.source">
      <span className="planner-line-k">Via</span>
      <select className="select planner-source" value={chosen ?? ""} onChange={(e) => set(e.target.value)} disabled={!goal}>
        <option value="">Fastest{step.source && !chosen ? ` (${sourceName(step)})` : ""}</option>
        {step.sources.map((o) => (
          <option key={o.key} value={o.key} disabled={!o.available && o.key !== chosen}>
            {prefix(o)}
            {o.name}
            {takes(o)} — {what(o)}
          </option>
        ))}
        <option value="buy">Outside the plan (buy / by hand)</option>
      </select>
    </div>
  );
}

function sourceName(step: PlanStep): string {
  if (step.source === "buy") return "outside the plan";
  return step.sources.find((o) => o.key === step.source)?.name ?? "";
}

/** An item step's enemy: the fight (kills, gear) or, when it doesn't fight, who drops the item; best-loadout toggles. */
function FightView({ step }: { step: PlanStep }) {
  const { goals, alwaysBestLoadout } = usePlan();
  const best = bestLoadoutEnemies(goals);
  const toggle = (enemyId: string) =>
    alwaysBestLoadout ? null : (
      <button
        type="button"
        className="btn btn--ghost btn--small"
        data-help="planner.bestLoadout"
        onClick={() => setBestLoadout(step.goalId, enemyId, !best.has(enemyId))}
      >
        {best.has(enemyId) ? "Use current gear" : "Find best loadout"}
      </button>
    );
  if (step.enemy)
    return (
      <div className="planner-combat" data-help="planner.fight">
        <div className="planner-line">
          <span className="planner-line-k">Fight</span>
          <ObjectRefChip objectRef={step.enemy} />
          <span>{n(step.kills)} kills</span>
          <span className="planner-hint">
            {step.hours > 0 ? `${n(step.kills / step.hours)} kills/h · ` : ""}
            {step.loadout ? `best loadout you own · ${step.loadout.stance.name}${step.loadout.spell ? ` · ${step.loadout.spell.name}` : ""}` : "current gear"}
          </span>
          {toggle(step.enemy.id)}
        </div>
        {step.loadout ? <CandidateGear c={step.loadout} /> : null}
      </div>
    );
  // Not fighting: the droppers are named only when no source gets the item (the Via list has them otherwise).
  if (!step.droppedBy?.length || step.source) return null;
  return (
    <>
      {step.droppedBy.map((e) => {
        const option = step.sources?.find((o) => o.key === `enemy:${e.id}`);
        const searched = alwaysBestLoadout || best.has(e.id);
        const why = option?.available
          ? `drops ${option.perHour >= 10 ? n(option.perHour) : option.perHour.toFixed(2)}/h`
          : searched
            ? "even the best loadout you own can't kill it"
            : "you can't kill it with your current loadout";
        return (
          <div key={e.id} className={option?.available ? "planner-line" : "planner-line planner-line--missing"} data-help="planner.droppedBy">
            <span className="planner-line-k">Fight</span>
            <ObjectRefChip objectRef={e} />
            <span className="planner-hint">{why}</span>
            {toggle(e.id)}
          </div>
        );
      })}
    </>
  );
}

/**
 * A step's calculator setup (hunting: trap per trap type, trapless, bait), saved on the goal for every step of that
 * skill in it; defaults as in the calculator (best trap in bank, traps, no bait).
 */
function SetupView({ step, skill }: { step: PlanStep; skill: string }) {
  const { goals } = usePlan();
  const goal = goals.find((g) => g.id === step.goalId);
  const chosen = goal?.options?.[skill] ?? {};
  const set = (key: string, value: string | undefined) => {
    if (!goal) return;
    const mine = { ...chosen };
    if (value) mine[key] = value;
    else delete mine[key];
    const all = { ...(goal.options ?? {}) };
    if (Object.keys(mine).length) all[skill] = mine;
    else delete all[skill];
    updateGoal(goal.id, { options: Object.keys(all).length ? all : undefined });
  };
  return (
    <div className="planner-line planner-setup" data-help="planner.setup">
      <span className="planner-line-k">Setup</span>
      {step.options!.map((o) =>
        o.toggle ? (
          <label key={o.key} className="toggle" title={o.hint}>
            <input type="checkbox" checked={chosen[o.key] === "on"} disabled={!goal} onChange={(e) => set(o.key, e.target.checked ? "on" : undefined)} />
            {o.label}
          </label>
        ) : (
          <span key={o.key} className="planner-setup-pick">
            <span className="planner-hint">{o.label}</span>
            <IconPicker
              value={chosen[o.key]}
              options={o.choices.map(itemChoice)}
              noneLabel={o.noneLabel ?? "None"}
              disabled={!goal}
              onChange={(id) => set(o.key, id)}
            />
          </span>
        ),
      )}
    </div>
  );
}

/** Where a combat goal trains: the enemy (Ctrl+click: Enemies), area, XP and kill rates, and the loadout. */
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

// ---- add a goal from scratch ------------------------------------------------------------------------------------

function AddGoalMenu({ skills }: { skills: CalcSkill[] }) {
  const add = (kind: PlanGoal["kind"]) => {
    const first = skills[0];
    const goal: PlanGoal =
      kind === "level"
        ? { id: newGoalId(), kind, skill: first?.key, target: Math.min(120, (first?.level ?? 1) + 1), method: "selfsufficient" }
        : kind === "action"
          ? { id: newGoalId(), kind, skill: first?.key, count: 100 }
          : kind === "item"
            ? { id: newGoalId(), kind, quantity: 1, useBank: true }
            : kind === "combat"
              ? { id: newGoalId(), kind, skills: ["MelvorBase:Attack"], target: 50 }
              : kind === "technique"
                ? { id: newGoalId(), kind, target: 10, useBank: true }
                : { id: newGoalId(), kind, text: "" };
    addGoals([goal]);
  };
  return (
    <select
      className="planner-add"
      data-help="planner.add"
      value=""
      onChange={(e) => {
        if (e.target.value) add(e.target.value as PlanGoal["kind"]);
      }}
    >
      <option value="">+ Add goal…</option>
      <option value="level">Reach a skill level</option>
      <option value="action">Do an action N times</option>
      <option value="item">Get an item</option>
      <option value="combat">Train combat skills</option>
      <option value="technique">Agility technique level</option>
      <option value="note">Checklist line</option>
    </select>
  );
}
