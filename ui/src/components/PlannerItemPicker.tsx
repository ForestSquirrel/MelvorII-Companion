// SPDX-License-Identifier: MIT
import { FloatingPortal, autoUpdate, flip, offset, shift, size, useFloating } from "@floating-ui/react";
import { useMemo, useState, type ReactNode } from "react";
import type { ItemSummary } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { formatNumber } from "../lib/format";
import { ItemIcon } from "./ItemIcon";

export function ItemPicker({ value, onChange, label = "Find an item", autoFocus = true }: {
  value?: string; onChange: (id: string) => void; label?: string; autoFocus?: boolean;
}) {
  const { items, lookup } = useGameData();
  const current = value ? lookup(value, "Item") : undefined;
  const [q, setQ] = useState("");
  const [open, setOpen] = useState(!value);
  const matches = useMemo(() => rankItems(items, q), [items, q]);
  // The results float above everything (a portal), so a popover or panel around the picker doesn't clip them.
  const { refs, floatingStyles } = useFloating({
    placement: "bottom-start",
    strategy: "fixed",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: 8 }),
      shift({ padding: 8 }),
      size({
        padding: 8,
        apply({ availableHeight, elements }) {
          elements.floating.style.maxHeight = `${Math.max(160, Math.min(320, availableHeight))}px`;
        },
      }),
    ],
  });
  if (!open && current)
    return (
      <button type="button" className="btn btn--small planner-item-current" title="Change the item" onClick={() => setOpen(true)}>
        <ItemIcon icon={current.icon} name={current.name} size={16} />
        {current.name}
      </button>
    );
  return (
    <span className="planner-itempicker">
      <input
        ref={refs.setReference}
        autoFocus={autoFocus}
        aria-label={label}
        placeholder="Item…"
        value={q}
        onChange={(e) => setQ(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") {
            setQ("");
            if (current) setOpen(false);
          } else if (e.key === "Enter" && matches.list[0]) {
            e.preventDefault();
            onChange(matches.list[0].id);
            setQ("");
            setOpen(false);
          }
        }}
        onBlur={() => window.setTimeout(() => current && setOpen(false), 150)}
      />
      {matches.list.length ? (
        <FloatingPortal>
          <div className="planner-itempicker-pop planner-itempicker-pop--floating" ref={refs.setFloating} style={floatingStyles} data-popover-keep>
            {matches.list.map((i) => (
              <button
                key={i.id}
                type="button"
                className="planner-itempicker-row"
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => {
                  onChange(i.id);
                  setQ("");
                  setOpen(false);
                }}
              >
                <ItemIcon icon={i.icon} name={i.name} size={16} />
                {i.name}
                {i.owned ? <span className="planner-hint">{formatNumber(i.owned)} owned</span> : null}
              </button>
            ))}
            {matches.more > 0 ? <div className="planner-hint planner-itempicker-more">{matches.more} more — keep typing</div> : null}
          </div>
        </FloatingPortal>
      ) : null}
    </span>
  );
}

const PICKER_MAX = 200;

/**
 * Items whose name contains every word typed, best first: the whole name starts with the text, then a word starts with
 * it, then anywhere; then by name. At most PICKER_MAX shown (the rest counted).
 */
function rankItems(items: ItemSummary[], q: string): { list: ItemSummary[]; more: number } {
  const s = q.trim().toLowerCase();
  if (!s) return { list: [], more: 0 };
  const words = s.split(/\s+/);
  const scored: { item: ItemSummary; rank: number }[] = [];
  for (const i of items) {
    if (i.type !== "Item") continue;
    const name = i.name.toLowerCase();
    if (!words.every((w) => name.includes(w))) continue;
    const rank = name === s ? -1 : name.startsWith(s) ? 0 : name.split(/[\s(-]+/).some((w) => w.startsWith(words[0])) ? 1 : 2;
    scored.push({ item: i, rank });
  }
  scored.sort((a, b) => a.rank - b.rank || a.item.name.localeCompare(b.item.name));
  return { list: scored.slice(0, PICKER_MAX).map((x) => x.item), more: Math.max(0, scored.length - PICKER_MAX) };
}

export function ItemList({ title, hint, ids, onChange, renderAmount }: {
  title: string; hint: string; ids: string[]; onChange: (ids: string[]) => void;
  renderAmount?: (id: string, name: string) => ReactNode;
}) {
  const { lookup } = useGameData();
  const [adding, setAdding] = useState(0);
  const sorted = useMemo(
    () => [...ids].sort((a, b) => (lookup(a, "Item")?.name ?? a).localeCompare(lookup(b, "Item")?.name ?? b)),
    [ids, lookup],
  );
  return (
    <section className="planner-list">
      <h3>
        {title} <span className="planner-hint">{ids.length}</span>
      </h3>
      <p className="sim-hint">{hint}</p>
      <ItemPicker key={adding} label={`Add to ${title}`} autoFocus={adding > 0} onChange={(id) => (ids.includes(id) ? undefined : onChange([...ids, id]), setAdding((n) => n + 1))} />
      <div className="planner-list-items">
        {sorted.map((id) => {
          const it = lookup(id, "Item");
          return (
            <span key={id} className="planner-list-item">
              <ItemIcon icon={it?.icon} name={it?.name ?? id} size={16} />
              {it?.name ?? id}
              {renderAmount?.(id, it?.name ?? id)}
              <button type="button" className="btn btn--ghost btn--small" title="Remove from the list" aria-label={`Remove ${it?.name ?? id} from ${title}`} onClick={() => onChange(ids.filter((x) => x !== id))}>
                ✕
              </button>
            </span>
          );
        })}
      </div>
    </section>
  );
}
