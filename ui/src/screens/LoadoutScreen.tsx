import { useMemo, useState } from "react";
import {
  DndContext,
  DragOverlay,
  KeyboardSensor,
  PointerSensor,
  closestCenter,
  useDraggable,
  useDroppable,
  useSensor,
  useSensors,
} from "@dnd-kit/core";
import type { DragEndEvent, DragStartEvent } from "@dnd-kit/core";
import type { EquipmentSlot, EquippedItem, ItemSummary } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ItemTooltipCard } from "../components/ItemTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { formatOwned } from "../lib/format";
import { bankItems, equipmentSlots, initialEquipped } from "../mock/loadout";

function BankItemCard({ item }: { item: ItemSummary }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({ id: `bank:${item.id}` });

  return (
    <RichTooltip content={<ItemTooltipCard item={item} />} className="bank-item-trigger">
      <div
        ref={setNodeRef}
        className={isDragging ? "bank-item bank-item--dragging" : "bank-item"}
        {...listeners}
        {...attributes}
      >
        <ItemIcon icon={item.icon} name={item.name} size={28} />
        <span className="bank-item-body">
          <span className="bank-item-name">{item.name}</span>
          <span className="bank-item-category">{item.category}</span>
        </span>
        <span className="bank-item-owned">{formatOwned(item.owned)}</span>
      </div>
    </RichTooltip>
  );
}

function EquippedSlotItem({ entry }: { entry: EquippedItem }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({
    id: `equipped:${entry.slot}`,
  });

  return (
    <RichTooltip content={<ItemTooltipCard item={entry.item} />} className="slot-item-trigger">
      <div
        ref={setNodeRef}
        className={isDragging ? "slot-item slot-item--dragging" : "slot-item"}
        {...listeners}
        {...attributes}
      >
        <ItemIcon icon={entry.item.icon} name={entry.item.name} size={38} />
        <span className="slot-item-name">{entry.item.name}</span>
        {entry.quantity > 1 ? <span className="slot-item-qty">×{entry.quantity}</span> : null}
      </div>
    </RichTooltip>
  );
}

interface SlotCardProps {
  slot: EquipmentSlot;
  entry?: EquippedItem;
}

function SlotCard({ slot, entry }: SlotCardProps) {
  const { setNodeRef, isOver } = useDroppable({ id: `slot:${slot.id}` });
  const className = [
    "slot",
    entry ? "slot--filled" : "",
    isOver ? "slot--over" : "",
  ]
    .filter(Boolean)
    .join(" ");

  return (
    <div ref={setNodeRef} className={className}>
      <span className="slot-label">{slot.name}</span>
      {entry ? (
        <EquippedSlotItem entry={entry} />
      ) : (
        <span className="slot-silhouette" aria-label={`${slot.name} slot is empty`}>
          <span className="slot-silhouette-inner" />
        </span>
      )}
    </div>
  );
}

