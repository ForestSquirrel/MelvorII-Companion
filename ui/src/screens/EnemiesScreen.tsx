import { useMemo, useState } from "react";
import { api } from "../api/client";
import type { EnemyDetail, EnemySummary } from "../api/types";
import { LocationCrumbs } from "../components/EdgeRow";
import { EquipmentPanel } from "../components/EquipmentPanel";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useFetch } from "../data/useFetch";
import { formatChance, formatNumber } from "../lib/format";

type Sort = "level" | "name";

export interface EnemiesScreenProps {
  hostConnected: boolean;
  onOpenItem: (id: string) => void;
}

/** All enemies: combat level, where they are, attacks, passives and every drop with its odds. */
export function EnemiesScreen({ hostConnected, onOpenItem }: EnemiesScreenProps) {
  const list = useFetch(hostConnected ? api.enemies : null, "enemies");
  const [query, setQuery] = useState("");
  const [sort, setSort] = useState<Sort>("level");
  const [selected, setSelected] = useState<string | undefined>();

  const enemies = useMemo(() => {
    const needle = query.trim().toLowerCase();
    const all = (list.value ?? []).filter(
      (e) => !needle || e.name.toLowerCase().includes(needle) || e.areas.some((a) => a.toLowerCase().includes(needle)),
    );
    return all.sort((a, b) => (sort === "name" ? a.name.localeCompare(b.name) : a.combatLevel - b.combatLevel || a.name.localeCompare(b.name)));
  }, [list.value, query, sort]);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Enemies need the tool running</div>
          <div className="empty-state-text">Start MelvorCalc.exe (or `melvor-cli serve`) to load enemy data.</div>
        </div>
      </div>
    );
  }

  const current = selected ?? enemies[0]?.id;
  return (
    <div className="screen enemies-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Enemies</h1>
          <p className="screen-subtitle">Every enemy with its drops and odds per kill, attacks, passives and where to find it.</p>
        </div>
        <div className="items-toolbar">
          <label className="field">
            <span className="field-label">Search</span>
            <input className="input search-input" type="search" value={query} placeholder="Name or area…" onChange={(e) => setQuery(e.target.value)} />
          </label>
          <label className="field">
            <span className="field-label">Sort</span>
            <select className="select" value={sort} onChange={(e) => setSort(e.target.value as Sort)}>
              <option value="level">Combat level</option>
              <option value="name">Name</option>
            </select>
          </label>
        </div>
      </header>
      <div className="enemies-body">
        <ul className="enemy-list">
          {list.loading && !list.value ? <li className="empty-inline">Loading…</li> : null}
          {enemies.map((e) => (
            <li key={e.id}>
              <EnemyRow enemy={e} active={e.id === current} onClick={() => setSelected(e.id)} />
            </li>
          ))}
        </ul>
        <div className="enemy-detail-wrap">{current ? <EnemyDetailView id={current} onOpenItem={onOpenItem} /> : null}</div>
      </div>
    </div>
  );
}

function EnemyRow({ enemy, active, onClick }: { enemy: EnemySummary; active: boolean; onClick: () => void }) {
  return (
    <button type="button" className={active ? "enemy-row enemy-row--active" : "enemy-row"} onClick={onClick}>
      <ItemIcon icon={enemy.icon} name={enemy.name} size={30} />
      <span className="enemy-row-main">
        <span className="enemy-row-name">{enemy.name}</span>
        <span className="enemy-row-meta">{enemy.areas.length > 0 ? enemy.areas.join(", ") : "No area"}</span>
      </span>
      <span className="enemy-row-level" title="Combat level">
        {enemy.combatLevel}
      </span>
    </button>
  );
}

