import { useEffect, useMemo, useState } from "react";
import { api } from "../api/client";
import type { Equippable, EquippedEntry, EquipmentState, Stat } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import type { IconOption } from "../components/IconPicker";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber, formatOwned } from "../lib/format";
import { getCombatLoadout, setCombatLoadout } from "../data/combatLoadout";
import { CombatPanel } from "./CombatPanel";

/** slot id → what is in it. `blockedBy` marks a slot taken by a two-handed item elsewhere. */
type Gear = Record<string, { item: Equippable; quantity: number } | { blockedBy: string }>;

const CURRENT = "Current gear";

/** Equip into a slot: replaces what is there, clears slots a two-hander blocks, and frees a blocker. */
function equip(gear: Gear, slotId: string, item: Equippable): Gear {
  const next: Gear = { ...gear };
  // Something in this slot blocks other slots (two-hander): free them.
  const old = next[slotId];
  if (old && "item" in old) for (const s of old.item.occupiesSlots) if (isBlockedBy(next[s], slotId)) delete next[s];
  // This slot was blocked by a two-hander elsewhere: unequip that item.
  if (old && "blockedBy" in old) {
    const owner = next[old.blockedBy];
    if (owner && "item" in owner) for (const s of owner.item.occupiesSlots) if (isBlockedBy(next[s], old.blockedBy)) delete next[s];
    delete next[old.blockedBy];
  }
  next[slotId] = { item, quantity: 1 };
  for (const s of item.occupiesSlots) {
    const there = next[s];
    if (there && "item" in there) {
      for (const t of there.item.occupiesSlots) if (isBlockedBy(next[t], s)) delete next[t];
    }
    next[s] = { blockedBy: slotId };
  }
  return next;
}

function isBlockedBy(entry: Gear[string] | undefined, slotId: string): boolean {
  return entry !== undefined && "blockedBy" in entry && entry.blockedBy === slotId;
}

function unequip(gear: Gear, slotId: string): Gear {
  const next: Gear = { ...gear };
  const old = next[slotId];
  if (old && "item" in old) for (const s of old.item.occupiesSlots) if (isBlockedBy(next[s], slotId)) delete next[s];
  delete next[slotId];
  return next;
}

function gearFrom(entries: EquippedEntry[], byId: Map<string, Equippable>): Gear {
  let gear: Gear = {};
  for (const e of entries) {
    if (e.occupied) continue;
    const item = byId.get(e.item.id);
    if (item) gear = { ...equip(gear, e.slot, item), [e.slot]: { item, quantity: e.quantity } };
  }
  return gear;
}

/** Gear from worn items (slot → item id), e.g. edits kept from an earlier visit to the tab. */
function gearFromWorn(worn: Record<string, string>, byId: Map<string, Equippable>): Gear {
  let gear: Gear = {};
  for (const [slot, id] of Object.entries(worn)) {
    const item = byId.get(id);
    if (item) gear = equip(gear, slot, item);
  }
  return gear;
}

function totals(gear: Gear): Stat[] {
  const sum = new Map<string, Stat>();
  for (const entry of Object.values(gear)) {
    if (!("item" in entry)) continue;
    for (const s of entry.item.stats) {
      const prev = sum.get(s.id);
      sum.set(s.id, prev ? { ...prev, value: prev.value + s.value } : { ...s });
    }
  }
  return [...sum.values()]
    .filter((s) => s.value !== 0)
    .map((s) => ({ ...s, text: s.text.includes("%") ? `${s.value > 0 ? "+" : ""}${Math.round(s.value * 100)}%` : s.text.endsWith("s") ? `${s.value / 1000}s` : `${s.value > 0 ? "+" : ""}${formatNumber(s.value)}` }));
}

// ---------- Screen ----------

export function LoadoutScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const state = useFetch<EquipmentState>(hostConnected ? api.equipment : null, `equipment@${version}`);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Loadouts need the tool running</div>
          <div className="empty-state-text">Start MelvorCalc.exe (or `melvor-cli serve`) to load your gear.</div>
        </div>
      </div>
    );
  }
  if (!state.value) return <div className="screen"><p className="empty-inline">{state.error ?? "Loading gear…"}</p></div>;
  return <LoadoutEditor state={state.value} version={version} />;
}

