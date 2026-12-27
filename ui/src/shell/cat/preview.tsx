// SPDX-License-Identifier: MIT
/* eslint-disable react-refresh/only-export-components -- page entry: renders itself, exports nothing */
/**
 * Dev-only preview of the top bar cat (npm run dev, then open /cat-preview.html). Every move animated, the sheet
 * zoomed in with its grid and row names. Edit cat.png or cat.json and the page reloads with the change.
 */
import { StrictMode, useState } from "react";
import { createRoot } from "react-dom/client";
import "../../styles.css";
import "../../themes.css";
import { THEMES } from "../../data/theme";
import { MOVES, SHEET } from "./moves";
import { Frames, Sprite } from "./render";
import { useCatSheet } from "./sheet";
import { Select } from "../../components/Select";

const ZOOM = 6;

function Preview() {
  const sheet = useCatSheet();
  const [theme, setTheme] = useState("blue");
  const [flipped, setFlipped] = useState(false);
  const [scale, setScale] = useState(2);
  const [run, setRun] = useState(0);
  const pick = (id: string) => {
    setTheme(id);
    if (id === "blue") document.documentElement.removeAttribute("data-theme");
    else document.documentElement.setAttribute("data-theme", id);
  };
  if (!sheet) return <p style={{ padding: 20 }}>Loading cat.png…</p>;
  const names = new Map(Object.values(MOVES).map((m) => [m.row, m.id]));
  return (
    <div style={{ padding: 20, color: "var(--text)", background: "var(--bg)", minHeight: "100vh", fontSize: 13 }}>
      <h2 style={{ marginTop: 0 }}>Top bar cat</h2>
      <p style={{ color: "var(--text-faint)", maxWidth: 760 }}>
        Art: <code>ui/src/shell/cat/cat.png</code> ({SHEET.cellWidth}×{SHEET.cellHeight} cells, one row per move).
        Moves, timing and skills: <code>cat.json</code>. How to edit: <code>README.md</code> next to them.
      </p>
      <div style={{ display: "flex", gap: 12, alignItems: "center", marginBottom: 16, flexWrap: "wrap" }}>
        <label>
          Theme{" "}
          <Select value={theme} onChange={(v) => pick(v)}>
            {THEMES.map((t) => (
              <option key={t.id} value={t.id}>
                {t.name}
              </option>
            ))}
          </Select>
        </label>
        <label>
          <input type="checkbox" checked={flipped} onChange={(e) => setFlipped(e.target.checked)} /> Facing left
        </label>
        <label>
          Size{" "}
          <Select value={scale} onChange={(v) => setScale(Number(v))}>
            <option value={1}>100% (as in the app)</option>
            <option value={2}>200%</option>
            <option value={4}>400%</option>
          </Select>
        </label>
        <button type="button" onClick={() => setRun((r) => r + 1)}>
          Replay "once" moves
        </button>
      </div>

      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(170px, 1fr))", gap: 10 }}>
        {Object.values(MOVES).map((m) => (
          <div key={m.id} className="topbar" style={{ display: "block", padding: 8, borderRadius: 6 }}>
            <div style={{ display: "flex", justifyContent: "space-between", color: "var(--text-faint)", fontSize: 11 }}>
              <b style={{ color: "var(--text)" }}>{m.id}</b>
              <span>
                row {m.row} · {m.ms} ms{m.play === "once" ? ` · once${m.times ? ` ×${m.times}` : ""}` : ""}
                {m.hitEvery ? ` · hit /${m.hitEvery}` : ""}
              </span>
            </div>
            <div style={{ zoom: scale, width: "fit-content", margin: "6px auto 0" }}>
              <div className={flipped ? "cat-flip cat-flip--left" : "cat-flip"}>
                <Sprite>
                  <Frames key={`${m.id}-${run}`} sheet={sheet} move={m} flipped={flipped} />
                </Sprite>
              </div>
            </div>
          </div>
        ))}
      </div>

      <h3>Sheet</h3>
      <div style={{ display: "flex", gap: 8 }}>
        <div style={{ display: "flex", flexDirection: "column" }}>
          {sheet.cells.map((_, row) => (
            <div
              key={row}
              style={{ height: SHEET.cellHeight * ZOOM, display: "flex", alignItems: "center", color: "var(--text-faint)" }}
            >
              {row} {names.get(row) ?? "(glyph / unused)"}
            </div>
          ))}
        </div>
        <div
          style={{
            width: sheet.width * ZOOM,
            height: sheet.height * ZOOM,
            backgroundImage: `linear-gradient(to right, rgba(127,127,127,.35) 1px, transparent 1px), linear-gradient(to bottom, rgba(127,127,127,.35) 1px, transparent 1px), url(${sheet.url})`,
            backgroundSize: `${SHEET.cellWidth * ZOOM}px ${SHEET.cellHeight * ZOOM}px, ${SHEET.cellWidth * ZOOM}px ${SHEET.cellHeight * ZOOM}px, 100% 100%`,
            imageRendering: "pixelated",
            outline: "1px solid rgba(127,127,127,.35)",
          }}
        />
      </div>
    </div>
  );
}

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Preview />
  </StrictMode>,
);
