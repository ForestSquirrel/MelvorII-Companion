// SPDX-License-Identifier: MIT
import type { CSSProperties, ReactNode } from "react";
import { GLYPHS, SHEET, type Move } from "./moves";
import type { Sheet } from "./sheet";

/** Cell size in sheet pixels = sprite units; each unit is drawn 2 px on screen. */
const W = SHEET.cellWidth;
const H = SHEET.cellHeight;
export const UNIT = 2;

/** One cell of the sheet at (x, y) in the sprite, with the theme accent and blinking lids drawn over it. */
function Cell({ sheet, row, col, x, y = 0 }: { sheet: Sheet; row: number; col: number; x: number; y?: number }) {
  const info = sheet.cells[row]?.[col];
  const ox = col * W;
  const oy = row * H;
  return (
    <svg x={x} y={y} width={W} height={H} viewBox={`${ox} ${oy} ${W} ${H}`}>
      <image href={sheet.url} width={sheet.width} height={sheet.height} style={{ imageRendering: "pixelated" }} />
      {info?.accents.map(([px, py]) => (
        <rect key={`a${px},${py}`} x={ox + px} y={oy + py} width={1} height={1} fill="currentColor" />
      ))}
      {info?.lids.map(([px, py, c]) => (
        <rect key={`l${px},${py}`} className="cat-lid" x={ox + px} y={oy + py} width={1} height={1} fill={c} />
      ))}
    </svg>
  );
}

/** A move's column sequence: with `hitEvery` the plain cycle repeated and the hit cycle last. */
function sequence(move: Move): { cols: number[]; ms: number } {
  if (!move.hitEvery || !move.hit) return { cols: move.frames, ms: move.ms };
  const cols: number[] = [];
  for (let i = 1; i < move.hitEvery; i += 1) cols.push(...move.frames);
  cols.push(...move.hit);
  return { cols, ms: move.ms * move.hitEvery };
}

/**
 * Cycles a move's cells with CSS: they sit side by side, one cell apart, and the strip slides one cell per step behind
 * the sprite's viewport, so exactly one is on screen. A "once" move gets its last cell again at the end, which the
 * animation stops on (fill forwards). Mount it with a new key to restart.
 */
export function Frames({ sheet, move, flipped = false }: { sheet: Sheet; move: Move; flipped?: boolean }) {
  const { cols, ms } = sequence(move);
  const n = cols.length;
  const once = move.play === "once";
  const shown = once ? [...cols, cols[n - 1]] : cols;
  const style = {
    "--strip": `${-n * W}px`,
    animationDuration: `${ms}ms`,
    animationTimingFunction: `steps(${n})`,
    animationIterationCount: once ? (move.times ?? 1) : "infinite",
    animationFillMode: once ? "forwards" : undefined,
  } as CSSProperties;
  const glyph = move.glyph ? GLYPHS[move.glyph] : undefined;
  const box = glyph ? sheet.cells[glyph.row]?.[glyph.col]?.bounds : null;
  return (
    <>
      <g className={n > 1 ? "cat-strip" : undefined} style={style}>
        {shown.map((col, i) => (
          <Cell key={i} sheet={sheet} row={move.row} col={col} x={i * W} />
        ))}
      </g>
      {glyph && box ? (
        // Only the glyph's own pixels, un-mirrored around its middle when the cat faces left.
        <g transform={flipped ? `translate(${2 * box.x + box.w} 0) scale(-1 1)` : undefined}>
          <g className="cat-glyph">
            <svg
              x={box.x}
              y={box.y}
              width={box.w}
              height={box.h}
              viewBox={`${glyph.col * W + box.x} ${glyph.row * H + box.y} ${box.w} ${box.h}`}
            >
              <image href={sheet.url} width={sheet.width} height={sheet.height} style={{ imageRendering: "pixelated" }} />
            </svg>
          </g>
        </g>
      ) : null}
    </>
  );
}

/** The cat's viewport: one cell, drawn at 2 px per unit. */
export function Sprite({ children, className }: { children: ReactNode; className?: string }) {
  return (
    <svg
      className={className ?? "cat-sprite"}
      viewBox={`0 0 ${W} ${H}`}
      width={W * UNIT}
      height={H * UNIT}
      shapeRendering="crispEdges"
      aria-hidden="true"
    >
      {children}
    </svg>
  );
}
