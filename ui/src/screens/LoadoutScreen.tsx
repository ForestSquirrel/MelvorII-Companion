import { useEffect, useMemo, useState } from "react";
import {
  DndContext,
  DragOverlay,
  KeyboardSensor,
  PointerSensor,
  pointerWithin,
  useDraggable,
  useDroppable,
  useSensor,
  useSensors,
} from "@dnd-kit/core";
import type { DragEndEvent, DragStartEvent } from "@dnd-kit/core";
import { api } from "../api/client";
import type { Equippable, EquippedEntry, EquipmentState, SlotInfo, Stat } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ItemTooltipCard } from "../components/ItemTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber, formatOwned } from "../lib/format";
import { CombatPanel } from "./CombatPanel";

/** slot id → what is in it. `blockedBy` marks a slot taken by a two-handed item elsewhere. */
type Gear = Record<string, { item: Equippable; quantity: number } | { blockedBy: string }>;

const CURRENT = "Current gear";

function canEquip(item: Equippable, slot: SlotInfo): boolean {
  return item.type === slot.fitsType;
}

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

// ---------- Drag & drop pieces ----------

function BankCard({ item, onQuickEquip }: { item: Equippable; onQuickEquip: () => void }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({ id: `bank:${item.item.id}`, data: { item } });
  return (
    <RichTooltip content={<ItemTooltipCard item={item.item} />} className="bank-item-trigger">
      <div
        ref={setNodeRef}
        className={isDragging ? "bank-item bank-item--dragging" : "bank-item"}
        onDoubleClick={onQuickEquip}
        title="Drag to a slot, or double-click to equip"
        {...listeners}
        {...attributes}
      >
        <ItemIcon icon={item.item.icon} name={item.item.name} size={28} />
        <span className="bank-item-body">
          <span className="bank-item-name">{item.item.name}</span>
          <span className="bank-item-category">{item.type.replace(/^.*:/, "")}</span>
        </span>
        <span className="bank-item-owned">{formatOwned(item.item.owned)}</span>
      </div>
    </RichTooltip>
  );
}

