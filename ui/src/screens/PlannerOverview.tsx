// SPDX-License-Identifier: MIT
import { SharedSupplies } from "./PlannerProgress";
import { CombatLoadouts } from "./PlannerLoadouts";
import type { CalcSkill } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { GOAL_COLORS, selectTab, type PlanTab } from "../data/planStore";
import { GoalLinks, Materials, type RouteTools } from "./PlannerMaterials";
import { planHours as duration } from "./plannerLogic";
import { RouteViews } from "./PlannerSteps";
import { GoalDot } from "./PlannerTabs";
import { tabName } from "./plannerLogic";
import { materialsOf, shoppingOf, timeOf, type PlannerRoute } from "./plannerRoute";

export function PlannerOverview({ route, tabs, skills, allSteps, setAllSteps, ...tools }: RouteTools & {
  allSteps: boolean; setAllSteps: (on: boolean) => void; route: PlannerRoute; tabs: PlanTab[]; skills: CalcSkill[];
}) {
  const { lookup } = useGameData();
  const { parts, result, remaining, shared } = route;
  const total = timeOf(parts);
  const completed = tabs.filter(t => t.meta.done);
  const goals = parts.filter(p => p.number != null);
  const steps = parts.reduce((sum, p) => sum + p.rows.length, 0);
  const shopping = shoppingOf(parts);
  const common = materialsOf(route, parts).filter(m => m.owners.size > 1);
  const merge = result.merge;
  return <div className="planner-overview">
    <CombatLoadouts route={route} parts={route.active ? [route.active] : parts.filter(p => !p.done)} />
    <div className="planner-pane-head"><h2 className="planner-pane-title">Overview</h2>
      <button type="button" className="btn btn--small" data-help="planner.allSteps" aria-pressed={allSteps}
        onClick={() => setAllSteps(!allSteps)}>{allSteps ? "Show summary" : "All steps"}</button>
    </div>
    {allSteps ? <RouteViews route={route} parts={parts} view="steps" {...tools} /> : <>
    <div className="planner-kpis" data-help="planner.summary">
      <div className="planner-kpi">
        <span className="planner-kpi-k">{remaining ? "Time left" : "Total time"}</span>
        <span className="planner-kpi-v">{duration(total)}</span>
        <span className="planner-kpi-sub">{total == null ? "Some goals have no estimate" : result.mode === "advance" && !remaining
          ? duration(result.bestHours) + " saved on reference goals" : steps + (steps === 1 ? " step" : " steps") +
            (parts.some(p => p.truncated) ? " shown" : "")}</span>
      </div>
      <div className="planner-kpi">
        <span className="planner-kpi-k">Goals</span>
        <span className="planner-kpi-v">{goals.length}</span>
        <span className="planner-kpi-sub">{goals.filter(p => p.done).length} complete
          {completed.length > 0 && " · " + completed.length + " goals set aside"}</span>
      </div>
      <div className="planner-kpi">
        <span className="planner-kpi-k">Shared materials</span>
        <span className="planner-kpi-v">{common.length}</span>
        <span className="planner-kpi-sub">{shared > 0 ? duration(timeOf(parts.slice(0, shared))) + " of shared preparation"
          : "Needed by multiple goals"}</span>
      </div>
      <div className={"planner-kpi" + (shopping.length ? " planner-kpi--warn" : "")}>
        <span className="planner-kpi-k">Shopping list</span>
        <span className="planner-kpi-v">{shopping.length}</span>
        <span className="planner-kpi-sub">{shopping.length ? "Get separately" : "No outside purchases listed"}</span>
      </div>
    </div>
    <section className="planner-card" data-help="planner.order">
      <div className="planner-card-head"><h3>Order &amp; time</h3>
        <span className="planner-hint">Open a goal for its steps, supplies and alternatives.</span>
      </div>
      {parts.map(p => {
        const tab = tabs.find(t => t.id === p.tabId);
        const color = tab?.meta.color ?? GOAL_COLORS[p.index % GOAL_COLORS.length];
        const title = tab ? tabName(tab, skills, lookup) : p.title;
        return <div className="wm-order" key={p.index}>
          <div className="wm-order-name">
            <GoalDot color={color} />
            <button type="button" className="planner-link" data-help="planner.link" onClick={() => tools.openPart(p)}>
              {p.number ? p.number + ". " : "Shared · "}{title}
            </button>
            {p.quote.sharedFor && <GoalLinks route={route} openPart={tools.openPart} numbers={p.quote.sharedFor} />}
          </div>
          <div className="planner-flat-track" aria-hidden="true"><span style={{ width: (total ? 100 * (p.hours ?? 0) / total : 0) + "%", background: color }} /></div>
          <div className="planner-hint">{p.done ? "Done" : p.current ? "Now" : !p.quote.reached ? "Check goal" : ""}
            {!p.done && p.fraction != null && (p.current || !p.quote.reached ? " · " : "") + Math.floor(p.fraction * 100) + "%"}</div>
          <strong>{p.quote.note ? "Manual" : duration(p.hours)}</strong>
        </div>;
      })}
      {merge && <div className="planner-hint">
        {merge.applied ? "Shared preparation included once" : "Supplies gathered as needed"}
        {merge.originalHours != null && merge.groupedHours != null &&
          " · Original comparison " + duration(merge.originalHours) + " separate, " + duration(merge.groupedHours) + " shared"}
        {merge.reason && " · " + merge.reason}
      </div>}
      {completed.length > 0 && <div className="wm-links">Set aside
        {completed.map(t => <button key={t.id} type="button" className="planner-link" data-help="planner.link"
          onClick={() => selectTab(t.id)}>{tabName(t, skills, lookup)}</button>)}
      </div>}
    </section>
    {parts.slice(0, shared).map(p => <details className="wm-advice" key={p.index} id={"wm-shared-" + p.index}>
      <summary data-help="planner.sharedPrep">Shared preparation · {p.title} · {duration(p.hours)}</summary>
      <RouteViews route={route} parts={[p]} view="steps" {...tools} />
    </details>)}
    {common.length > 0 && <SharedSupplies route={route} openPart={tools.openPart} />}
    <Materials route={route} parts={parts} openPart={tools.openPart} />
    </>}
  </div>;
}
