import { useDeferredValue, useEffect, useMemo, useRef, useState } from "react";
import { useVirtualizer } from "@tanstack/react-virtual";
import type { ItemSummary } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ItemTooltipCard } from "../components/ItemTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { formatNumber, formatOwned } from "../lib/format";
import { useGameData } from "../data/GameDataContext";

type FoundFilter = "all" | "found" | "missing";

const FOUND_FILTERS: Array<{ id: FoundFilter; label: string }> = [
  { id: "all", label: "All" },
  { id: "found", label: "Found" },
  { id: "missing", label: "Not found" },
];

export interface ItemsScreenProps {
  selectedId?: string;
  onSelect: (item: ItemSummary) => void;
}

export function ItemsScreen({ selectedId, onSelect }: ItemsScreenProps) {
  const { items, loading, error } = useGameData();
  // Skill/bank-tag chips: selecting several shows items tagged with any of them.
  const tagsOf = (item: ItemSummary) => item.tags ?? [item.category];
  const tagCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const i of items) for (const t of tagsOf(i)) counts.set(t, (counts.get(t) ?? 0) + 1);
    return [...counts.entries()].sort((a, b) => a[0].localeCompare(b[0]));
  }, [items]);
  const [selectedTags, setSelectedTags] = useState<ReadonlySet<string>>(new Set());
  const toggleTag = (t: string) =>
    setSelectedTags((prev) => {
      const next = new Set(prev);
      if (next.has(t)) next.delete(t);
      else next.add(t);
      return next;
    });
  const [query, setQuery] = useState("");
  const [foundFilter, setFoundFilter] = useState<FoundFilter>("all");
  const [columns, setColumns] = useState(4);
  const deferredQuery = useDeferredValue(query);

  const scrollRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const element = scrollRef.current;
    if (!element) return;

    const measure = () => {
      const available = element.clientWidth - 32;
      setColumns(Math.max(2, Math.min(6, Math.floor(available / 240))));
    };

    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const filtered = useMemo(() => {
    const needle = deferredQuery.trim().toLowerCase();
    return items.filter((item) => {
      if (selectedTags.size > 0 && !tagsOf(item).some((t) => selectedTags.has(t))) return false;
      if (foundFilter === "found" && item.found !== true) return false;
      if (foundFilter === "missing" && item.found !== false) return false;
      if (needle && !item.name.toLowerCase().includes(needle)) return false;
      return true;
    });
  }, [items, selectedTags, deferredQuery, foundFilter]);

  const rowCount = Math.ceil(filtered.length / columns);

  const virtualizer = useVirtualizer({
    count: rowCount,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => 76,
    overscan: 8,
    paddingStart: 14,
    paddingEnd: 20,
  });

  useEffect(() => {
    if (scrollRef.current) scrollRef.current.scrollTop = 0;
  }, [selectedTags, foundFilter, deferredQuery]);

  const rows = virtualizer.getVirtualItems();

  return (
    <div className="screen items-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Items</h1>
          <p className="screen-subtitle">
            Every known item in the game database. Hover for details, click to open the item page.
          </p>
        </div>
        <div className="items-toolbar">
          <label className="field">
            <span className="field-label">Search</span>
            <input
              className="input search-input"
              type="search"
              value={query}
              placeholder={`Search ${formatNumber(items.length)} items…`}
              onChange={(event) => setQuery(event.target.value)}
            />
          </label>

          <div className="field">
            <span className="field-label">Found</span>
            <div className="seg" role="group" aria-label="Filter by found state">
              {FOUND_FILTERS.map((option) => (
                <button
                  key={option.id}
                  type="button"
                  className={foundFilter === option.id ? "seg-btn seg-btn--active" : "seg-btn"}
                  aria-pressed={foundFilter === option.id}
                  onClick={() => setFoundFilter(option.id)}
                >
                  {option.label}
                </button>
              ))}
            </div>
          </div>
        </div>
      </header>

      <div className="tag-bar" role="group" aria-label="Filter by skill">
        {tagCounts.map(([tag, count]) => (
          <button
            key={tag}
            type="button"
            className={selectedTags.has(tag) ? "tag-chip tag-chip--on" : "tag-chip"}
            aria-pressed={selectedTags.has(tag)}
            onClick={() => toggleTag(tag)}
            title={`${count} items`}
          >
            <ItemIcon icon={`Assets/Icons/${tag}.png`} name={tag} size={18} />
            {tag.replace(/([a-z])([A-Z])/g, "$1 $2")}
          </button>
        ))}
        {selectedTags.size > 0 ? (
          <button type="button" className="btn btn--ghost tag-clear" onClick={() => setSelectedTags(new Set())}>
            Clear
          </button>
        ) : null}
      </div>

      <div className="items-meta">
        <span>
          <strong>{formatNumber(filtered.length)}</strong> of {formatNumber(items.length)} items
        </span>
        <span className="items-meta-hint">Dimmed rows are not in your completion log.</span>
      </div>

      <div className="items-scroll" ref={scrollRef}>
        {loading ? (
          <div className="empty-state">
            <div className="empty-state-title">Loading items…</div>
          </div>
        ) : error ? (
          <div className="empty-state">
            <div className="empty-state-title">Could not load items</div>
            <div className="empty-state-text">{error}</div>
          </div>
        ) : filtered.length === 0 ? (
          <div className="empty-state">
            <div className="empty-state-title">No items match those filters</div>
            <div className="empty-state-text">Try a different search, category, or found state.</div>
            <button
              type="button"
              className="btn"
              onClick={() => {
                setQuery("");
                setSelectedTags(new Set());
                setFoundFilter("all");
              }}
            >
              Clear filters
            </button>
          </div>
        ) : (
          <div className="items-virtual" style={{ height: virtualizer.getTotalSize() }}>
            {rows.map((virtualRow) => {
              const start = virtualRow.index * columns;
              const rowItems = filtered.slice(start, start + columns);
              return (
                <div
                  key={virtualRow.key}
                  className="item-grid-row"
                  style={{
                    height: virtualRow.size,
                    transform: `translateY(${virtualRow.start}px)`,
                    gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`,
                  }}
                >
                  {rowItems.map((item) => (
                    <RichTooltip
                      key={item.id}
                      className="item-card-trigger"
                      content={<ItemTooltipCard item={item} />}
                    >
                      <button
                        type="button"
                        className={[
                          "item-card",
                          item.found === false ? "item-card--dimmed" : "",
                          item.id === selectedId ? "item-card--selected" : "",
                        ]
                          .filter(Boolean)
                          .join(" ")}
                        onClick={() => onSelect(item)}
                      >
                        <ItemIcon icon={item.icon} name={item.name} size={34} />
                        <span className="item-card-body">
                          <span className="item-card-name">{item.name}</span>
                          <span className="item-card-category">{item.category}</span>
                        </span>
                        <span className="item-card-owned" title="Owned">
                          {formatOwned(item.owned)}
                        </span>
                      </button>
                    </RichTooltip>
                  ))}
                </div>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
}
