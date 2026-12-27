// SPDX-License-Identifier: MIT
import { useState } from "react";
import type { WorldPlanRequest } from "../api/types";
import { ItemList } from "../components/PlannerItemPicker";
import { useGameData } from "../data/GameDataContext";
import { defaultLists, loadLists, updateLists, type PlanItemLists } from "../data/planLists";

type Stock = Record<string, number>;

export function ItemLists({ lists, onChange, free, keep, onKeep }: {
  keep: Stock;
  onKeep: (stock: Stock) => void;
  lists: PlanItemLists;
  onChange: (lists: PlanItemLists) => void;
  free: boolean;
}) {
  const [open, setOpen] = useState(false);
  const [copying, setCopying] = useState(false);
  const [error, setError] = useState(false);
  const copy = async () => {
    setCopying(true);
    setError(false);
    try {
      onChange(loadLists() ?? await defaultLists());
    } catch {
      setError(true);
    } finally {
      setCopying(false);
    }
  };
  const { whitelist, blacklist } = lists;
  const kept = Object.keys(keep);
  return (
    <details className="next-item-lists" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary data-help="next.lists">
        Item lists{(whitelist.length > 0 || blacklist.length > 0) &&
          ` · ${free ? "all inputs free" : whitelist.length + " free"} · ${blacklist.length} excluded`}
        {kept.length > 0 && ` · ${kept.length} to keep`}
      </summary>
      {open && <>
        <fieldset className="planner-lists-body" disabled={copying}>
          <div data-help="next.whitelist">
            <ItemList title="Free inputs"
              hint={free ? "All inputs are free. Turn that setting off to use only these items for free." :
                "Use these supplies without gathering them or spending bank stock."}
              ids={whitelist} onChange={(ids) => onChange(updateLists(lists, { whitelist: ids }))} />
          </div>
          <div data-help="next.blacklist">
            <ItemList title="Excluded items" hint="Skip actions that use these items or make them as their main product."
              ids={blacklist} onChange={(ids) => onChange(updateLists(lists, { blacklist: ids }))} />
          </div>
          <div data-help="next.keep">
            <ItemList title="Keep in bank" hint="Set aside up to this many of each item you already have."
              ids={kept} onChange={(ids) => onKeep(Object.fromEntries(ids.map((id) => [id, keep[id] ?? 1])))}
              renderAmount={(id, name) => (
                <input type="number" min={1} max={2147483647} step={1} required data-help="next.keepAmount"
                  aria-label={`Amount of ${name} to keep`} value={keep[id] || ""}
                  onChange={(e) => onKeep({ ...keep, [id]: Number(e.target.value) })} />
              )} />
          </div>
        </fieldset>
        <div className="next-ask-row">
          <button type="button" className="btn btn--ghost btn--small" data-help="next.copyLists"
            disabled={copying} onClick={() => void copy()}>Copy Planner lists</button>
          <button type="button" className="btn btn--ghost btn--small" data-help="next.clearLists"
            disabled={copying || (!whitelist.length && !blacklist.length && !kept.length)}
            onClick={() => { onChange({ whitelist: [], blacklist: [] }); onKeep({}); }}>Clear lists</button>
          <span className="planner-hint">{error ? "Couldn’t load the Planner lists. Try again." : "These edits only affect this question."}</span>
        </div>
      </>}
    </details>
  );
}

export function AppliedLists({ request }: { request: WorldPlanRequest }) {
  const { lookup } = useGameData();
  const names = (ids: string[]) => ids.map((id) => lookup(id, "Item")?.name ?? id).sort().join(", ");
  if (!request.whitelist?.length && !request.blacklist?.length) return null;
  return (
    <div className="planner-hint next-applied-lists" data-help="next.lists">
      {!!request.whitelist?.length && !request.freeInputs && <div>Free inputs · {names(request.whitelist)}</div>}
      {!!request.blacklist?.length && <div>Excluded items · {names(request.blacklist)}</div>}
    </div>
  );
}

export function ReservedStock({ stock, request }: { stock?: Stock; request?: WorldPlanRequest }) {
  const { lookup } = useGameData();
  const ids = Object.keys(stock ?? {});
  const requested = Object.keys(request?.keep ?? {});
  if (!ids.length && !requested.length && !request?.protectLocked) return null;
  const name = (id: string) => lookup(id, "Item")?.name ?? id;
  const rows = [...new Set([...ids, ...requested])].sort((a, b) => name(a).localeCompare(name(b)));
  return (
    <details className="next-reserves planner-hint" data-help="next.reserved">
      <summary>Set aside in the bank · {ids.length} {ids.length === 1 ? "item" : "items"}
        {request?.protectLocked && " · locked stock protected"}
      </summary>
      {!rows.length ? "No locked stock in this save." :
        <ul>{rows.map((id) => {
          const held = stock?.[id] ?? 0;
          const wanted = request?.keep?.[id];
          return <li key={id}>{name(id)} × {held.toLocaleString()}
            {wanted != null && wanted !== held && ` (requested ${wanted.toLocaleString()})`}</li>;
        })}</ul>}
    </details>
  );
}
