import { useDeferredValue, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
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

type ListRow = { kind: "header"; group: string; count: number } | { kind: "items"; items: ItemSummary[] };

const NO_SOURCE = "No known source";

/** Where an item is obtained (host-computed); mock items fall back to their category. */
function sourcesOf(item: ItemSummary): string[] {
  if (item.obtainedFrom) return item.obtainedFrom.length > 0 ? item.obtainedFrom : [NO_SOURCE];
  return [item.category];
}

const SPECIAL_ICONS: Record<string, string> = {
  Upgrades: "Assets/Icons/upgrade.png",
  Openables: "Assets/Icons/Bank.png",
  Bank: "Assets/Icons/Bank.png",
  Shop: "Assets/Icons/Shop.png",
  Quests: "Assets/Icons/Quests.png",
  Pets: "Assets/Icons/friends.png",
};

/** Skills use Assets/Icons/<Skill>.png like the host's skill groups. */
function groupIcon(group: string): string | undefined {
  if (group === NO_SOURCE) return undefined;
  return SPECIAL_ICONS[group] ?? `Assets/Icons/${group}.png`;
}

/**
 * View state kept across unmounts (switching workspace, Items → item page → back) for the
 * lifetime of the app window. Module-level on purpose: the screen is unmounted when hidden.
 */
const persisted = {
  selectedTags: new Set<string>() as ReadonlySet<string>,
  matchAll: false,
  grouped: true,
  query: "",
  foundFilter: "all" as FoundFilter,
  columns: 4,
  scrollTop: 0,
};

export function ItemsScreen({ selectedId, onSelect }: ItemsScreenProps) {
  const { items, loading, error } = useGameData();
  // Chips are acquisition sources (where an item is obtained), never where it is used.
  const tagCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const i of items) for (const t of sourcesOf(i)) counts.set(t, (counts.get(t) ?? 0) + 1);
    return [...counts.entries()].sort((a, b) => a[0].localeCompare(b[0]));
  }, [items]);
  const [selectedTags, setSelectedTags] = useState<ReadonlySet<string>>(persisted.selectedTags);
  const toggleTag = (t: string) =>
    setSelectedTags((prev) => {
      const next = new Set(prev);
      if (next.has(t)) next.delete(t);
      else next.add(t);
      return next;
    });
  const [matchAll, setMatchAll] = useState(persisted.matchAll);
  const [grouped, setGrouped] = useState(persisted.grouped);
  const [query, setQuery] = useState(persisted.query);
  const [foundFilter, setFoundFilter] = useState<FoundFilter>(persisted.foundFilter);
  const [columns, setColumns] = useState(persisted.columns);
  const deferredQuery = useDeferredValue(query);

  useEffect(() => {
    Object.assign(persisted, { selectedTags, matchAll, grouped, query, foundFilter, columns });
  }, [selectedTags, matchAll, grouped, query, foundFilter, columns]);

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
      if (selectedTags.size > 0) {
        const src = sourcesOf(item);
        const ok = matchAll ? [...selectedTags].every((t) => src.includes(t)) : src.some((t) => selectedTags.has(t));
        if (!ok) return false;
      }
      if (foundFilter === "found" && item.found !== true) return false;
      if (foundFilter === "missing" && item.found !== false) return false;
      if (needle && !item.name.toLowerCase().includes(needle)) return false;
      return true;
    });
  }, [items, selectedTags, matchAll, deferredQuery, foundFilter]);

  // Rows for the virtual list: a header per source group, then that group's items in grid rows.
  // An item obtained several ways appears under each of its (shown) groups.
  const listRows = useMemo<ListRow[]>(() => {
    const chunk = (list: ItemSummary[]): ListRow[] => {
      const out: ListRow[] = [];
      for (let i = 0; i < list.length; i += columns) out.push({ kind: "items", items: list.slice(i, i + columns) });
      return out;
    };
    if (!grouped) return chunk(filtered);
    const groups = selectedTags.size > 0 ? [...selectedTags].sort() : tagCounts.map(([t]) => t);
    const out: ListRow[] = [];
    for (const g of groups) {
      const members = filtered.filter((i) => sourcesOf(i).includes(g));
      if (members.length === 0) continue;
      out.push({ kind: "header", group: g, count: members.length });
      out.push(...chunk(members));
    }
    return out;
  }, [filtered, grouped, selectedTags, tagCounts, columns]);

  const virtualizer = useVirtualizer({
    count: listRows.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: (i) => (listRows[i]?.kind === "header" ? 40 : 76),
    overscan: 8,
    paddingStart: 14,
    paddingEnd: 20,
    initialOffset: persisted.scrollTop,
  });

  // Jump back to the top when the filters change — but not on mount (that would discard the
  // restored position). Compared by value so StrictMode's double effect run is harmless.
  const filterKey = JSON.stringify([[...selectedTags].sort(), matchAll, grouped, foundFilter, deferredQuery]);
  const lastFilterKey = useRef(filterKey);
  useEffect(() => {
    if (lastFilterKey.current === filterKey) return;
    lastFilterKey.current = filterKey;
    if (scrollRef.current) scrollRef.current.scrollTop = 0;
  }, [filterKey]);

  // Restore the scroll position once the list has content to scroll (items may still be loading).
  const restored = useRef(false);
  const hasRows = !loading && !error && listRows.length > 0;
  useLayoutEffect(() => {
    if (restored.current || !hasRows || !scrollRef.current) return;
    restored.current = true;
    scrollRef.current.scrollTop = persisted.scrollTop;
  }, [hasRows]);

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
          <label className="field" data-help="items.search">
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
            <div className="seg" role="group" aria-label="Filter by found state" data-help="items.found">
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

      <div className="tag-bar" role="group" aria-label="Filter by skill" data-help="items.tags">
        {tagCounts.map(([tag, count]) => (
          <button
            key={tag}
            type="button"
            className={selectedTags.has(tag) ? "tag-chip tag-chip--on" : "tag-chip"}
            aria-pressed={selectedTags.has(tag)}
            onClick={() => toggleTag(tag)}
            title={`${count} items`}
          >
            {groupIcon(tag) ? <ItemIcon icon={groupIcon(tag)} name={tag} size={18} /> : null}
            {tag}
            <span className="tab-count">{count}</span>
          </button>
        ))}
        {selectedTags.size > 0 ? (
          <button type="button" className="btn btn--ghost tag-clear" onClick={() => setSelectedTags(new Set())}>
            Clear
          </button>
        ) : null}
        <span className="tag-bar-spacer" />
        <label className="toggle" data-help="items.matchAll" title="Only items obtained from every selected source">
          <input type="checkbox" checked={matchAll} onChange={(e) => setMatchAll(e.target.checked)} />
          Must match all selected
        </label>
        <label className="toggle" data-help="items.grouped" title="Group items by where they are obtained (items can appear in several groups)">
          <input type="checkbox" checked={grouped} onChange={(e) => setGrouped(e.target.checked)} />
          Group by source
        </label>
      </div>

      <div className="items-meta">
        <span>
          <strong>{formatNumber(filtered.length)}</strong> of {formatNumber(items.length)} items
        </span>
        <span className="items-meta-hint">Dimmed rows are not in your completion log.</span>
      </div>

      <div
        className="items-scroll"
        ref={scrollRef}
        onScroll={(event) => {
          if (restored.current) persisted.scrollTop = event.currentTarget.scrollTop;
        }}
      >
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
              const row = listRows[virtualRow.index];
              if (!row) return null;
              if (row.kind === "header") {
                return (
                  <div
                    key={virtualRow.key}
                    className="item-group-head"
                    style={{ height: virtualRow.size, transform: `translateY(${virtualRow.start}px)` }}
                  >
                    {groupIcon(row.group) ? <ItemIcon icon={groupIcon(row.group)} name={row.group} size={20} /> : null}
                    <span>{row.group}</span>
                    <span className="tab-count">{formatNumber(row.count)}</span>
                  </div>
                );
              }
              const rowItems = row.items;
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
                      key={`${item.type}:${item.id}`}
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
                          <span className="item-card-category" title={sourcesOf(item).join(", ")}>
                            {sourcesOf(item).join(", ")}
                          </span>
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
