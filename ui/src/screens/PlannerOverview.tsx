import type { CalcSkill, PlanResult } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { addGoalTab, computePlan, newGoalId, selectTab, type PlanTab } from "../data/planStore";
import { formatHours } from "../lib/format";
import { Quantities } from "./PlannerCommon";
import { n, tabName, type TabStats } from "./plannerLogic";
import { GoalDot } from "./PlannerTabs";

/**
 * The Overview tab: every goal together — KPIs, the order and time of each goal, levels gained, the shopping list and
 * what the plan does to the bank, farming and ranching.
 */
export function PlannerOverview({
  tabs,
  stats,
  skills,
  result,
  stale,
}: {
  /** Tabs in the plan (not done), in order. */
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  skills: CalcSkill[];
  result?: PlanResult;
  stale: boolean;
}) {
  const { lookup, version } = useGameData();
  const done = tabs.filter((t) => t.meta.done).length;
  const active = tabs.filter((t) => !t.meta.done);
  const inProgress = active.filter((t) => {
    const f = stats.get(t.id)?.fraction;
    return f !== undefined && f > 0.001 && f < 0.999;
  }).length;
  const total = result?.totalHours ?? 0;
  const levels = (result?.skills ?? []).filter((s) => s.toLevel > s.fromLevel);
  return (
    <div className={`planner-overview${stale ? " is-stale" : ""}`}>
      <div className="planner-pane-head">
        <div>
          <h2 className="planner-pane-title">Overview</h2>
          <p className="screen-subtitle">
            All {active.length} goal{active.length === 1 ? "" : "s"} together: the order they run in, where the time goes and what is left to get.
          </p>
        </div>
        <button type="button" className="btn" data-help="planner.recompute" title="Work the plan out again from your save now" onClick={() => void computePlan(version)}>
          Recompute
        </button>
      </div>

      <div className="planner-kpis" data-help="planner.summary">
        <div className="planner-kpi">
          <span className="planner-kpi-k">Total time</span>
          <span className="planner-kpi-v">{result ? formatHours(total) : "—"}</span>
          <span className="planner-kpi-sub">goals run one after another</span>
        </div>
        <div className="planner-kpi">
          <span className="planner-kpi-k">Goals</span>
          <span className="planner-kpi-v">{active.length}</span>
          <span className="planner-kpi-sub">
            {inProgress} in progress · {done} done
          </span>
        </div>
        <div className="planner-kpi">
          <span className="planner-kpi-k">Levels gained</span>
          <span className="planner-kpi-v">{levels.reduce((a, s) => a + s.toLevel - s.fromLevel, 0)}</span>
          <span className="planner-kpi-sub">
            in {levels.length} skill{levels.length === 1 ? "" : "s"}
          </span>
        </div>
        <div className={`planner-kpi${result?.shopping.length ? " planner-kpi--warn" : ""}`}>
          <span className="planner-kpi-k">To buy</span>
          <span className="planner-kpi-v">{result?.shopping.length ?? 0} items</span>
          <span className="planner-kpi-sub">made by no step</span>
        </div>
      </div>

      {active.length ? (
        <section className="planner-card" data-help="planner.order">
          <div className="planner-card-head">
            <h3>Order &amp; time</h3>
            <span className="planner-hint">each goal starts from the levels and bank the one before leaves</span>
          </div>
          <div className="planner-orderbar">
            {active.map((t) => {
              const h = stats.get(t.id)?.hours ?? 0;
              return (
                <button
                  key={t.id}
                  type="button"
                  className="planner-orderbar-seg"
                  style={{ flexGrow: total > 0 ? Math.max(h / total, 0.012) * 100 : 1, background: t.meta.color }}
                  title={`${tabName(t, skills, lookup)} — ${stats.get(t.id)?.planned ? formatHours(h) : "not planned yet"}`}
                  onClick={() => selectTab(t.id)}
                />
              );
            })}
          </div>
          <div className="planner-orderbar-legend">
            {active.map((t, i) => (
              <button key={t.id} type="button" className="planner-legend-item" onClick={() => selectTab(t.id)}>
                <GoalDot color={t.meta.color} />
                {i + 1}. {tabName(t, skills, lookup)}
                <span className="planner-hint">{stats.get(t.id)?.planned ? formatHours(stats.get(t.id)!.hours) : "—"}</span>
              </button>
            ))}
          </div>
        </section>
      ) : null}

      {result ? <PlanSummary result={result} /> : null}

      {result?.notes.length ? (
        <ul className="planner-notes">
          {result.notes.map((t) => (
            <li key={t}>{t}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

function PlanSummary({ result }: { result: PlanResult }) {
  return (
    <>
      {result.skills.length || result.techniques?.length ? (
        <section className="planner-card" data-help="planner.levels">
          <div className="planner-card-head">
            <h3>Levels gained</h3>
          </div>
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
        </section>
      ) : null}
      {result.shopping.length ? (
        <section className="planner-card" data-help="planner.shopping">
          <div className="planner-card-head">
            <h3>Shopping list</h3>
            <span className="planner-hint">needed by a goal, made by no step</span>
          </div>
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
                      onClick={() => addGoalTab([{ id: newGoalId(), kind: "item", item: l.item.id, quantity: Math.ceil(l.quantity - 1e-9), useBank: true }])}
                    >
                      + Goal
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      ) : null}
      {result.passive?.length ? (
        <section className="planner-card" data-help="planner.passive">
          <div className="planner-card-head">
            <h3>Farming &amp; Ranching — alongside the plan</h3>
          </div>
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
        </section>
      ) : null}
      {result.ranchUpkeep?.length ? (
        <details className="planner-card planner-bank" data-help="planner.upkeep" open>
          <summary>Ranching upkeep over the plan ({formatHours(result.totalHours)}) — not in the steps</summary>
          {result.ranchUpkeep.map((u) => (
            <div key={u.kind} className="planner-line">
              <span className="planner-hint">{u.kind}</span> <Quantities list={u.items} />
            </div>
          ))}
        </details>
      ) : null}
      {result.currencies?.length ? (
        <details className="planner-card planner-bank" data-help="planner.currencies">
          <summary>Spent in the shop (GP taken as free)</summary>
          <Quantities list={result.currencies} />
        </details>
      ) : null}
      {result.free?.length ? (
        <details className="planner-card planner-bank" data-help="planner.free">
          <summary>Free items used (whitelist)</summary>
          <Quantities list={result.free} />
        </details>
      ) : null}
      {result.bankChange.length ? (
        <details className="planner-card planner-bank" data-help="planner.bankChange">
          <summary>
            Bank change after all goals:{" "}
            <span className="planner-pos">+{result.bankChange.filter((q) => q.quantity > 0).length} items</span>,{" "}
            <span className="planner-neg">−{result.bankChange.filter((q) => q.quantity < 0).length} items</span>
          </summary>
          <Quantities list={result.bankChange} signed />
        </details>
      ) : null}
    </>
  );
}
