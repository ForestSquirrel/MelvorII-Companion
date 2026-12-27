// SPDX-License-Identifier: MIT
import { useEffect, useMemo } from "react";
import type { Equippable, EquippedEntry, EquipmentState, Stat } from "../../api/types";
import { IconPicker } from "../IconPicker";
import type { IconOption } from "../IconPicker";
import { formatNumber, formatOwned } from "../../lib/format";
import { setCombatLoadout, useCombatLoadout } from "../../data/combatLoadout";
import { PinButton, pinnableClass } from "./PinButton";
import type { PinProps } from "./PinButton";
import { Select } from "../Select";

/** slot id → what is in it. `blockedBy` marks a slot taken by a two-handed item elsewhere. */
type Gear = Record<string, { item: Equippable; quantity: number } | { blockedBy: string }>;

export const CURRENT = "Current gear";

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


function wornOf(gear: Gear): Record<string, string> {
  const m: Record<string, string> = {};
  for (const [slot, entry] of Object.entries(gear)) if ("item" in entry) m[slot] = entry.item.item.id;
  return m;
}

/**
 * The combat gear in the game's slot layout: click a slot to pick its item (owned first). Edits live
 * in the shared combat loadout, so the Combat simulator's runs and All enemies table use the same gear.
 */
export function GearEditor({ state, pins }: { state: EquipmentState; pins?: PinProps }) {
  const lo = useCombatLoadout();
  const byId = useMemo(() => new Map(state.equippable.map((e) => [e.item.id, e])), [state.equippable]);
  const sources = useMemo(() => [CURRENT, ...Object.keys(state.loadouts)], [state.loadouts]);
  const source = sources.includes(lo.source) ? lo.source : CURRENT;
  const sourceEntries = source === CURRENT ? state.equipped : (state.loadouts[source] ?? []);
  const sourceKey = JSON.stringify(sourceEntries.map((e) => [e.slot, e.item.id, e.quantity, e.occupied]));
  const editedKey = lo.dirty ? JSON.stringify(lo.equipment ?? {}) : "";
  // Follows the save (or the chosen saved loadout) until edited.
  const gear = useMemo(
    () => (lo.dirty && lo.equipment ? gearFromWorn(lo.equipment, byId) : gearFrom(sourceEntries, byId)),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [editedKey, sourceKey, byId],
  );
  // A saved loadout that isn't the worn gear must be sent as a list.
  useEffect(() => {
    if (!lo.dirty) setCombatLoadout({ source, equipment: source !== CURRENT ? wornOf(gear) : undefined });
  }, [lo.dirty, source, gear]);

  const byType = useMemo(() => {
    const map = new Map<string, Equippable[]>();
    for (const e of state.equippable) map.set(e.type, [...(map.get(e.type) ?? []), e]);
    for (const list of map.values())
      list.sort((a, b) => Number((b.item.owned ?? 0) > 0) - Number((a.item.owned ?? 0) > 0) || a.item.name.localeCompare(b.item.name));
    return map;
  }, [state.equippable]);
  const change = (next: Gear) => setCombatLoadout({ source, dirty: true, equipment: wornOf(next) });
  const stats = totals(gear);
  const rows = [...new Set(state.slots.map((s) => s.y))].sort((a, b) => a - b);

  return (
    <>
      <section className="loadout-section">
        <div className="gear-toolbar">
          <label className="field field--inline" data-help="csim.source">
            <span className="field-label">Start from</span>
            <Select className="select" value={source} onChange={(v) => setCombatLoadout({ source: v, dirty: false })}>
              {sources.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </Select>
          </label>
          {lo.dirty ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setCombatLoadout({ dirty: false })}>
              Reset to {source}
            </button>
          ) : null}
        </div>
        <div className="gear-grid" data-help="csim.gear">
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
              <div key={slot.id} className={pinnableClass(pins, slot.id)} style={{ gridColumn: slot.x + 1, gridRow: rows.indexOf(slot.y) + 1 }}>
                {pins ? <PinButton pins={pins} pinKey={slot.id} label={slot.name} /> : null}
                <IconPicker
                  variant="tile"
                  label={(blocked ? `${slot.name} · two-handed` : slot.name) + (slot.locked ? " 🔒" : "")}
                  title={slot.locked ? `${slot.name}: not unlocked on your save (needs ${slot.locked})` : undefined}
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
  );
}