function EnemyDetailView({ id, onOpenItem }: { id: string; onOpenItem: (id: string) => void }) {
  const { value: e, error } = useFetch<EnemyDetail>(() => api.enemy(id), id);
  if (error) return <p className="empty-inline">{error}</p>;
  if (!e) return <p className="empty-inline">Loading…</p>;
  return (
    <div className="enemy-detail">
      <header className="detail-header">
        <div className="detail-icon-wrap">
          <ItemIcon icon={e.icon} name={e.name} size={80} />
        </div>
        <div className="detail-heading">
          <div className="detail-eyebrow">Combat level {e.combatLevel}</div>
          <h1 className="detail-title">{e.name}</h1>
          <div className="detail-facts">
            {e.levels.map((l) => (
              <span className="fact" key={l.skill}>
                <span className="fact-label">{l.skill}</span>
                <strong>{l.level}</strong>
              </span>
            ))}
          </div>
          <div className="detail-facts">
            <span className="fact">
              <span className="fact-label">Style</span>
              <strong>{e.attackStyles.join(", ") || "—"}</strong>
            </span>
            {e.damageType ? (
              <span className="fact">
                <span className="fact-label">Damage</span>
                <strong>{e.damageType}</strong>
              </span>
            ) : null}
            {e.element ? (
              <span className="fact">
                <span className="fact-label">Element</span>
                <strong>{e.element}</strong>
              </span>
            ) : null}
          </div>
        </div>
      </header>

      <section className="panel">
        <header className="panel-head">
          <div>
            <h2 className="panel-title">Where</h2>
            {e.requirement ? <p className="panel-subtitle">Requires {e.requirement}</p> : null}
          </div>
        </header>
        <div className="panel-body">
          {e.locations.map((p, i) => (
            <div className="edge-row" key={i}>
              <LocationCrumbs paths={[p]} />
            </div>
          ))}
        </div>
      </section>

      <section className="panel">
        <header className="panel-head">
          <div>
            <h2 className="panel-title">Drops</h2>
            <p className="panel-subtitle">Odds per kill. Click an item to open it.</p>
          </div>
          <span className="panel-count">{e.drops.length}</span>
        </header>
        <div className="panel-body">
          <table className="drop-table">
            <thead>
              <tr>
                <th>Item</th>
                <th>Amount</th>
                <th>Chance</th>
                <th>1 in</th>
              </tr>
            </thead>
            <tbody>
              {e.drops.map((d, i) => (
                <tr
                  key={`${d.ref.id}-${i}`}
                  className={d.ref.type === "Item" ? "drop-row drop-row--link" : "drop-row"}
                  onClick={() => d.ref.type === "Item" && onOpenItem(d.ref.id)}
                >
                  <td>
                    <ObjectRefChip objectRef={d.ref} />
                  </td>
                  <td>
                    {d.min === undefined ? "1" : formatNumber(d.min)}
                    {d.max !== undefined && d.max !== d.min ? `–${formatNumber(d.max)}` : ""}
                  </td>
                  <td>{d.fixed || d.chance === undefined ? "Always" : formatChance(d.chance)}</td>
                  <td>{d.fixed || d.chance === undefined || d.chance <= 0 ? "—" : formatNumber(Math.round(1 / d.chance))}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      {e.attacks.length > 0 || e.passives.length > 0 ? (
        <section className="panel">
          <header className="panel-head">
            <h2 className="panel-title">Attacks &amp; passives</h2>
          </header>
          <div className="panel-body">
            <ul className="effect-list">
              {e.attacks.map((a) => (
                <li key={a.id}>
                  <strong>{a.name}</strong>
                  {a.chance !== undefined ? ` (${Math.round(a.chance * 100)}% of attacks)` : ""}: {a.lines.join("; ")}
                </li>
              ))}
              {e.passives.map((p) => (
                <li key={p.name}>
                  <strong>{p.name}</strong> (passive): {p.lines.join("; ") || "—"}
                </li>
              ))}
            </ul>
          </div>
        </section>
      ) : null}

      {e.stats.length > 0 ? (
        <EquipmentPanel
          title="Combat stats"
          equipment={{ slot: "", slotName: "Equipment bonuses", occupiesSlots: [], stats: e.stats, effects: [], attacks: [] }}
        />
      ) : null}
    </div>
  );
}
