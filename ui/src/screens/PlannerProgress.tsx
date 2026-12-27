// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import type { WorldTrack } from "../api/types";
import { Select } from "../components/Select";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { type RouteTools } from "./PlannerMaterials";
import { count, materialCount, planHours } from "./plannerLogic";
import { materialsOf, type PlannerRoute } from "./plannerRoute";

export function WelcomeBack({ recap }: { recap: NonNullable<WorldTrack["recap"]> }) {
  const { changes, offlineHours, at } = recap;
  const [closed, setClosed] = useState(() => {
    try { return localStorage.getItem("planner.recapClosed") === at; } catch { return false; }
  });
  const earned = [...changes.skills, ...changes.techniques];
  const items = [...changes.materials].sort((a, b) => b.change - a.change);
  const summary = [...earned.map(x => x.skill.name + (x.toLevel > x.fromLevel
    ? " " + x.fromLevel + " → " + x.toLevel : " +" + count(x.xpGained) + " XP")),
    ...items.map(m => (m.change > 0 ? "+" : "−") + count(Math.abs(m.change)) + " " + m.item.name)];
  const lines = (values: string[]) => values.map((value, i) => <span key={i}>{value}</span>);
  if (closed) return null;
  return <section className="planner-card journey-return" data-help="planner.recap">
    <div className="planner-card-head">
      <h3>Welcome back · {planHours(changes.hours)} between saves</h3>
      <button type="button" className="btn btn--ghost btn--small" data-help="planner.recapDismiss" onClick={() => {
        setClosed(true);
        try { localStorage.setItem("planner.recapClosed", at); } catch { /* session only */ }
      }}>Dismiss</button>
    </div>
    <div className="planner-hint">{new Date(at).toLocaleString()}{offlineHours > 0 && " · " + planHours(offlineHours) + " trained offline"}</div>
    <div className="journey-gains">{lines(summary.slice(0, 5))}</div>
    {summary.length > 5 && <details><summary data-help="planner.recap">Show {summary.length - 5} more changes</summary>
      <div className="journey-gains">{lines(summary.slice(5))}</div></details>}
  </section>;
}

export function SharedSupplies({ route, openPart }: { route: PlannerRoute; openPart: RouteTools["openPart"] }) {
  const materials = useMemo(() => materialsOf(route, route.parts).filter(m => m.owners.size > 1), [route]);
  const [picked, setPicked] = useState("");
  const item = materials.find(m => m.item.id === picked) ?? materials[0];
  if (!item) return null;
  return <section className="planner-card" data-help="planner.sharedPrep">
    <div className="planner-card-head"><h3>Shared supplies</h3><span className="planner-hint">{materials.length} items</span></div>
    <div className="journey-gains">{materials.slice(0, 6).map(m => <button key={m.item.id} type="button" className="btn btn--small"
      data-help="planner.sharedFlow" aria-pressed={m === item} onClick={() => setPicked(m.item.id)}>{m.item.name}</button>)}</div>
    {materials.length > 6 && <Select aria-label="All shared supplies" data-help="planner.sharedFlow"
      value={item.item.id} onChange={setPicked}>
      {materials.map(m => <option value={m.item.id} key={m.item.id}>{m.item.name}</option>)}
    </Select>}
    <div className="wm-links"><ObjectRefChip objectRef={item.item} /> {materialCount(item.start)} at start</div>
    <ol className="journey-flow">{route.parts.map(p => {
      const m = materialsOf(route, [p]).find(line => line.item.id === item.item.id);
      if (!m || (!m.made && !m.ready && !m.outside)) return null;
      return <li key={p.index} className={p.current ? "is-past" : ""}>
        <button type="button" className="planner-link" data-help="planner.link" onClick={() => openPart(p)}>
          {p.number ? p.number + " · " : "Shared · "}{p.title}</button>
        <small>{[m.ready && "Have ready " + count(m.ready), m.made && materialCount(m.made) + " made or found",
          m.outside && count(m.outside) + " from shopping"].filter(Boolean).join(" · ")}</small>
      </li>;
    })}</ol>
    {route.remaining && <div className="planner-hint">Later supplies use the original estimates.</div>}
  </section>;
}