function SlotCard({ slot, entry, dragging }: { slot: SlotInfo; entry: Gear[string] | undefined; dragging?: Equippable }) {
  const { setNodeRef, isOver } = useDroppable({ id: `slot:${slot.id}`, data: { slot } });
  const valid = dragging ? canEquip(dragging, slot) : undefined;
  const item = entry && "item" in entry ? entry : undefined;
  const drag = useDraggable({ id: `equipped:${slot.id}`, data: { item: item?.item }, disabled: !item });
  const className = [
    "slot",
    item ? "slot--filled" : "",
    entry && "blockedBy" in entry ? "slot--blocked" : "",
    valid === true ? "slot--valid" : "",
    valid === false ? "slot--invalid" : "",
    isOver && valid ? "slot--over" : "",
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <div ref={setNodeRef} className={className} style={{ gridColumn: slot.x + 1, gridRow: slot.y + 1 }}>
      <span className="slot-label">{slot.name}</span>
      {item ? (
        <RichTooltip content={<ItemTooltipCard item={item.item.item} />} className="slot-item-trigger">
          <div
            ref={drag.setNodeRef}
            className={drag.isDragging ? "slot-item slot-item--dragging" : "slot-item"}
            {...drag.listeners}
            {...drag.attributes}
          >
            <ItemIcon icon={item.item.item.icon} name={item.item.item.name} size={38} />
            <span className="slot-item-name">{item.item.item.name}</span>
            {item.quantity > 1 ? <span className="slot-item-qty">×{formatNumber(item.quantity)}</span> : null}
          </div>
        </RichTooltip>
      ) : entry && "blockedBy" in entry ? (
        <span className="slot-blocked">two-handed</span>
      ) : (
        <span className="slot-silhouette" aria-label={`${slot.name} slot is empty`}>
          <span className="slot-silhouette-inner" />
        </span>
      )}
    </div>
  );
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
  const [source, setSource] = useState(CURRENT);
  const [gear, setGear] = useState<Gear>(() => gearFrom(state.equipped, byId));
  const [dirty, setDirty] = useState(false);
  const [query, setQuery] = useState("");
  const [showAll, setShowAll] = useState(false);
  const [typeFilter, setTypeFilter] = useState("all");
  const [dragging, setDragging] = useState<Equippable | undefined>();
  const { setNodeRef: setBankRef, isOver: bankOver } = useDroppable({ id: "bank" });

  // Follow the save while the user hasn't edited (a save sync must not throw edits away). The game
  // autosaves every few seconds: only rebuild when the worn gear actually changed.
  const sourceEntries = source === CURRENT ? state.equipped : (state.loadouts[source] ?? []);
  const sourceKey = JSON.stringify(sourceEntries.map((e) => [e.slot, e.item.id, e.quantity, e.occupied]));
  useEffect(() => {
    if (dirty) return;
    setGear(gearFrom(sourceEntries, byId));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sourceKey, dirty]);

  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor));

  const types = useMemo(() => [...new Set(state.slots.map((s) => s.fitsType))], [state.slots]);
  const bank = useMemo(() => {
    const needle = query.trim().toLowerCase();
    return state.equippable
      .filter((e) => showAll || (e.item.owned ?? 0) > 0)
      .filter((e) => typeFilter === "all" || e.type === typeFilter)
      .filter((e) => !needle || e.item.name.toLowerCase().includes(needle))
      .sort((a, b) => a.item.name.localeCompare(b.item.name));
  }, [state.equippable, showAll, typeFilter, query]);

  const change = (next: Gear) => {
    setGear(next);
    setDirty(true);
  };

  const quickEquip = (item: Equippable) => {
    // First matching slot, preferring an empty one (rings have two).
    const fits = state.slots.filter((s) => canEquip(item, s));
    const target = fits.find((s) => !gear[s.id]) ?? fits[0];
    if (target) change(equip(gear, target.id, item));
  };

  function onDragStart(e: DragStartEvent) {
    setDragging(e.active.data.current?.item as Equippable | undefined);
  }

  function onDragEnd(e: DragEndEvent) {
    const item = e.active.data.current?.item as Equippable | undefined;
    const from = String(e.active.id);
    const to = e.over ? String(e.over.id) : null;
    setDragging(undefined);
    if (!item || !to) return;
    if (to === "bank" && from.startsWith("equipped:")) {
      change(unequip(gear, from.slice("equipped:".length)));
      return;
    }
    if (to.startsWith("slot:")) {
      const slot = state.slots.find((s) => s.id === to.slice("slot:".length));
      if (!slot || !canEquip(item, slot)) return; // e.g. boots onto the helmet slot: refused
      let next = gear;
      if (from.startsWith("equipped:")) next = unequip(next, from.slice("equipped:".length));
      change(equip(next, slot.id, item));
    }
  }

  const stats = totals(gear);
  // Worn items for the combat calculator (slot → item; slots blocked by a two-hander left out).
  const wornMap = useMemo(() => {
    const m: Record<string, string> = {};
    for (const [slot, entry] of Object.entries(gear)) if ("item" in entry) m[slot] = entry.item.item.id;
    return m;
  }, [gear]);
  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Combat</h1>
          <p className="screen-subtitle">
            Drag gear from your bank onto a slot (only matching slots accept it; drag back to unequip). The stats, effects and the fight
            against every enemy below update as you change gear. Changes stay in the tool (equipping in game is Phase 4).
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

      <DndContext sensors={sensors} collisionDetection={pointerWithin} onDragStart={onDragStart} onDragEnd={onDragEnd} onDragCancel={() => setDragging(undefined)}>
        <CombatPanel
          gear={wornMap}
          version={version}
          gearPanel={
            <>
            <div className="combat-gear-row">
            <section className="loadout-section">
              <div className="slot-grid slot-grid--game">
                {state.slots.map((slot) => (
                  <SlotCard key={slot.id} slot={slot} entry={gear[slot.id]} dragging={dragging} />
                ))}
              </div>
            </section>
          <section ref={setBankRef} className={bankOver ? "bank-panel bank-panel--over" : "bank-panel"}>
            <div className="bank-head">
              <input className="input bank-search" type="search" placeholder="Search gear…" value={query} onChange={(e) => setQuery(e.target.value)} />
              <select className="select" value={typeFilter} onChange={(e) => setTypeFilter(e.target.value)}>
                <option value="all">All slots</option>
                {types.map((t) => (
                  <option key={t} value={t}>
                    {t.replace(/^.*:/, "")}
                  </option>
                ))}
              </select>
              <label className="toggle">
                <input type="checkbox" checked={showAll} onChange={(e) => setShowAll(e.target.checked)} />
                Not owned too
              </label>
            </div>
            <div className="bank-list">
              {bank.length === 0 ? <p className="empty-inline">No matching gear.</p> : null}
              {bank.map((item) => (
                <BankCard key={item.item.id} item={item} onQuickEquip={() => quickEquip(item)} />
              ))}
            </div>
          </section>
            </div>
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
        <DragOverlay dropAnimation={null}>
          {dragging ? (
            <div className="bank-item bank-item--overlay">
              <ItemIcon icon={dragging.item.icon} name={dragging.item.name} size={28} />
              <span className="bank-item-name">{dragging.item.name}</span>
            </div>
          ) : null}
        </DragOverlay>
      </DndContext>
    </div>
  );
}
