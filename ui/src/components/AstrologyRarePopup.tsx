// SPDX-License-Identifier: MIT
import { useEffect } from "react";
import { api } from "../api/client";
import type { AstroConstellation } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { every } from "../screens/SimulatorsScreen";
import { ItemIcon } from "./ItemIcon";

/** A constellation's rare things (sightings, observations, rare events, aurora): expected rate and the save's history. */
export function AstrologyRarePopup({ c, onClose }: { c: AstroConstellation; onClose: () => void }) {
  const { version } = useGameData();
  const rare = useFetch(() => api.astrologyRare(c.id), `astro-rare|${c.id}|${version}`);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  // Keep the rows while a save re-read refetches (the key has the save's read time), so nothing blinks.
  const rows = rare.value;
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal" role="dialog" aria-modal="true" aria-label={`Rare things in ${c.name}`} onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <ItemIcon icon={c.icon} name={c.name} size={28} />
          <h2 className="panel-title">Rare things in {c.name} · your save's history</h2>
          <button type="button" className="btn btn--ghost modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </header>
        <div className="modal-body">
          {rare.error ? <p className="empty-inline">{rare.error}</p> : null}
          {!rows && !rare.error ? <p className="empty-inline">Loading…</p> : null}
          {rows && rows.length === 0 ? <p className="empty-inline">Nothing rare in {c.name}.</p> : null}
          {rows && rows.length > 0 ? (
            <table className="calc-table sim-table">
              <thead>
                <tr>
                  <th>Thing</th>
                  <th>Kind</th>
                  <th title="Calculator's rate for your save as it is">Expected</th>
                  <th title="From your save's statistics">In your save</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((t) => (
                  <tr key={t.id}>
                    <td className="sim-text">
                      <span className="calc-name">
                        {t.icon ? <ItemIcon icon={t.icon} name={t.name} size={18} /> : null}
                        {t.name}
                      </span>
                    </td>
                    <td className="sim-text">{t.kind}</td>
                    <td title={t.perHour ? `${formatNumber(t.perHour)} per hour` : undefined}>{every(t.perHour)}</td>
                    <td>
                      {t.found === undefined || t.found === null ? (
                        "—"
                      ) : t.found > 0 ? (
                        <strong className="sim-found">✓ {formatNumber(t.found)}</strong>
                      ) : (
                        "not yet"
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
