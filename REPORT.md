# Static UI mockups for the Melvor Calc React app

## What changed

All changes are under `ui/src/` (plus this report).

- `ui/src/App.tsx` — holds the current screen and selected item in local state; renders the four screens inside the app shell.
- `ui/src/main.tsx` — imports the new global stylesheet.
- `ui/src/styles.css` — dark-theme CSS variables, shell/nav/top-bar layout, item grid, detail panels, React Flow node styling, and loadout/drag styles. No framework.
- `ui/src/components/ItemIcon.tsx` — renders `/icons/Assets/...webp` artwork, falling back to a deterministic name-hash placeholder when the icon is missing or fails to load.
- `ui/src/components/RichTooltip.tsx` — portal-rendered Floating UI tooltip using `useFloating`, `useHover`, `useFocus`, `useDismiss`, `useRole`, `offset`, `flip`, and `shift`, with a short open delay.
- `ui/src/components/ItemTooltipCard.tsx` — item hover card with icon, name, category, sell price, owned and found state.
- `ui/src/components/ObjectRefChip.tsx` — reusable inline icon + name reference; wraps item references in `ItemTooltipCard`.
- `ui/src/lib/format.ts` — shared number, price, chance, owned and found formatting helpers.
- `ui/src/shell/AppShell.tsx` — top bar, left navigation (Items / Item detail / Acquisition tree / Loadout), and screen slot.
- `ui/src/shell/SyncStatusBadge.tsx` — game version, character and save-state badge with distinct noSave/synced/reading/error colours.
- `ui/src/mock/items.ts` — 2,500 deterministic mock items (35 curated + generated variants), categories, lookups and icon-path helpers.
- `ui/src/mock/itemDetail.ts` — mock source/use edges for item detail, hand-written for the demo items and generated deterministically for the rest; includes Bronze Bar's production cycle.
- `ui/src/mock/tree.ts` — five-level acquisition tree for Bronze Sword containing item, action, cycle and seeAbove nodes.
- `ui/src/mock/loadout.ts` — 12 equipment slots, 44 equippable bank items, and initial equipped gear.
- `ui/src/mock/status.ts` — mock synced status plus all four status variants.
- `ui/src/screens/ItemsScreen.tsx` — search, category and found filters over a virtualised item grid (`@tanstack/react-virtual`) with hover tooltips and click-to-detail.
- `ui/src/screens/ItemDetailScreen.tsx` — item header, cycle badge, and "How to get it" / "Used in" panels grouped by role and skill; button switches to the tree.
- `ui/src/screens/AcquisitionTreeScreen.tsx` — `@xyflow/react` canvas with custom item/action/cycle/seeAbove nodes, top-down `elkjs` layered layout, fit view, controls and minimap.
- `ui/src/screens/LoadoutScreen.tsx` — 12-slot equipment grid and searchable bank with `@dnd-kit/core` drag-to-equip, drag-to-bank-to-unequip, local state and equipped summary.

## How I verified

- `cd ui && npm run build` — exit 0 (`tsc -b` followed by `vite build`; 92 modules transformed).
- Mock-data smoke test (bundled with the repo's esbuild binary and run under Node): 2,500 items with 2,500 unique IDs, first item `Copper Ore`, 11 populated categories; tree has 14 nodes and all four kinds; Copper Ore detail has 4 sources / 3 uses; Bronze Bar has cycle group 3; loadout has 12 slots, 44 bank items and 7 initial equipped entries; all four sync states are present.
- Standalone `elkjs` check with the same layered layout options: returned valid top-down coordinates for a two-node graph.
- Grepped `ui/src` for `any`, `@ts-ignore`, `@ts-expect-error`, `eslint-disable` and `dangerouslySetInnerHTML`; none are used in code.

## What I'm unsure about

- No browser is installed, so tooltip placement, drag-and-drop, virtual scrolling and the React Flow/elkjs canvas were only type-checked and build-checked, not visually exercised.
- The acquisition tree is always the mock Bronze Sword tree, even if a different item is selected before clicking "Show acquisition tree"; the brief asked for one mock tree, so the screen does not recompute the tree per item.
- `ObjectRefChip` falls back to category `"Item"` when a referenced item is not in the 2,500-item mock database (actions, enemies, shops and slots get no item tooltip).
- Component-local helper types (edge grouping, React Flow node data) live in the screen files; nothing in `ui/src/api/types.ts` was changed.
- Icon paths intentionally do not resolve, so every icon is expected to render as a placeholder until the host serves `/icons/...webp`.
- The loadout's keyboard sensor is enabled but keyboard drag targets were not tested.
