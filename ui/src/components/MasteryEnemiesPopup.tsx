// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { MasteryTask } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { ItemIcon } from "./ItemIcon";
import { UnfoundBang } from "./UnfoundLoot";

/** The enemies a combat mastery task can be done on, with the loot each drops that the save never found. */
export function MasteryEnemiesPopup({ task, onClose }: { task: MasteryTask; onClose: () => void }) {
  const { version } = useGameData();
  const list = useFetch(() => api.masteryTaskEnemies(task.id), `mastery-enemies|${task.id}|${version}`);
  const [unfoundOnly, setUnfoundOnly] = useState(task.enemiesWithUnfound > 0);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  // Keep the rows while a save re-read refetches (the key has the save's read time), so nothing blinks.
  const all = list.value;
  const rows = all?.filter((e) => !unfoundOnly || (e.unfound?.length ?? 0) > 0);
  const withUnfound = all?.filter((e) => (e.unfound?.length ?? 0) > 0).length ?? 0;
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal" role="dialog" aria-modal="true" aria-label={`Enemies for ${task.name}`} onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title">Eligible enemies · {task.name}</h2>
          <button type="button" className="btn btn--ghost modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </header>
        <div className="modal-body">
          {list.error ? <p className="empty-inline">{list.error}</p> : null}
          {!all && !list.error ? <p className="empty-inline">Loading…</p> : null}
          {all ? (
            <div className="calc-controls">
              <span className="live-sub">
                {all.length} enem{all.length === 1 ? "y" : "ies"} · {withUnfound} with loot you never found
              </span>
              <label className="toggle">
                <input type="checkbox" checked={unfoundOnly} onChange={(e) => setUnfoundOnly(e.target.checked)} />
                Unfound loot only
              </label>
            </div>
          ) : null}
          {rows && rows.length === 0 ? <p className="empty-inline">No enemies to show.</p> : null}
          {rows && rows.length > 0 ? (
            <table className="calc-table sim-table">
              <thead>
                <tr>
                  <th>Enemy</th>
                  <th>Level</th>
                  <th>HP</th>
                  <th>Stances</th>
                  <th>Where</th>
                  <th title="Drops you have never found">Never found</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((e) => (
                  <tr key={e.id}>
                    <td className="sim-text">
                      <span className="calc-name">
                        <ItemIcon icon={e.icon} name={e.name} size={18} />
                        {e.name}
                        <UnfoundBang name={e.name} icon={e.icon} drops={e.unfound} />
                      </span>
                    </td>
                    <td>{e.combatLevel}</td>
                    <td>{formatNumber(e.hp)}</td>
                    <td className="sim-text">{e.styles.join(", ")}</td>
                    <td className="sim-text">{e.areas.join(", ") || "—"}</td>
                    <td className="sim-text">
                      {e.dungeonOnly ? (
                        <span className="live-sub" title="Only fought in dungeons, where enemies drop no loot">
                          no loot (dungeon)
                        </span>
                      ) : e.unfound === undefined ? (
                        "—"
                      ) : e.unfound.length === 0 ? (
                        <span className="sim-found">✓ all found</span>
                      ) : (
                        <span className="unfound-icons">
                          {e.unfound.map((d) => (
                            <span key={d.item.id} title={d.chance == null ? d.item.name : `${d.item.name} · ${(d.chance * 100).toFixed(d.chance < 0.01 ? 3 : 1)}% per kill`}>
                              <ItemIcon icon={d.item.icon} name={d.item.name} size={18} />
                            </span>
                          ))}
                        </span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : null}
        </div>
      </div>
    </div>
  );
}
