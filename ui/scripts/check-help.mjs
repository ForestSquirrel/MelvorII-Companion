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
for (const k of keys) {
  const e = en[k];
  if (!e || typeof e !== "object") continue;
  if (typeof e.hover === "string" && (e.hover.length > 100 || e.hover.includes("\n")))
    errors.push(`help/en.json: "${k}".hover must be one line of at most 100 characters (has ${e.hover.length})`);
  if (typeof e.tip === "string" && e.tip.length > 160)
    errors.push(`help/en.json: "${k}".tip has ${e.tip.length} characters (at most 160; put the rest in "more")`);
}
if (errors.length) {
  console.error(errors.join("\n"));
  process.exit(1);
}
console.log(`help: ${keys.length} entries, ${hooks.size} hooks, all matched`);
