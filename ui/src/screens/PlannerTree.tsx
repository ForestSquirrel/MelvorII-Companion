// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import type { ObjectRef } from "../api/types";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { plannerLayout, setPlannerLayout } from "../data/plannerLayout";
import { PlannerSidebar } from "./PlannerSidebar";
import { GoalLinks, type RouteTools } from "./PlannerMaterials";
import { materialCount as count, planHours as duration } from "./plannerLogic";
import { ItemSource, PlannerSprite, WorkDetails } from "./PlannerWork";
import { activity, materialsOf, stepProduct, type PlannerRoute, type RoutePart } from "./plannerRoute";
import { supplyTree, type Allocation } from "./plannerSupply";

interface Branch {
  id: string;
  title: string;
  sub: string;
  children: Branch[];
  row?: number;
  item?: ObjectRef;
  bill?: Allocation;
}

function allocationText(a: Allocation) {
  const sources = [
    a.protected && count(a.protected) + " protected, counts toward target",
    a.bank && count(a.bank) + " from stock",
    a.free && count(a.free) + " free",
    a.lots.length && count(a.lots.reduce((sum, lot) => sum + lot.quantity, 0)) + " from steps",
    a.other && count(a.other) + " from other activity or outstanding",
  ];
  return sources.filter(Boolean).join(" · ");
}

function branches(part: RoutePart, req: PlannerRoute["request"]) {
  const tree = supplyTree(part, req);
  const expanded = new Set<number>();
  const all = new Map<string, Branch>();
  const save = (b: Branch) => { all.set(b.id, b); return b; };
  function allocation(bill: Allocation, id: string): Branch {
    return save({ id, title: count(bill.quantity) + " × " + bill.item.name, sub: allocationText(bill),
      item: bill.item, bill, children: bill.lots.map((lot, i) => step(lot.row, id + "-" + i, lot.quantity)) });
  }
  function step(row: number, ref: string, quantity?: number): Branch {
    const s = part.rows[row];
    const repeat = expanded.has(row);
    expanded.add(row);
    const sub = [quantity != null && count(quantity) + " supplied", repeat ? "Same batch" : duration(s.to - s.from),
      s.outside && "Shopping list", s.work?.forUpgrade && "For an upgrade"].filter(Boolean).join(" · ");
    return save({ id: repeat ? "ref-" + ref : "s" + row, title: "Step " + (row + 1) + " · " + activity(s), sub, row,
      item: stepProduct(s), children: repeat ? [] : tree.costs[row].map((bill, i) => allocation(bill, row + "-" + i)) });
  }
  const children: Branch[] = [];
  if (tree.target) children.push(allocation(tree.target, "target"));
  tree.roots.forEach(i => children.push(step(i, String(i))));
  const root = save({ id: "root", title: part.title,
    sub: duration(part.hours) + " · " + part.rows.length + (part.rows.length === 1 ? " step" : " steps"),
    children, item: tree.target?.item });
  return { all, root };
}

export function GoalTree({ route, part, onOpenCalc, openPart, saveReadAt }: RouteTools & { route: PlannerRoute; part: RoutePart }) {
  const { root, all } = useMemo(() => branches(part, route.request), [part, route.request]);
  const [picked, setPicked] = useState("root");
  const [folded, setFolded] = useState(new Set<string>());
  const selected = all.get(picked) ?? root;
  const row = selected.row == null ? undefined : part.rows[selected.row];
  const item = selected.item;
  const materials = useMemo(() => materialsOf(route, [part]), [route, part]);
  const m = materials.find(m => m.item.id === item?.id);
  const shared = route.parts.filter(p => p.quote.sharedFor?.includes(part.number!) &&
    item && p.ledger?.materials.some(x => x.item.id === item.id && x.change > 0));
  const select = (b: Branch) => {
    setPicked(b.id);
    if (!plannerLayout().side) setPlannerLayout({ side: true });
    requestAnimationFrame(() => document.getElementById("wm-inspect-" + part.index)?.scrollIntoView({ block: "nearest" }));
  };
  function node(b: Branch) {
    const open = !folded.has(b.id);
    return <li key={b.id}>
      <div className={"planner-tree-node" + (selected === b ? " is-selected" : "")}>
        {b.children.length > 0 ? <button className="planner-tree-chev" type="button" aria-expanded={open}
          title={open ? "Collapse" : "Expand"} aria-label={(open ? "Collapse " : "Expand ") + b.title}
          onClick={() => {
            const next = new Set(folded);
            if (open) next.add(b.id); else next.delete(b.id);
            setFolded(next);
          }}>{open ? "▾" : "▸"}</button> : <span className="planner-tree-chev">·</span>}
        <button type="button" className="wm-node" onClick={() => select(b)} aria-pressed={selected === b}>
          <PlannerSprite part={part} step={b.row == null ? undefined : part.rows[b.row]} item={b.item} />
          <span className="planner-tree-text">
            <span className="planner-tree-title">{b.title}</span>
            <span className="planner-tree-sub" title={b.sub}>{b.sub}</span>
          </span>
        </button>
      </div>
      {open && b.children.length > 0 && <ul className="planner-tree-children">{b.children.map(node)}</ul>}
    </li>;
  }
  return <div className="planner-tree-wrap" data-help="planner.tree">
    <div className="planner-tree-col">
      <div className="wm-tools">
        <span className="planner-hint">Select a step for details or a material to change its source.</span>
        <div className="planner-tree-tools">
          <button type="button" className="planner-link" onClick={() => setFolded(new Set())}>Expand all</button>
          <button type="button" className="planner-link" onClick={() => setFolded(new Set([...all.keys()].filter(k => k !== "root")))}>Fold inputs</button>
        </div>
      </div>
      <ul className="planner-tree">{node(root)}</ul>
    </div>
    <PlannerSidebar label="Details">
      <div className="planner-tree-detail planner-card wm-stack" id={"wm-inspect-" + part.index}>
        <h3 className="planner-detail-title">{selected.title}</h3>
        {item && <ObjectRefChip objectRef={item} />}
        <div className="planner-hint">{selected.sub}</div>
        {item?.type === "Item" && <ItemSource key={JSON.stringify([route.result.trackingId ?? route.result.snapshotTime, item.id])}
          part={part} route={route} item={item.id} saveReadAt={saveReadAt} />}
        {m && <div className="wm-breakdown">
          <span>Starting stock <b>{count(m.start)}</b></span><span>Made / found <b>{count(m.made)}</b></span>
          <span>Shopping <b>{count(m.outside)}</b></span><span>Have ready <b>{count(selected.bill?.quantity ?? m.ready)}</b></span>
          <span>End <b>{count(Math.max(0, m.start + m.change))}</b></span>
        </div>}
        {shared.map(p => <button key={p.index} className="planner-link" type="button" data-help="planner.link" onClick={() => openPart(p)}>
          Includes shared preparation · {p.title}
        </button>)}
        {row && <WorkDetails step={row} part={part} onOpenCalc={onOpenCalc} />}
        {part.quote.sharedFor && <GoalLinks route={route} numbers={part.quote.sharedFor} openPart={openPart} />}
        {selected.bill?.lots.some(l => all.get("s" + l.row)!.children.length) &&
          <span className="planner-hint">Identical stock is assigned oldest first. Repeated step numbers refer to the same batch.</span>}
      </div>
    </PlannerSidebar>
  </div>;
}
