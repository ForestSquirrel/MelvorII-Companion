import { useMemo, useState } from "react";
import type { WorldTrack } from "../api/types";
import { Select } from "../components/Select";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { GoalLinks, type RouteTools } from "./PlannerMaterials";
import { DropAdvice } from "./NextStepsScreen";
import { count, planHours, units } from "./plannerLogic";
import { activity, materialsOf, timeOf, xpOf, type PlannerRoute, type RoutePart } from "./plannerRoute";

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

function Milestone({ part: p, route, openPart }: { part: RoutePart; route: PlannerRoute; openPart: RouteTools["openPart"] }) {
  const [expanded, setExpanded] = useState<boolean>();
  const open = expanded ?? (p.current || !route.active && p.index === 0 && !p.done);
  const live = p.current && route.remaining;
  const waiting = p.waiting || (live && !p.updated && !p.quote.note);
  const problem = p.waiting || (!p.done && !live && p.quote.outOfReach);
  const gains = !waiting && !p.done ? xpOf([p]) : [];
  const responses = live ? route.track?.responses : p.quote.confidence?.responses;
  const display = p.done ? "Done" : problem ? "Check goal" : p.quote.note ? "Manual" : planHours(p.hours);
  const progress = p.fraction == null ? undefined : Math.floor(p.fraction * 100);
  const rows = p.rows.slice(0, 4);
  return <li className={p.done ? "is-done" : p.current ? "is-current" : ""}>
    <span className="journey-node" aria-hidden="true">{p.done ? "✓" : p.number ?? "◆"}</span>
    <div>
      <button type="button" data-help="planner.milestone" className="journey-line" aria-expanded={open} onClick={() => setExpanded(!open)}>
        {p.quote.skillIcon && <ItemIcon icon={p.quote.skillIcon} size={28} name={p.quote.skillName} />}
        <span className="journey-name"><b>{p.title}</b>
          <small>{p.current ? "Now" : !p.number ? "Shared preparation" : "Goal " + p.number}
            {progress != null && !p.done && " · " + progress + "%"}
            {route.remaining && !p.current && !p.done && " · Original estimate"}</small>
        </span>
        <span className={problem ? "journey-alert" : ""}>{display}</span><span>{open ? "▴" : "▾"}</span>
      </button>
      {p.current && progress != null && <progress className="journey-progress" aria-label="Current goal" max="100" value={progress} />}
      {open && <div className="journey-expanded">
        {problem && <div className="next-out">{problem}</div>}
        {p.quote.sharedFor && <div className="wm-links">Supplies for <GoalLinks route={route} numbers={p.quote.sharedFor} openPart={openPart} /></div>}
        {!p.done && !waiting && <>
          {rows.map((s, i) => <div className="journey-step" key={i}>
            <span>{activity(s)} {units(s) && <small> · {units(s)}</small>}</span>
            <small>{s.to > s.from ? planHours(s.to - s.from) : s.kind === "manual" ? "Manual" : ""}</small>
          </div>)}
          {!!responses?.length && !p.current && <DropAdvice responses={responses} />}
          {gains.length > 0 && <div className="journey-gains">{gains.map(g => <span key={g.skill.id}>
            <ObjectRefChip objectRef={g.skill} /> {g.fromLevel !== g.toLevel ? g.fromLevel + " → " + g.toLevel : "+" + count(g.xpGained) + " XP"}
          </span>)}</div>}
        </>}
        {p.done && route.remaining ? <span className="planner-hint">See Original plan in Plan for the completed steps.</span> :
          <button type="button" className="planner-link" data-help="planner.link" onClick={() => openPart(p)}>
            {p.rows.length > rows.length && !waiting ? "All " + p.rows.length + " steps & supplies" : "View goal details"} →</button>}
      </div>}
    </div>
  </li>;
}

