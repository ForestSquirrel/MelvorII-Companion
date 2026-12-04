import { api, ApiError } from "../api/client";
import type { HelpEntryRaw } from "../api/types";

export type HelpSide = "top" | "bottom" | "left" | "right";

/** One help bubble: the element(s) it points at (a CSS selector) and its text. */
export interface HelpEntry {
  key: string;
  target: string;
  title?: string;
  text: string;
  side?: HelpSide;
}

export interface HelpText {
  entries: HelpEntry[];
  /** Problems an editor of the help files should see (a broken override, a bad entry). */
  problems: string[];
}

type RawFile = Record<string, HelpEntryRaw>;

// Built-in help text, one file per language (./en.json, ./de.json, …), bundled into the app.
const BUNDLED: Record<string, RawFile> = Object.fromEntries(
  Object.entries(import.meta.glob<RawFile>("./*.json", { eager: true, import: "default" })).map(([path, file]) => [
    path.replace(/^\.\//, "").replace(/\.json$/, "").toLowerCase(),
    file,
  ]),
);

const SIDES = new Set<string>(["top", "bottom", "left", "right"]);

/** The UI language: the browser's ("de-AT" → "de"). English is always the base. */
export function helpLanguage(): string {
  return (navigator.language || "en").split("-")[0].toLowerCase();
}

/**
 * Layers one help file over the entries so far. Keys starting with "$" are comments. An entry may be just its text, or
 * { text, title, target, side }; fields left out keep the earlier layer's value; null removes the entry. Without a
 * target an entry points at [data-help="<key>"].
 */
function apply(into: Map<string, Partial<HelpEntry>>, file: RawFile, source: string, problems: string[]) {
  for (const [key, raw] of Object.entries(file)) {
    if (key.startsWith("$")) continue;
    if (raw === null) {
      into.delete(key);
      continue;
    }
    if (typeof raw === "string") {
      into.set(key, { ...into.get(key), text: raw });
      continue;
    }
    if (typeof raw !== "object" || Array.isArray(raw)) {
      problems.push(`${source}: "${key}" should be text or { "text": … }.`);
      continue;
    }
    if (raw.side !== undefined && !SIDES.has(raw.side)) problems.push(`${source}: "${key}" has side "${raw.side}" (use top, bottom, left or right).`);
    const next = { ...into.get(key) };
    if (typeof raw.text === "string") next.text = raw.text;
    if (typeof raw.title === "string") next.title = raw.title;
    if (typeof raw.target === "string") next.target = raw.target;
    if (raw.side && SIDES.has(raw.side)) next.side = raw.side;
    into.set(key, next);
  }
}

async function override(lang: string, problems: string[]): Promise<{ file: RawFile; path: string } | undefined> {
  try {
    const o = await api.helpOverride(lang);
    return { file: o.entries, path: o.path };
  } catch (e) {
    // 404: no override. No host (mock mode) or too slow: nothing to read. A broken file: tell the editor.
    if (e instanceof ApiError && e.status === 400) problems.push(e.message);
    return undefined;
  }
}

function finish(merged: Map<string, Partial<HelpEntry>>, problems: string[]): HelpText {
  const entries: HelpEntry[] = [];
  for (const [key, e] of merged) {
    if (!e.text) {
      problems.push(`"${key}" has no text.`);
      continue;
    }
    entries.push({ key, target: e.target ?? `[data-help="${key}"]`, title: e.title, text: e.text, side: e.side });
  }
  return { entries, problems };
}

function bundledLayers(lang: string, problems: string[]) {
  const merged = new Map<string, Partial<HelpEntry>>();
  for (const l of lang === "en" ? ["en"] : ["en", lang]) if (BUNDLED[l]) apply(merged, BUNDLED[l], `built-in ${l}.json`, problems);
  return merged;
}

/** The built-in help text only, at once (shown while the overrides load). */
export function bundledHelp(lang = helpLanguage()): HelpText {
  const problems: string[] = [];
  return finish(bundledLayers(lang, problems), problems);
}

/**
 * The help text for the UI language: built-in English, then the built-in translation, then the user's
 * help.en.json and help.<lang>.json (next to settings.json or the exe). Read each time Help opens, so edits to an
 * override show without a restart.
 */
export async function loadHelp(lang = helpLanguage()): Promise<HelpText> {
  const problems: string[] = [];
  const merged = bundledLayers(lang, problems);
  const overrides = await Promise.all((lang === "en" ? ["en"] : ["en", lang]).map((l) => override(l, problems)));
  for (const o of overrides) if (o) apply(merged, o.file, o.path, problems);
  return finish(merged, problems);
}
