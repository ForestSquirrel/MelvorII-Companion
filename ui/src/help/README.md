# Help text

Help comes in layers (plan: `HELP_REVAMP.md` at the repo root):

1. **Hover hints**: an entry's `hover` line shows in a small card when the pointer rests on its element (~400 ms) or
   the keyboard focuses it. Always on. The sidebar (`nav.*`) and top bar (`shell.*`) only have these.
2. **Help mode**: the **Help** button (top bar, or F1) dims the app and shows a bubble next to every element on screen
   whose entry has a `tip` (and its `more`). Any click or Esc closes it.

This folder is the only place that text lives.

## Files

- `en.json`: the English text, built into the app. Other languages: add `<lang>.json` here (same keys). A missing key
  falls back to English. The language is the system's (`navigator.language`, e.g. `de-AT` → `de`).
- `helpText.ts`: loads and merges the files. `layout.ts` places the bubbles. `HelpOverlay.tsx` draws the overlay;
  `HoverHint.tsx` the hover card.

## An entry

```jsonc
{
  "$screens": { "planner": { "title": "Planner", "about": "Goals run in order…" } },  // per-screen guides
  "nav.items": { "hover": "Every item; filter by source, found, or Advanced search" }, // hover only
  "csim.find": { "tip": "Start the search.", "more": "Pinned slots stay as they are…" }, // help-mode bubble
  "items.found": { "title": "Found", "tip": "Only items you have…", "side": "right" }, // bold title, preferred side
  "planner.method": { "screen": "planner", "level": "advanced", "tip": "…" },          // screen, advanced
  "some.thing": { "tip": "…", "target": ".items-meta strong" },                          // any CSS selector, not a hook
  "csim.pin": "Old format: just the text"                                                // same as { "text": … }
}
```

- `hover`: one line, at most 100 characters. `tip`: at most 160; longer explanation goes in `more`. The build fails
  otherwise.
- `text` (the old single field) still works: up to 160 characters it is the tip; longer, its first sentence becomes
  the tip and the rest `more`.
- `screen` (a `$screens` key) and `level` (`basic` / `advanced`) feed the per-screen help panel (coming in a later
  phase of the revamp).
- A `title` on the element under the pointer (data tooltips) wins: the hover card doesn't stack on top of it.
  `data-help-label="…"` on the hooked element adds a bold first line to the card (the collapsed sidebar uses it).

- By default an entry points at the element with `data-help="<key>"`. Put the hook in the component:
  `<button data-help="csim.find" …>`. Prefer hooks to class selectors, because classes change with styling.
- A bubble only shows when its element is visible (in the window, not scrolled away, not hidden). For lists, only the
  first visible match gets one.
- `side` is a preference. Bubbles move to another side (or along the edge) when they would cover another bubble or
  another highlighted element.
- Keys starting with `$` are comments. Text keeps its line breaks.

`npm run build` runs `scripts/check-help.mjs`, which fails when a `data-help` hook has no English entry or an entry
points at nothing.

## Changing text without rebuilding

Put `help.<lang>.json` (e.g. `help.en.json`) in the folder holding `settings.json` (next to the data cache) or next to
`MelvorIICompanion.exe`. Use the same format; comments and trailing commas are allowed. Its entries are layered over
the built-in ones:

- `"key": "new text"` replaces the tip (and `more`).
- `"key": { "hover": "…" }` changes the hover line; `"$screens": { "planner": { "about": "…" } }` a screen's guide.
- `"key": { "side": "top" }` changes one field.
- `"key": null` hides the entry.
- New keys with a `target` add bubbles.

The file is read each time Help opens, so an edit shows without a restart. Problems (bad JSON, a bad selector) are
listed at the bottom of the help overlay.