function SharedSupplies({ route, openPart }: { route: PlannerRoute; openPart: RouteTools["openPart"] }) {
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
    <div className="wm-links"><ObjectRefChip objectRef={item.item} /> {count(item.start)} at start</div>
    <ol className="journey-flow">{route.parts.map(p => {
      const m = p.ledger?.materials.find(line => line.item.id === item.item.id);
      if (!m || (!m.made && !m.used && !m.outside)) return null;
      return <li key={p.index} className={p.current ? "is-past" : ""}>
        <button type="button" className="planner-link" data-help="planner.link" onClick={() => openPart(p)}>
          {p.number ? p.number + " · " : "Shared · "}{p.title}</button>
        <small>{[m.used && count(m.used) + " used", m.made && count(m.made) + " made or found",
          m.outside && count(m.outside) + " from shopping"].filter(Boolean).join(" · ")}</small>
      </li>;
    })}</ol>
    {route.remaining && <div className="planner-hint">Later supplies use the original estimates.</div>}
  </section>;
}

export function Journey({ route, openPart, bank, compare }: {
  route: PlannerRoute; openPart: RouteTools["openPart"]; bank: () => void; compare: () => void;
}) {
  const { result, parts, active } = route;
  const total = timeOf(parts);
  const done = parts.filter(p => p.done && p.number).length;
  const merge = result.merge;
  const decisions = result.why;
  const goal = active ?? parts.find(p => !p.done && !p.quote.note);
  const upgrade = goal?.quote.upgrades?.find(u => u.savesHours != null && u.savesHours > 0);
  const odds = goal?.quote.confidence;
  const responses = !route.track?.saves && active?.quote.confidence?.responses;
  return <div className="journey-layout">
    <section className="planner-card" data-help="planner.route">
      <div className="planner-card-head">
        <h3>{done} of {parts.length - route.shared} {parts.length - route.shared === 1 ? "goal" : "goals"} complete</h3>
        <span className="planner-hint">{total == null ? "Partial forecast" : planHours(total) + (route.remaining ? " left" : " estimated")}</span>
      </div>
      {route.remaining && active && active.index < parts.length - 1 &&
        <p className="planner-hint">Only the current goal updates with your save.</p>}
      <ol className="journey-path">{parts.map(p => <Milestone key={p.index} part={p} route={route} openPart={openPart} />)}</ol>
    </section>
    <aside className="wm-stack">
      {responses && responses.length > 0 && <section className="planner-card"><h3>Watch for</h3><DropAdvice responses={responses} /></section>}
      <section className="planner-card">
        <div className="planner-card-head"><h3>{merge || decisions.length || upgrade || result.savedHours > 0 ? "Why this route?" : "Forecast"}</h3></div>
        <div className="planner-hint">Original calculation · {new Date(result.snapshotTime).toLocaleString()}</div>
        {merge && <p>{merge.applied ? "Gather shared supplies once" : "Gather supplies as needed"}
          {merge.originalHours != null && merge.groupedHours != null && " · " + planHours(merge.groupedHours) + " together vs " + planHours(merge.originalHours) + " separately"}
          {merge.reason && " · " + merge.reason}</p>}
        {decisions.slice(0, 3).map((d, i) => <div key={i}>{d.what} {d.savesHours > 0 && <span className="planner-pos">· Saves {planHours(d.savesHours)}</span>}</div>)}
        {upgrade && goal && <div>
          <button type="button" className="planner-link" data-help="planner.advice" onClick={() => openPart(goal)}>{upgrade.name}</button>
          <span className="planner-pos"> · Saves {planHours(upgrade.savesHours)}</span>
          {upgrade.requirements?.map(r => <div key={r.item.id}>{count(r.quantity)} × {r.item.name}</div>)}
        </div>}
        {odds?.forked && <div>{odds.luckLabel} · {planHours(odds.atLuckHours)}<br />Median · {planHours(odds.medianHours)}</div>}
        {!decisions.length && !merge && !upgrade && !odds?.forked && <p>{result.mode === "advance" ? planHours(result.bestHours) + " saved toward reference goals" :
          result.savedHours > 0 ? planHours(result.savedHours) + " saved against the starting route" :
          parts.some(p => p.quote.note) ? "Manual steps wait for confirmation. Their duration is excluded." :
          "Timing assumes you switch activities when prompted."}</p>}
        <div className="planner-header-actions">
          <button className="btn btn--small" data-help="planner.future" type="button" onClick={bank}>Future bank</button>
          <button className="btn btn--small" data-help="planner.compare" type="button" onClick={compare}>What if?</button>
        </div>
      </section>
      <SharedSupplies route={route} openPart={openPart} />
    </aside>
  </div>;
}
