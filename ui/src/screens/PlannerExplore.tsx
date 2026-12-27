// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import { ObjectRefChip } from "../components/ObjectRefChip";
import type { RouteTools } from "./PlannerMaterials";
import { count, materialCount, planHours } from "./plannerLogic";
import { forecastAt } from "./plannerForecast";
import { type PlannerRoute } from "./plannerRoute";

export function FutureBank({ route, openPart }: { route: PlannerRoute; openPart: RouteTools["openPart"] }) {
  const { parts, result } = route;
  const [through, setThrough] = useState(parts.length);
  const [item, setItem] = useState("");
  const [filter, setFilter] = useState("");
  const stage = Math.min(through, parts.length);
  const forecast = useMemo(() => forecastAt(parts, stage), [parts, stage]);
  const shown = forecast.items.filter(m => m.item.name.toLowerCase().includes(filter.trim().toLowerCase()));
  const selected = shown.find(m => m.item.id === item) ?? shown[0];
  const label = stage === 0 ? "Start" : "After " + parts[stage - 1].title;
  return <div className="wm-stack">
    <section className="planner-card" data-help="planner.future">
      <div className="planner-card-head"><h3>Future bank</h3><span className="planner-hint">Original simulation · {new Date(result.snapshotTime).toLocaleString()}</span></div>
      <div className="journey-scrub">
        <button type="button" className="btn btn--small" aria-label="Previous checkpoint" data-help="planner.checkpoint"
          disabled={!stage} onClick={() => setThrough(stage - 1)}>←</button>
        <input type="range" min={0} max={parts.length} value={stage} aria-label="Forecast checkpoint" aria-valuetext={label}
          data-help="planner.checkpoint" onChange={e => setThrough(e.target.valueAsNumber)} />
        <button type="button" className="btn btn--small" aria-label="Next checkpoint" data-help="planner.checkpoint"
          disabled={stage === parts.length} onClick={() => setThrough(stage + 1)}>→</button>
      </div>
      <div aria-live="polite" className="planner-card-head"><b>{stage} / {parts.length} · {label}</b>
        <span>{forecast.incomplete ? "Incomplete ledger" : planHours(forecast.hours) + " elapsed"}</span></div>
      <div className="planner-hint">One possible outcome at each goal and shared batch. Balances exclude protected stock and include returned stock. ≈ marks rounded forecasts.</div>
      {forecast.incomplete && <p className="next-out">Some steps have no ledger. Only recorded changes are shown.</p>}
      <div className="journey-gains">{forecast.skills.map(x => <span key={x.skill.id}><ObjectRefChip objectRef={x.skill} />
        {x.fromLevel} → {x.toLevel} · +{count(x.xpGained)} XP</span>)}</div>
    </section>
    {forecast.items.length > 0 ? <div className="journey-layout">
      <section className="planner-card">
        <div className="planner-card-head"><h3>Spendable stock</h3>
          <input type="search" className="input wm-search" data-help="planner.bankSearch" placeholder="Find an item" aria-label="Filter forecast"
            value={filter} onChange={e => setFilter(e.target.value)} /></div>
        <div className="wm-table-scroll"><table className="planner-table wm-materials"><thead><tr>
          <th>Item</th><th className="num">Start</th><th className="num">Change</th><th className="num">Balance</th>
        </tr></thead><tbody>{shown.map(m => <tr key={m.item.id} className={selected === m ? "wm-picked" : ""}>
          <td><button className="planner-link" type="button" data-help="planner.trail" aria-pressed={selected === m}
            onClick={() => setItem(m.item.id)}>{m.item.name}</button></td>
          <td className="num">{materialCount(m.start)}</td><td className="num">{materialCount(m.end - m.start, true)}</td>
          <td className="num">{materialCount(m.end)}</td></tr>)}</tbody></table></div>
        {!shown.length && <span className="planner-hint">No matching items</span>}
      </section>
      {selected && <section className="planner-card" data-help="planner.trail">
        <ObjectRefChip objectRef={selected.item} />
        <div className="planner-hint">Changes along the whole route</div>
        <ol className="journey-flow">{selected.trail.map(({ part, change, used, made, outside }) =>
          <li key={part.index} className={part.index < stage ? "is-past" : ""}>
            <button type="button" className="planner-link" data-help="planner.checkpoint" aria-pressed={part.index + 1 === stage}
              onClick={() => setThrough(part.index + 1)}>{part.index + 1} · {part.title}</button>
            <b>{materialCount(change, true)}</b>
            <small>{[used && "Expected use " + materialCount(used), made && materialCount(made) + " made or found", outside && materialCount(outside) + " from shopping"]
              .filter(Boolean).join(" · ")}</small>
          </li>)}</ol>
        {stage > 0 && <button className="btn btn--small" type="button" data-help="planner.link" onClick={() => openPart(parts[stage - 1])}>Inspect checkpoint →</button>}
      </section>}
    </div> : <p className="planner-hint">No material changes recorded in this example.</p>}
  </div>;
}
