// SPDX-License-Identifier: MIT
// Top bar cat consistency (run by `npm run build`): every cell cat.json points at is inside cat.png and not empty,
// and every move name it uses exists. See src/shell/cat/README.md.
import { readFileSync } from "node:fs";
import { inflateSync } from "node:zlib";

const dir = new URL("../src/shell/cat/", import.meta.url).pathname;
const cat = JSON.parse(readFileSync(dir + "cat.json", "utf8"));
const png = readFileSync(dir + "cat.png");

// Minimal PNG reader: 8-bit RGBA or RGB, not interlaced (what pixel editors save by default).
function decode(buf) {
  if (buf.readUInt32BE(12) !== 0x49484452) throw new Error("cat.png: not a PNG");
  const width = buf.readUInt32BE(16), height = buf.readUInt32BE(20);
  const depth = buf[24], type = buf[25], interlace = buf[28];
  const bpp = { 6: 4, 2: 3 }[type];
  if (depth !== 8 || !bpp || interlace) throw new Error(`cat.png: save it as 8-bit RGBA (got depth ${depth}, colour type ${type}, interlace ${interlace})`);
  const idat = [];
  for (let p = 8; p < buf.length; ) {
    const len = buf.readUInt32BE(p), t = buf.toString("ascii", p + 4, p + 8);
    if (t === "IDAT") idat.push(buf.subarray(p + 8, p + 8 + len));
    p += 12 + len;
  }
  const raw = inflateSync(Buffer.concat(idat));
  const stride = width * bpp, out = Buffer.alloc(width * height * 4), prev = Buffer.alloc(stride), cur = Buffer.alloc(stride);
  for (let y = 0; y < height; y++) {
    const f = raw[y * (stride + 1)];
    raw.copy(cur, 0, y * (stride + 1) + 1, (y + 1) * (stride + 1));
    for (let i = 0; i < stride; i++) {
      const a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
      const pa = Math.abs(b - c), pb = Math.abs(a - c), pc = Math.abs(a + b - 2 * c);
      cur[i] = (cur[i] + [0, a, b, (a + b) >> 1, pa <= pb && pa <= pc ? a : pb <= pc ? b : c][f]) & 255;
    }
    for (let x = 0; x < width; x++) {
      const o = (y * width + x) * 4;
      out[o] = cur[x * bpp]; out[o + 1] = cur[x * bpp + 1]; out[o + 2] = cur[x * bpp + 2];
      out[o + 3] = bpp === 4 ? cur[x * bpp + 3] : 255;
    }
    cur.copy(prev);
  }
  return { width, height, data: out };
}

const img = decode(png);
const W = cat.sheet.cellWidth, H = cat.sheet.cellHeight;
const rows = Math.floor(img.height / H), cols = Math.floor(img.width / W);
const errors = [];
if (img.width % W || img.height % H) errors.push(`cat.png is ${img.width}×${img.height}, not a whole number of ${W}×${H} cells`);
const empty = (r, c) => {
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if (img.data[((r * H + y) * img.width + c * W + x) * 4 + 3]) return false;
  return true;
};
const cell = (where, r, c) => {
  if (r >= rows || c >= cols) errors.push(`${where}: cell row ${r}, column ${c} is outside cat.png (${rows} rows × ${cols} columns)`);
  else if (empty(r, c)) errors.push(`${where}: cell row ${r}, column ${c} is empty`);
};
for (const [id, m] of Object.entries(cat.moves)) {
  for (const c of m.frames) cell(`moves.${id}.frames`, m.row, c);
  for (const c of m.hit ?? []) cell(`moves.${id}.hit`, m.row, c);
  if (m.glyph && !cat.glyphs[m.glyph]) errors.push(`moves.${id}: unknown glyph "${m.glyph}"`);
  if (m.hit && m.hit.length !== m.frames.length) errors.push(`moves.${id}: "hit" should have as many frames as "frames"`);
}
for (const [id, g] of Object.entries(cat.glyphs)) cell(`glyphs.${id}`, g.row, g.col);
const named = [
  ...cat.idle.map((p, i) => [`idle[${i}]`, p.move]),
  ...cat.breaks.map((p, i) => [`breaks[${i}]`, p.move]),
  ["sleep", cat.sleep.move], ["chase", cat.chase.move], ["wake", cat.wake], ["otherSkills", cat.otherSkills],
  ...Object.entries(cat.skills).map(([k, v]) => [`skills.${k}`, v]),
  ...Object.entries(cat.combatStyles).map(([k, v]) => [`combatStyles.${k}`, v]),
];
for (const [where, id] of named) if (!cat.moves[id]) errors.push(`${where}: no move "${id}"`);
if (!cat.moves.walk) errors.push(`moves: "walk" is required (the scene walks with it)`);
if (errors.length) {
  console.error(errors.map((e) => `cat: ${e}`).join("\n"));
  process.exit(1);
}
console.log(`cat: ${Object.keys(cat.moves).length} moves, ${rows}×${cols} cells, all present`);
