/**
 * Loads cat.png once and reads what the renderer needs from its pixels, per cell:
 * - lids: open eyes (eye-colour pixels with another eye pixel directly above or below, i.e. the 1×2 eyes) — a
 *   blink covers them with the colour just left of the eye; closed eyes (1-tall lines, single pixels) don't blink;
 * - accents: accent-colour pixels (magenta), redrawn in the theme's accent;
 * - bounds: the box of non-transparent pixels (glyphs are drawn and un-mirrored by it).
 */
import { useEffect, useState } from "react";
import sheetUrl from "./cat.png";
import { SHEET } from "./moves";

export type Pixel = readonly [number, number];

export interface CellInfo {
  lids: (readonly [number, number, string])[];
  accents: Pixel[];
  bounds: { x: number; y: number; w: number; h: number } | null;
}

export interface Sheet {
  url: string;
  width: number;
  height: number;
  /** cells[row][col] */
  cells: CellInfo[][];
}

const W = SHEET.cellWidth;
const H = SHEET.cellHeight;

function rgb(hex: string): [number, number, number] {
  return [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16)) as [number, number, number];
}

function analyse(data: ImageData): CellInfo[][] {
  const eye = rgb(SHEET.eyeColour);
  const accent = rgb(SHEET.accentColour);
  const at = (x: number, y: number) => (y * data.width + x) * 4;
  const is = (x: number, y: number, [r, g, b]: number[]) => {
    if (x < 0 || y < 0 || x >= data.width || y >= data.height) return false;
    const i = at(x, y);
    return data.data[i + 3] > 0 && data.data[i] === r && data.data[i + 1] === g && data.data[i + 2] === b;
  };
  const colourAt = (x: number, y: number) => {
    const i = at(x, y);
    if (data.data[i + 3] === 0) return null;
    return `rgb(${data.data[i]},${data.data[i + 1]},${data.data[i + 2]})`;
  };
  const rows: CellInfo[][] = [];
  for (let row = 0; row * H < data.height; row += 1) {
    const cols: CellInfo[] = [];
    for (let col = 0; col * W < data.width; col += 1) {
      const info: CellInfo = { lids: [], accents: [], bounds: null };
      let x0 = W, y0 = H, x1 = -1, y1 = -1;
      for (let y = 0; y < H; y += 1) {
        for (let x = 0; x < W; x += 1) {
          const sx = col * W + x;
          const sy = row * H + y;
          if (data.data[at(sx, sy) + 3] === 0) continue;
          x0 = Math.min(x0, x);
          y0 = Math.min(y0, y);
          x1 = Math.max(x1, x);
          y1 = Math.max(y1, y);
          if (is(sx, sy, accent)) info.accents.push([x, y]);
          if (is(sx, sy, eye) && (is(sx, sy - 1, eye) || is(sx, sy + 1, eye))) {
            const lid =
              (x > 0 && !is(sx - 1, sy, eye) && colourAt(sx - 1, sy)) ||
              (x < W - 1 && !is(sx + 1, sy, eye) && colourAt(sx + 1, sy)) ||
              SHEET.eyeColour;
            info.lids.push([x, y, lid]);
          }
        }
      }
      if (x1 >= 0) info.bounds = { x: x0, y: y0, w: x1 - x0 + 1, h: y1 - y0 + 1 };
      cols.push(info);
    }
    rows.push(cols);
  }
  return rows;
}

let loaded: Sheet | null = null;
let loading: Promise<Sheet> | null = null;

export function loadSheet(): Promise<Sheet> {
  loading ??= new Promise<Sheet>((resolve, reject) => {
    const img = new Image();
    img.onload = () => {
      const canvas = document.createElement("canvas");
      canvas.width = img.naturalWidth;
      canvas.height = img.naturalHeight;
      const ctx = canvas.getContext("2d", { willReadFrequently: true });
      if (!ctx) {
        reject(new Error("cat.png: no 2D canvas"));
        return;
      }
      ctx.drawImage(img, 0, 0);
      const data = ctx.getImageData(0, 0, canvas.width, canvas.height);
      loaded = { url: sheetUrl, width: canvas.width, height: canvas.height, cells: analyse(data) };
      resolve(loaded);
    };
    img.onerror = () => reject(new Error("cat.png failed to load"));
    img.src = sheetUrl;
  });
  return loading;
}

/** The analysed sheet, or null for the few ms until it has loaded (the cat just isn't drawn yet). */
export function useCatSheet(): Sheet | null {
  const [sheet, setSheet] = useState(loaded);
  useEffect(() => {
    if (sheet) return;
    let live = true;
    loadSheet().then(
      (s) => live && setSheet(s),
      (e: unknown) => console.error(e),
    );
    return () => {
      live = false;
    };
  }, [sheet]);
  return sheet;
}
