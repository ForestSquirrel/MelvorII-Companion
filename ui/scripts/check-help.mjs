// SPDX-License-Identifier: MIT
// Help text consistency (run by `npm run build`): every data-help="key" in the UI has an entry in src/help/en.json,
// and every entry has a hook (or its own "target"). Template-literal hooks (data-help={`nav.${id}`}) cover their prefix.
import { readFileSync, readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";

const root = new URL("../src/", import.meta.url).pathname;
const files = [];
(function walk(dir) {
  for (const f of readdirSync(dir)) {
    const p = join(dir, f);
    if (statSync(p).isDirectory()) { if (f !== "help") walk(p); } // help/ documents the syntax itself
    else if (/\.tsx?$/.test(f)) files.push(p);
  }
})(root);

const hooks = new Map(); // key → file
const prefixes = [];
for (const f of files) {
  const src = readFileSync(f, "utf8");
  for (const m of src.matchAll(/data-help="([^"]+)"/g)) hooks.set(m[1], relative(root, f));
  for (const m of src.matchAll(/data-help=\{`([^`$]*)\$\{/g)) prefixes.push(m[1]);
}

const en = JSON.parse(readFileSync(join(root, "help/en.json"), "utf8"));
const keys = Object.keys(en).filter((k) => !k.startsWith("$"));
const errors = [];
for (const [k, f] of hooks) if (!(k in en)) errors.push(`${f}: data-help="${k}" has no entry in help/en.json`);
for (const k of keys) {
  const e = en[k];
  const hasTarget = e && typeof e === "object" && typeof e.target === "string";
  if (!hasTarget && !hooks.has(k) && !prefixes.some((p) => k.startsWith(p)))
    errors.push(`help/en.json: "${k}" points at nothing (no data-help="${k}" in the UI and no "target")`);
}
// Field rules (HELP_REVAMP.md §5).
const TIP_MAX = 160;
const HOVER_MAX = 100;
const screens = en.$screens ?? {};
for (const [id, sc] of Object.entries(screens))
  if (!sc || typeof sc.about !== "string" || !sc.about.trim()) errors.push(`help/en.json: "$screens.${id}" has no "about"`);
const stats = new Map(); // screen → { basic, advanced, hover }
const stat = (id) => stats.get(id) ?? stats.set(id, { basic: 0, advanced: 0 }).get(id);
let hoverOnly = 0;
for (const k of keys) {
  let e = en[k];
  if (e === null) continue;
  if (typeof e === "string") e = { text: e };
  if (typeof e.hover === "string" && (e.hover.length > HOVER_MAX || e.hover.includes("\n")))
    errors.push(`help/en.json: "${k}".hover must be one line of at most ${HOVER_MAX} characters (has ${e.hover.length})`);
  if (typeof e.tip === "string" && e.tip.length > TIP_MAX)
    errors.push(`help/en.json: "${k}".tip has ${e.tip.length} characters (at most ${TIP_MAX}; put the rest in "more")`);
  if (typeof e.text === "string" && e.text.length > TIP_MAX)
    errors.push(`help/en.json: "${k}".text has ${e.text.length} characters: split it into "tip" (at most ${TIP_MAX}) and "more"`);
  if (e.level !== undefined && e.level !== "basic" && e.level !== "advanced") errors.push(`help/en.json: "${k}".level must be basic or advanced`);
  const hasTip = typeof e.tip === "string" || typeof e.text === "string";
  if (hasTip && !e.screen) errors.push(`help/en.json: "${k}" has a tip but no "screen"`);
  else if (e.screen && !(e.screen in screens)) errors.push(`help/en.json: "${k}".screen "${e.screen}" is not in $screens`);
  if (hasTip && e.screen) stat(e.screen)[e.level === "advanced" ? "advanced" : "basic"]++;
  else if (e.hover) hoverOnly++;
}

// Coverage: every screen of the router (ScreenId in shell/AppShell.tsx) should have a guide and a few basic tips.
const warnings = [];
const shell = readFileSync(join(root, "shell/AppShell.tsx"), "utf8");
const routed = [...(/export type ScreenId =([^;]+);/.exec(shell)?.[1] ?? "").matchAll(/"([^"]+)"/g)].map((m) => m[1]);
const ids = [...new Set([...routed, ...Object.keys(screens)])];
const table = ["help: screen        about  basic  advanced"];
for (const id of ids) {
  const s = stats.get(id) ?? { basic: 0, advanced: 0 };
  const warn = [];
  if (!(id in screens)) warn.push("no $screens entry");
  if (s.basic < 3) warn.push("fewer than 3 basic tips");
  if (s.basic > 12) warn.push("more than 12 basic tips: move some to advanced");
  if (!routed.includes(id)) warn.push("not a screen of the router");
  warnings.push(...warn.map((w) => `${id}: ${w}`));
  table.push(`      ${id.padEnd(13)} ${(id in screens ? "yes" : "no").padEnd(6)} ${String(s.basic).padStart(5)} ${String(s.advanced).padStart(9)}${warn.length ? "   ← warn" : ""}`);
}
table.push(`      (hover-only entries: ${hoverOnly})`);

if (errors.length) {
  console.error(errors.join("\n"));
  process.exit(1);
}
console.log(table.join("\n"));
for (const w of warnings) console.warn(`help: warning: ${w}`);
console.log(`help: ${keys.length} entries, ${hooks.size} hooks, all matched`);
