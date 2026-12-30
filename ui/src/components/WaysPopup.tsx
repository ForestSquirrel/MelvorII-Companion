// SPDX-License-Identifier: MIT
import { useEffect, useMemo, useState } from "react";
import type { IndexEdge } from "../api/types";
import { useItemDetail } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { EdgeRow } from "./EdgeRow";
import { ItemIcon } from "./ItemIcon";

interface WaysPopupProps {
  itemId: string;
  /** Group (skill / Bank / Shop) tab to open first, by display name. */
  initialGroup?: string;
  /** Guide only. Notes for quest rewards that cannot supply the selected task. */
  questRewards?: ReadonlyMap<string, string>;
  onClose: () => void;
}

/** All ways to get an item, one tab per skill/place. The guide starts with all groups together. */
export function WaysPopup({ itemId, initialGroup, questRewards, onClose }: WaysPopupProps) {
  const nav = useNavigation();
  const inGuide = questRewards !== undefined;
  const { detail, error } = useItemDetail(itemId);
  const tabs = useMemo(() => {
    const byGroup = new Map<string, { icon?: string; edges: IndexEdge[] }>();
    for (const e of detail?.sources ?? []) {
      const name = e.skill?.name ?? "Other";
      const g = byGroup.get(name) ?? { icon: e.skill?.icon, edges: [] };
      g.edges.push(e);
      byGroup.set(name, g);
    }
    const groups = [...byGroup.entries()];
    if (inGuide && detail && groups.length > 1) groups.unshift(["All", { edges: detail.sources }]);
    return groups;
  }, [detail, inGuide]);
  const [tab, setTab] = useState<string | undefined>(initialGroup);
  const active = tabs.find(([name]) => name === tab) ?? tabs[0];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal" role="dialog" aria-modal="true" aria-labelledby="ways-heading" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          {detail ? <ItemIcon icon={detail.icon} name={detail.name} size={28} /> : null}
          <h2 className="panel-title" id="ways-heading">All ways to get {detail?.name ?? "…"}</h2>
          {inGuide && <button type="button" className="btn btn--ghost" data-help="quests.itemDetail"
            onClick={() => nav.openItem(itemId)}>Item details ↗</button>}
          <button type="button" autoFocus={inGuide} className="btn btn--ghost modal-close" onClick={onClose} aria-label="Close">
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
          {detail && detail.sources.length === 0 && <p className="empty-inline">No known sources for this item.</p>}
          {active?.[1].edges.map((e, i) => {
            const note = e.source.type === "Quest" && questRewards?.get(e.source.id);
            const edge = note ? { ...e, unavailable: note,
              requirement: [e.requirement, note].filter(Boolean).join(" · ") } : e;
            return <EdgeRow key={`${e.source.type}:${e.source.id}:${i}`} edge={edge} />;
          })}
        </div>
      </div>
    </div>
  );
}