function LoadoutEditor({ state, version }: { state: EquipmentState; version: string }) {
  const byId = useMemo(() => new Map(state.equippable.map((e) => [e.item.id, e])), [state.equippable]);
  const sources = useMemo(() => [CURRENT, ...Object.keys(state.loadouts)], [state.loadouts]);
  // Start where the user left the tab (edits survive switching screens).
  const kept = getCombatLoadout();
  const [source, setSource] = useState(sources.includes(kept.source) ? kept.source : CURRENT);
  const [dirty, setDirty] = useState(kept.dirty && !!kept.equipment);
  const [gear, setGear] = useState<Gear>(() =>
    kept.dirty && kept.equipment
      ? gearFromWorn(kept.equipment, byId)
      : gearFrom(source === CURRENT ? state.equipped : (state.loadouts[source] ?? []), byId),
  );

  // Follow the save while the user hasn't edited (a save sync must not throw edits away). The game
  // autosaves every few seconds: only rebuild when the worn gear actually changed.
  const sourceEntries = source === CURRENT ? state.equipped : (state.loadouts[source] ?? []);
  const sourceKey = JSON.stringify(sourceEntries.map((e) => [e.slot, e.item.id, e.quantity, e.occupied]));
  useEffect(() => {
    if (dirty) return;
    setGear(gearFrom(sourceEntries, byId));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sourceKey, dirty]);

  // Per slot type: every item that fits, owned first, then by name.
  const byType = useMemo(() => {
    const map = new Map<string, Equippable[]>();
    for (const e of state.equippable) map.set(e.type, [...(map.get(e.type) ?? []), e]);
    for (const list of map.values())
      list.sort((a, b) => Number((b.item.owned ?? 0) > 0) - Number((a.item.owned ?? 0) > 0) || a.item.name.localeCompare(b.item.name));
    return map;
  }, [state.equippable]);

  const change = (next: Gear) => {
    setGear(next);
    setDirty(true);
  };

  const stats = totals(gear);
  // Worn items for the combat calculator (slot → item; slots blocked by a two-hander left out).
  const wornMap = useMemo(() => {
    const m: Record<string, string> = {};
    for (const [slot, entry] of Object.entries(gear)) if ("item" in entry) m[slot] = entry.item.item.id;
    return m;
  }, [gear]);
  const rows = [...new Set(state.slots.map((s) => s.y))].sort((a, b) => a - b);
  // Share with the combat simulator: the save's gear needs no list, anything else does.
  useEffect(() => {
    setCombatLoadout({ source, dirty, equipment: dirty || source !== CURRENT ? wornMap : undefined });
  }, [wornMap, dirty, source]);

  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Combat</h1>
          <p className="screen-subtitle">
            Click a slot to pick its item (owned gear first). The stats, effects and the fight against every enemy update as you change
            gear. Changes stay in the tool (equipping in game is Phase 4).
          </p>
        </div>
        <div className="items-toolbar">
          <label className="field">
            <span className="field-label">Start from</span>
            <select
              className="select"
              value={source}
              onChange={(e) => {
                setSource(e.target.value);
                setDirty(false);
              }}
            >
              {sources.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </label>
          {dirty ? (
            <button type="button" className="btn" onClick={() => setDirty(false)}>
              Reset to {source}
            </button>
          ) : null}
        </div>
      </header>

      <CombatPanel
        gear={wornMap}
        version={version}
        gearPanel={
          <>
            <section className="loadout-section">
              <div className="gear-grid">
                {state.slots.map((slot) => {
                  const entry = gear[slot.id];
                  const worn = entry && "item" in entry ? entry : undefined;
                  const blocked = entry && "blockedBy" in entry;
                  const options: IconOption[] = (byType.get(slot.fitsType) ?? []).map((e) => ({
                    id: e.item.id,
                    name: e.item.name,
                    icon: e.item.icon,
                    sub: [e.item.owned !== undefined ? `${formatOwned(e.item.owned)} owned` : "", e.occupiesSlots.length ? "two-handed" : ""]
                      .filter(Boolean)
                      .join(" · "),
                    dim: e.item.owned === 0,
                  }));
                  return (
                    <div key={slot.id} style={{ gridColumn: slot.x + 1, gridRow: rows.indexOf(slot.y) + 1 }}>
                      <IconPicker
                        variant="tile"
                        label={blocked ? `${slot.name} · two-handed` : slot.name}
                        value={worn?.item.item.id}
                        options={options}
                        noneLabel="Empty"
                        disabled={options.length === 0}
                        onChange={(id) => {
                          const item = id ? byId.get(id) : undefined;
                          change(item ? equip(gear, slot.id, item) : unequip(gear, slot.id));
                        }}
                      />
                    </div>
                  );
                })}
              </div>
            </section>
            <details className="loadout-section summary">
              <summary className="section-heading">Gear stat totals</summary>
              {stats.length === 0 ? <p className="empty-inline">Nothing equipped.</p> : null}
              <div className="stat-groups">
                {stats.map((s) => (
                  <div className="stat-row" key={s.id}>
                    <span>{s.name}</span>
                    <span className={s.value < 0 ? "stat-value stat-value--neg" : "stat-value"}>{s.text}</span>
                  </div>
                ))}
              </div>
            </details>
          </>
        }
      />
    </div>
  );
}