export function LoadoutScreen() {
  const [equipped, setEquipped] = useState<Record<string, EquippedItem>>(initialEquipped);
  const [query, setQuery] = useState("");
  const [activeDrag, setActiveDrag] = useState<ItemSummary | null>(null);
  const { setNodeRef: setBankRef, isOver: bankOver } = useDroppable({ id: "bank" });

  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor),
  );

  const visibleBank = useMemo(() => {
    const needle = query.trim().toLowerCase();
    if (!needle) return bankItems;
    return bankItems.filter((item) => item.name.toLowerCase().includes(needle));
  }, [query]);

  const equippedList = equipmentSlots
    .map((slot) => equipped[slot.id])
    .filter((entry): entry is EquippedItem => entry !== undefined);

  function itemForDragId(id: string): ItemSummary | undefined {
    if (id.startsWith("bank:")) {
      return bankItems.find((item) => item.id === id.slice("bank:".length));
    }
    if (id.startsWith("equipped:")) {
      const slotId = id.slice("equipped:".length);
      return equipped[slotId]?.item;
    }
    return undefined;
  }

  function handleDragStart(event: DragStartEvent) {
    setActiveDrag(itemForDragId(String(event.active.id)) ?? null);
  }

  function handleDragEnd(event: DragEndEvent) {
    const activeId = String(event.active.id);
    const overId = event.over ? String(event.over.id) : null;
    setActiveDrag(null);

    if (!overId) return;

    if (activeId.startsWith("bank:") && overId.startsWith("slot:")) {
      const item = itemForDragId(activeId);
      const slotId = overId.slice("slot:".length);
      if (!item) return;
      setEquipped((previous) => ({
        ...previous,
        [slotId]: { slot: slotId, item, quantity: 1 },
      }));
      return;
    }

    if (activeId.startsWith("equipped:") && overId === "bank") {
      const slotId = activeId.slice("equipped:".length);
      setEquipped((previous) => {
        const next = { ...previous };
        delete next[slotId];
        return next;
      });
      return;
    }

    if (activeId.startsWith("equipped:") && overId.startsWith("slot:")) {
      const fromSlot = activeId.slice("equipped:".length);
      const toSlot = overId.slice("slot:".length);
      if (fromSlot === toSlot) return;
      setEquipped((previous) => {
        const entry = previous[fromSlot];
        if (!entry) return previous;
        const next = { ...previous };
        delete next[fromSlot];
        next[toSlot] = { ...entry, slot: toSlot };
        return next;
      });
    }
  }

  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Loadout</h1>
          <p className="screen-subtitle">
            Drag gear from the bank onto a slot. Drag an equipped item back onto the bank to remove
            it.
          </p>
        </div>
        <div className="loadout-header-note">Local mock state · stats out of scope</div>
      </header>

      <DndContext
        sensors={sensors}
        collisionDetection={closestCenter}
        onDragStart={handleDragStart}
        onDragEnd={handleDragEnd}
        onDragCancel={() => setActiveDrag(null)}
      >
        <div className="loadout-body">
          <div className="loadout-left">
            <section className="loadout-section">
              <div className="section-heading-row">
                <h2 className="section-heading">Equipment</h2>
                <span className="section-meta">
                  {equippedList.length} of {equipmentSlots.length} slots filled
                </span>
              </div>
              <div className="slot-grid">
                {equipmentSlots.map((slot) => (
                  <SlotCard key={slot.id} slot={slot} entry={equipped[slot.id]} />
                ))}
              </div>
            </section>

            <section className="summary">
              <div className="section-heading-row">
                <h2 className="section-heading">Equipped summary</h2>
                <span className="section-meta">Stats and set bonuses out of scope</span>
              </div>
              {equippedList.length === 0 ? (
                <p className="empty-inline">Nothing equipped. Drag an item from the bank.</p>
              ) : (
                <ul className="summary-list">
                  {equippedList.map((entry) => {
                    const slot = equipmentSlots.find((candidate) => candidate.id === entry.slot);
                    return (
                      <li className="summary-row" key={entry.slot}>
                        <span className="summary-slot">{slot?.name ?? "Slot"}</span>
                        <RichTooltip content={<ItemTooltipCard item={entry.item} />}>
                          <span className="summary-item">
                            <ItemIcon icon={entry.item.icon} name={entry.item.name} size={20} />
                            <span className="summary-item-name">{entry.item.name}</span>
                          </span>
                        </RichTooltip>
                        <span className="summary-qty">×{entry.quantity}</span>
                      </li>
                    );
                  })}
                </ul>
              )}
            </section>
          </div>

          <aside
            ref={setBankRef}
            className={bankOver ? "bank-panel bank-panel--over" : "bank-panel"}
          >
            <div className="bank-head">
              <div className="section-heading-row">
                <h2 className="section-heading">Bank</h2>
                <span className="section-meta">{bankItems.length} equippable</span>
              </div>
              <input
                className="input bank-search"
                type="search"
                value={query}
                placeholder="Search the bank…"
                onChange={(event) => setQuery(event.target.value)}
              />
            </div>
            <div className="bank-list">
              {visibleBank.length === 0 ? (
                <p className="empty-inline">No equippable item matches “{query}”.</p>
              ) : (
                visibleBank.map((item) => <BankItemCard key={item.id} item={item} />)
              )}
            </div>
          </aside>
        </div>

        <DragOverlay dropAnimation={null}>
          {activeDrag ? (
            <div className="drag-overlay">
              <ItemIcon icon={activeDrag.icon} name={activeDrag.name} size={26} />
              <span>{activeDrag.name}</span>
            </div>
          ) : null}
        </DragOverlay>
      </DndContext>
    </div>
  );
}
