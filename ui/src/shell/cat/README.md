# Top bar cat

The cat in the top bar is drawn from **`cat.png`** and driven by **`cat.json`**. No art lives in code.

**See it:** `npm run dev`, then open **`/cat-preview.html`**. Every move is animated there, and you can pick a theme,
make the cat face left, and view it at 100% (the size in the app). The sheet is shown zoomed, with its grid and the
name of each row. Save `cat.png` or `cat.json` and the page reloads.

## cat.png

- **Grid:** cells are **23×17 px**, one cell per frame and **one row per move**. The row numbers are in `cat.json`. Set
  your editor's grid to 23×17. In the app each sheet pixel is drawn 2×2 px.
- **Paint what you see.** The outline (`#24160f`) is painted by hand. Transparent pixels are background.
- **Where the cat stands:** its feet are on the cell's bottom row but one (y = 15). The body spans x ≈ 1–16 and tools
  reach to x ≈ 22. Facing left mirrors the cell around x = 9, so keep the body where the other cells have it, or the
  cat will shift when it turns.
- **Eyes** (`#14100c`, set in `cat.json` as `eyeColour`): every pixel in this exact colour is an open eye and blinks
  on its own. The app covers it with the colour just left of it. Paint closed eyes (sleeping, grooming, yawning) in
  any other colour, the outline for example, so they don't blink.
- **Theme colour** (`#ff00ff` magenta, `accentColour`): these pixels are redrawn in the current theme's accent. The
  collar and the magic staff's flare use it.
- **Glyphs:** the sleep "z" is a cell of its own (`glyphs.z`). It is drawn where it sits in its cell, rises and fades
  in a loop, and doesn't mirror.
- Save as an **8-bit RGBA PNG**, not interlaced (the default in Aseprite, Paint.NET, GIMP and Photoshop).

Budgets (from TOPBAR_CAT_REVAMP.md §0): a tool ≤ 6×6 px in ≤ 2 colours; an effect ≤ 3 px per frame; 2–4 frames a move;
≥ 600 ms per loop; at most 1 px of body movement between frames.

## cat.json

| Key | What |
|---|---|
| `sheet` | Cell size, eye colour, accent colour |
| `moves.<id>` | `row`; `frames` (columns of that row in play order, may repeat); `ms` (one cycle); `play: "once"` (+ `times`) for moves that play and stop on their last frame; `hit` + `hitEvery` (every Nth cycle plays `hit` instead, e.g. the spark); `advance` (px the cat has moved when it ends); `glyph`; `prop` (how the action icon reacts: `hit-late`, `hit-mid`, `bob`, `tap`) |
| `idle` | The weighted idle table: `move`, `weight`, `hold` [min, max] ms for loops, `cooldownMs`; `roam: true` makes the entry a walk somewhere |
| `sleep`, `wake`, `chase` | Sleep (after 3 min idle or while the save isn't synced), the move after waking, the rare tail chase |
| `breaks` | Short breaks while working, played once (`times` repeats a loop move) |
| `skills` | Skill name (lower case) → work move. Unlisted skills use `otherSkills` |
| `combatSkills`, `combatStyles` | Skills that follow the save's combat style, and style → move |

`moves.walk` is required: the scene walks with it.

## Adding a move

1. Add a row to `cat.png` with its frames.
2. Add `moves.<id>` with that row. Then either list it in `idle` or `breaks`, or map a skill to it in `skills`.
3. Check it in `/cat-preview.html`.

`npm run build` runs `scripts/check-cat.mjs`. It fails if a frame points outside the sheet or at an empty cell, or if
a name points at a move that doesn't exist.

Code: `moves.ts` reads the JSON, `sheet.ts` reads the pixels (eyes, accent, glyph bounds), `render.tsx` draws, and
`picker.ts` chooses the moves. The scene itself is `../TopbarScene.tsx`.
