# Help mode text

The **Help** button (top bar, or F1) dims the app and shows a bubble next to every element on screen that has help
text. Any click or Esc closes it. This folder is the only place that text lives.

## Files

- `en.json`: the English text, built into the app. Other languages: add `<lang>.json` here (same keys). A missing key
  falls back to English. The language is the system's (`navigator.language`, e.g. `de-AT` → `de`).
- `helpText.ts`: loads and merges the files. `layout.ts` places the bubbles. `HelpOverlay.tsx` draws the overlay.

## An entry

```jsonc
{
  "csim.find": "Start the search. Pinned slots stay as they are.",            // just the text
  "nav.items": { "text": "Every item in the game…", "side": "right" },        // with a preferred side
  "items.found": { "title": "Found", "text": "Only items you have…" },        // with a bold title
  "some.thing": { "text": "…", "target": ".items-meta strong" }               // any CSS selector instead of a hook
}
```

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

- `"key": "new text"` replaces just the text.
- `"key": { "side": "top" }` changes one field.
- `"key": null` hides the entry.
- New keys with a `target` add bubbles.

The file is read each time Help opens, so an edit shows without a restart. Problems (bad JSON, a bad selector) are
listed at the bottom of the help overlay.
