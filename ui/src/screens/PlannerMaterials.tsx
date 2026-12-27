// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import type { PlanQuantity } from "../api/types";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { formatLevelRange } from "../lib/format";
import { materialsOf, shoppingOf, xpOf, type PlannerRoute, type RoutePart } from "./plannerRoute";
import { count, materialCount, planHours } from "./plannerLogic";
import { ShoppingList } from "./NextStepsSources";

export interface RouteTools {
  onOpenCalc: (skill: string, row: string) => void;
  openPart: (part: RoutePart) => void;
  prepare: (items: PlanQuantity[]) => void;
  saveReadAt?: string;
}

export function GoalLinks({ route, numbers, openPart }: {
  route: PlannerRoute; numbers: Iterable<number>; openPart: RouteTools["openPart"];
}) {
  return <span className="wm-links">{[...numbers].map(n => {
    const p = route.parts[route.shared + n - 1];
    return p && <button type="button" className="planner-link" data-help="planner.link" key={p.index}
      title={p.title} onClick={() => openPart(p)}>Goal {n}</button>;
  })}</span>;
}

export function Experience({ parts }: { parts: RoutePart[] }) {
  const earned = xpOf(parts);
  if (!earned.length) return null;
  return <section className="planner-card" data-help="planner.earned">
    <div className="planner-card-head"><h3>Experience</h3></div>
    <div className="wm-gains">
      {earned.map(x => <div key={x.skill.id}>
        <ObjectRefChip objectRef={x.skill} />
        <span className="planner-hint">{formatLevelRange(x.fromLevel, x.toLevel)}</span>
        <span className="planner-pos">+{count(x.xpGained)} XP</span>
      </div>)}
    </div>
  </section>;
}

export function Materials({ route, parts, openPart }: {
  route: PlannerRoute; parts: RoutePart[]; openPart: RouteTools["openPart"];
}) {
  const rows = useMemo(() => materialsOf(route, parts), [route, parts]);
  const shopping = shoppingOf(parts);
  const shared = rows.filter(r => r.owners.size > 1);
  const [filter, setFilter] = useState<"all" | "shared" | "spent">("all");
  const [search, setSearch] = useState("");
  const shown = rows.filter(r => (filter === "all" || (filter === "shared" ? r.owners.size > 1 : r.ready > 0 || r.outside > 0)) &&
    r.item.name.toLowerCase().includes(search.trim().toLowerCase()));
  const reserved = route.remaining ? route.track?.reservedBank : route.result.reservedBank;
  const multiple = route.parts.length - route.shared > 1;
  const missingLedger = parts.some(p => p.rows.length && !p.ledger && p.rows.some(s => s.kind === "run"));
  const unavailable = [...new Map(parts.flatMap(p => p.ledger?.unavailable ?? []).map(x => [x.id, x])).values()];
  return <div className="wm-stack">
    <section className="planner-card" data-help="planner.ledger">
      <div className="planner-card-head">
        <h3>Materials <span className="planner-hint">· {rows.length}</span></h3>
        <div className="planner-header-actions">
          <input type="search" className="input wm-search" aria-label="Filter materials" placeholder="Find an item" value={search}
            onChange={e => setSearch(e.target.value)} />
          <span className="segmented">
            {(["all", "spent", "shared"] as const).map(f => f === "shared" && !multiple ? null :
              <button type="button" key={f} aria-pressed={filter === f} className={`segmented-btn${filter === f ? " segmented-btn--active" : ""}`}
                onClick={() => setFilter(f)}>{f === "shared" ? `Shared (${shared.length})` : f === "all" ? "All" : "Inputs"}</button>)}
          </span>
        </div>
      </div>
      <p className="planner-hint">Have ready includes supplies made along the way. Preserved items carry over between steps.
        ≈ marks expected amounts. Stock targets count protected copies.
        {route.result.confidence?.forked || route.result.lootForecast ? " Quantities follow one possible outcome." : ""}
        {parts.some(p => p.quote.production?.fromScratch || p.quote.levelChoice?.fromScratch) &&
          (parts.length === 1 ? " Stock set aside for this target is excluded." : " Totals include stock returned after a target planned from scratch.")}</p>
      {missingLedger && <p className="planner-hint">This estimate lacks full material and XP totals. Run from the current save to calculate them.</p>}
      {unavailable.length > 0 && <p className="next-out">Missing ingredients · {unavailable.map(x => x.name).join(", ")}</p>}
      {shown.length ? <div className="wm-table-scroll"><table className="planner-table wm-materials">
        <thead><tr><th>Item</th><th className="num">Start</th><th className="num">Have ready</th><th className="num">Made / found</th>
          <th className="num">Shopping</th><th className="num">Change</th><th className="num">End</th>{multiple && <th>Needed by</th>}</tr></thead>
        <tbody>{shown.map(m => {
          const keep = reserved?.[m.item.id] ?? 0;
          const sign = Math.abs(m.change) < 1e-8 ? 0 : Math.sign(m.change);
          return <tr key={m.item.id}>
            <td><ObjectRefChip objectRef={m.item} />
              {m.target > 0 && <small>Target {count(m.target)}{m.shortage > 0 && " · Need " + count(m.shortage) + " more at start"}</small>}
              {keep > 0 && <small>{count(keep)} protected</small>}
              {m.free && m.used > 0 && <small>Free input</small>}</td>
            <td className="num">{materialCount(m.start)}</td>
            <td className="num">{m.ready ? count(m.ready) : "—"}</td>
            <td className="num">{m.made ? materialCount(m.made) : "—"}</td>
            <td className="num">{m.outside ? materialCount(m.outside) : "—"}</td>
            <td className={`num ${sign > 0 ? "planner-pos" : sign < 0 ? "planner-neg" : ""}`}>
              {sign ? materialCount(m.change, true) : "—"}</td>
            <td className="num">{materialCount(Math.max(0, m.start + m.change))}</td>
            {multiple && <td><GoalLinks route={route} numbers={m.owners} openPart={openPart} /></td>}
          </tr>;
        })}</tbody>
      </table></div> : !missingLedger && <p className="empty-inline">{rows.length ? "No matching materials." : "No material changes in this part of the plan."}</p>}
    </section>
    <ShoppingList lines={shopping} duration={planHours} />
    <Experience parts={parts} />
  </div>;
}
