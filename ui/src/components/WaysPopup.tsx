// SPDX-License-Identifier: MIT
import { useEffect, useMemo, useState } from "react";
import type { IndexEdge } from "../api/types";
import { useItemDetail } from "../data/GameDataContext";
import { EdgeRow } from "./EdgeRow";
import { ItemIcon } from "./ItemIcon";

interface WaysPopupProps {
  itemId: string;
  /** Group (skill / Bank / Shop) tab to open first, by display name. */
  initialGroup?: string;
  onClose: () => void;
}

/** All ways to get an item, one tab per skill/place. Opened from a collapsed tree node. */
export function WaysPopup({ itemId, initialGroup, onClose }: WaysPopupProps) {
  const { detail, error } = useItemDetail(itemId);
  const tabs = useMemo(() => {
    const byGroup = new Map<string, { icon?: string; edges: IndexEdge[] }>();
    for (const e of detail?.sources ?? []) {
      const name = e.skill?.name ?? "Other";
      const g = byGroup.get(name) ?? { icon: e.skill?.icon, edges: [] };
      g.edges.push(e);
      byGroup.set(name, g);
    }
    return [...byGroup.entries()];
  }, [detail]);
  const [tab, setTab] = useState<string | undefined>(initialGroup);
  const active = tabs.find(([name]) => name === tab) ?? tabs[0];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal" role="dialog" aria-modal="true" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          {detail ? <ItemIcon icon={detail.icon} name={detail.name} size={28} /> : null}
          <h2 className="panel-title">All ways to get {detail?.name ?? "…"}</h2>
          <button type="button" className="btn btn--ghost modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </header>
        {error ? <p className="empty-inline">{error}</p> : null}
        <div className="tabs" role="tablist">
          {tabs.map(([name, g]) => (
            <button
              key={name}
              type="button"
              role="tab"
              aria-selected={active?.[0] === name}
              className={active?.[0] === name ? "tab tab--active" : "tab"}
              onClick={() => setTab(name)}
            >
              {g.icon ? <ItemIcon icon={g.icon} name={name} size={16} /> : null}
              {name}
              <span className="tab-count">{g.edges.length}</span>
            </button>
          ))}
        </div>
        <div className="modal-body">
          {!detail && !error ? <p className="empty-inline">Loading…</p> : null}
          {active?.[1].edges.map((e, i) => <EdgeRow key={`${e.source.type}:${e.source.id}:${i}`} edge={e} />)}
        </div>
      </div>
    </div>
  );
}
