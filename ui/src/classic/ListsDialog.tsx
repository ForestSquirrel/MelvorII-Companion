// SPDX-License-Identifier: MIT
import { useEffect, useMemo, useRef, useState } from "react";
import { useVirtualizer } from "@tanstack/react-virtual";
import { ItemIcon } from "../components/ItemIcon";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import { formatNumber, formatOwned } from "../lib/format";
import { sourcesOf } from "../lib/itemSources";
import { baseGp, editList, listMatches, type ItemLists, type ListKey } from "./itemLists";
import { defaultLists, setLists, usePlan } from "./planStore";

const tabs = [
  ["sellByDefault", "Sell by default"],
  ["whitelist", "Whitelist"],
  ["blacklist", "Blacklist"],
] as const;

export function ListsDialog({ onClose }: { onClose: () => void }) {
  const { items, loading, error } = useGameData();
  const { sellByDefault, whitelist, blacklist } = usePlan();
  const [draft, setDraft] = useState<ItemLists>({ sellByDefault, whitelist, blacklist });
  const [list, setList] = useState<ListKey>("sellByDefault");
  const [query, setQuery] = useState("");
  const [source, setSource] = useState("");
  const [bankOnly, setBankOnly] = useState(false);
  const [selectedOnly, setSelectedOnly] = useState(false);
  const [resetting, setResetting] = useState(false);
  const [resetError, setResetError] = useState(false);
  const selling = list === "sellByDefault";
  const scroller = useRef<HTMLDivElement>(null);
  const catalog = useMemo(() => items.filter(i => i.type === "Item").sort((a, b) => a.name.localeCompare(b.name)), [items]);
  const sources = useMemo(() => [...new Set(catalog.flatMap(sourcesOf))].sort((a, b) => a.localeCompare(b)), [catalog]);
  const selected = useMemo(() => new Set(draft[list]), [draft, list]);
  const matches = useMemo(() => listMatches(catalog, list, selected, query, source, bankOnly, selectedOnly),
    [catalog, list, selected, query, source, bankOnly, selectedOnly]);
  const count = matches.filter(item => selected.has(item.id)).length;
  const rows = useVirtualizer({
    count: matches.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => 40,
    overscan: 8,
  });
  useEffect(() => {
    scroller.current?.scrollTo(0, 0);
  }, [list, query, source, bankOnly, selectedOnly]);
  useEffect(() => {
    const dismiss = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !e.defaultPrevented && !document.querySelector('.classic-lists [data-open="true"]')) onClose();
    };
    window.addEventListener("keydown", dismiss);
    return () => window.removeEventListener("keydown", dismiss);
  }, [onClose]);

  async function reset() {
    setResetting(true);
    setResetError(false);
    try {
      setDraft(await defaultLists());
    } catch {
      setResetError(true);
    } finally {
      setResetting(false);
    }
  }

  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal classic-lists" role="dialog" aria-modal="true" aria-labelledby="planner-lists-title"
        onMouseDown={e => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="planner-lists-title">Item lists</h2>
          <div className="segmented" role="group" aria-label="Item list" data-help="classic.listTabs">
            {tabs.map(([key, title]) => (
              <button type="button" key={key} aria-pressed={key === list}
                className={key === list ? "segmented-btn segmented-btn--active" : "segmented-btn"}
                onClick={() => setList(key)}>
                {title} <span>({draft[key].length})</span>
              </button>
            ))}
          </div>
        </header>
        <div className="classic-lists-tools">
          {selling ? <p data-help="classic.sellDefault">Sell surplus drops across goals. Change individual sales in Tree.</p>
            : list === "whitelist" ? <p data-help="classic.whitelist">Treat selected items as free and unlimited. Adding an item removes it from the blacklist.</p>
              : <p data-help="classic.blacklist">Skip actions that use or primarily produce these items. Adding an item removes it from the whitelist.</p>}
          <div className="classic-lists-filters">
            <input className="input" autoFocus type="search" aria-label="Search items" placeholder="Search items…" value={query}
              onChange={e => setQuery(e.target.value)} data-help="classic.listSearch" />
            <label>Obtained from
              <Select value={source} onChange={setSource} aria-label="Obtained from" data-help="classic.listSource">
                <option value="">All sources</option>
                {sources.map(s => <option key={s} value={s}>{s}</option>)}
              </Select>
            </label>
            <label data-help="classic.listBank"><input type="checkbox" checked={bankOnly}
              onChange={e => setBankOnly(e.target.checked)} />In bank</label>
            <label data-help="classic.listSelected"><input type="checkbox" checked={selectedOnly}
              onChange={e => setSelectedOnly(e.target.checked)} />Selected only</label>
          </div>
        </div>
        <div className={selling ? "classic-list-grid is-selling" : "classic-list-grid"}>
          <div className="classic-list-head">
            <label data-help="classic.listAll">
              <input type="checkbox" disabled={!matches.length || resetting} checked={count > 0 && count === matches.length}
                ref={el => { if (el) el.indeterminate = count > 0 && count < matches.length; }}
                onChange={e => setDraft(editList(draft, list, matches.map(i => i.id), e.target.checked))} />
              Select all {formatNumber(matches.length)} {matches.length === 1 ? "match" : "matches"}
            </label>
            <span>In bank</span>
            {selling && <span data-help="classic.listPrice">Base GP each</span>}
          </div>
          <div className="classic-list-scroll" ref={scroller}>
            {matches.length === 0 && <p className="sim-hint">{loading ? "Loading items…" : error ?? "No items match these filters."}</p>}
            <div style={{ height: rows.getTotalSize(), position: "relative" }}>
              {rows.getVirtualItems().map(row => {
                const item = matches[row.index];
                return <label className="classic-list-row" key={item.id} data-help="classic.listItem"
                  style={{ height: row.size, transform: `translateY(${row.start}px)` }}>
                  <input type="checkbox" aria-label={item.name} checked={selected.has(item.id)} disabled={resetting}
                    onChange={e => setDraft(editList(draft, list, [item.id], e.target.checked))} />
                  <ItemIcon name={item.name} icon={item.icon} size={24} />
                  <span className="classic-list-name" title={item.name}>{item.name}</span>
                  <span>{formatOwned(item.owned)}</span>
                  {selling && <span>{formatNumber(baseGp(item))}</span>}
                </label>;
              })}
            </div>
          </div>
        </div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" disabled={resetting} data-help="classic.listsReset" onClick={() => void reset()}>Reset to defaults</button>
          {resetError && <span role="alert" className="planner-error">Couldn’t load defaults.</span>}
          <button type="button" className="btn btn--ghost" data-help="classic.listCancel" onClick={onClose}>Cancel</button>
          <button type="button" className="btn btn--primary" disabled={resetting} data-help="classic.listApply"
            onClick={() => { setLists(draft); onClose(); }}>Apply</button>
        </footer>
      </div>
    </div>
  );
}
