// SPDX-License-Identifier: MIT
import { api, ApiError } from "../api/client";
import type { HelpEntryRaw, HelpScreenRaw } from "../api/types";

export type HelpSide = "top" | "bottom" | "left" | "right";
export type HelpLevel = "basic" | "advanced";

/**
 * One help entry: the element(s) it points at (a CSS selector) and its text. `hover` is the one-line hint shown on
 * hover / keyboard focus (no help mode needed); `tip` is the help-mode bubble and `more` its longer explanation. An
 * entry with only `hover` never shows in help mode.
 */
export interface HelpEntry {
  key: string;
  target: string;
  title?: string;
  hover?: string;
  tip?: string;
  more?: string;
  screen?: string;
  level: HelpLevel;
  side?: HelpSide;
}

/** A screen's guide ($screens.<id> in the help files). */
export interface HelpScreen {
  id: string;
  title?: string;
  about?: string;
}

export interface HelpText {
  entries: HelpEntry[];
  screens: Record<string, HelpScreen>;
  /** Problems an editor of the help files should see (a broken override, a bad entry). */
  problems: string[];
}

type RawFile = Record<string, HelpEntryRaw>;
type Layered = { entries: Map<string, Partial<HelpEntry>>; screens: Map<string, HelpScreen> };

// Built-in help text, one file per language (./en.json, ./de.json, …), bundled into the app.
const BUNDLED: Record<string, RawFile> = Object.fromEntries(
  Object.entries(import.meta.glob<RawFile>("./*.json", { eager: true, import: "default" })).map(([path, file]) => [
    path.replace(/^\.\//, "").replace(/\.json$/, "").toLowerCase(),
    file,
  ]),
);

const SIDES = new Set<string>(["top", "bottom", "left", "right"]);
const LEVELS = new Set<string>(["basic", "advanced"]);
export const TIP_MAX = 160;
export const HOVER_MAX = 100;

/** The UI language: the browser's ("de-AT" → "de"). English is always the base. */
export function helpLanguage(): string {
  return (navigator.language || "en").split("-")[0].toLowerCase();
}

/**
 * The old single `text` field as tip + more: short text is all tip; longer text gives its first sentence to the tip
 * and the rest to more.
 */
export function splitText(text: string): { tip: string; more?: string } {
  if (text.length <= TIP_MAX) return { tip: text };
  const m = /^([\s\S]+?[.!?])\s+([\s\S]+)$/.exec(text);
  return m ? { tip: m[1], more: m[2] } : { tip: text };
}

/** Layers a file's "$screens" over the screens so far: fields left out keep the earlier value, null removes one. */
function applyScreens(into: Map<string, HelpScreen>, raw: unknown, source: string, problems: string[]) {
  if (raw === undefined) return;
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
    problems.push(`${source}: "$screens" should be { "<screen>": { "title": …, "about": … } }.`);
    return;
  }
  for (const [id, s] of Object.entries(raw as Record<string, HelpScreenRaw>)) {
    if (s === null) {
      into.delete(id);
      continue;
    }
    if (typeof s !== "object" || Array.isArray(s)) {
      problems.push(`${source}: "$screens.${id}" should be { "title": …, "about": … }.`);
      continue;
    }
    const next = { ...into.get(id), id };
    if (typeof s.title === "string") next.title = s.title;
    if (typeof s.about === "string") next.about = s.about;
    into.set(id, next);
  }
}

/**
 * Layers one help file over the entries so far. Keys starting with "$" are comments ("$screens" holds the screen
 * guides). An entry may be just its text, or { hover, tip, more, title, screen, level, target, side, text }; fields
 * left out keep the earlier layer's value; null removes the entry. `text` (the old format) sets tip and more at once.
 * Without a target an entry points at [data-help="<key>"].
 */
function apply(into: Layered, file: RawFile, source: string, problems: string[]) {
  applyScreens(into.screens, (file as Record<string, unknown>).$screens, source, problems);
  for (const [key, raw] of Object.entries(file)) {
    if (key.startsWith("$")) continue;
    if (raw === null) {
      into.entries.delete(key);
      continue;
    }
    if (typeof raw === "string") {
      into.entries.set(key, { ...into.entries.get(key), ...splitText(raw) });
      continue;
    }
    if (typeof raw !== "object" || Array.isArray(raw)) {
      problems.push(`${source}: "${key}" should be text or { "tip": … }.`);
      continue;
    }
    if (raw.side !== undefined && !SIDES.has(raw.side)) problems.push(`${source}: "${key}" has side "${raw.side}" (use top, bottom, left or right).`);
    if (raw.level !== undefined && !LEVELS.has(raw.level)) problems.push(`${source}: "${key}" has level "${raw.level}" (use basic or advanced).`);
    const next = { ...into.entries.get(key) };
    if (typeof raw.text === "string") {
      const t = splitText(raw.text);
      next.tip = t.tip;
      next.more = t.more;
    }
    if (typeof raw.tip === "string") next.tip = raw.tip;
    if (typeof raw.more === "string") next.more = raw.more;
    if (typeof raw.hover === "string") next.hover = raw.hover;
    if (typeof raw.title === "string") next.title = raw.title;
    if (typeof raw.screen === "string") next.screen = raw.screen;
    if (typeof raw.target === "string") next.target = raw.target;
    if (raw.side && SIDES.has(raw.side)) next.side = raw.side;
    if (raw.level && LEVELS.has(raw.level)) next.level = raw.level;
    into.entries.set(key, next);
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

function finish(merged: Layered, problems: string[]): HelpText {
  const entries: HelpEntry[] = [];
  for (const [key, e] of merged.entries) {
    if (!e.tip && !e.hover) {
      problems.push(`"${key}" has no text (give it a "tip" or a "hover").`);
      continue;
    }
    entries.push({
      key,
      target: e.target ?? `[data-help="${key}"]`,
      title: e.title,
      hover: e.hover,
      tip: e.tip,
      more: e.more,
      screen: e.screen,
      level: e.level ?? "basic",
      side: e.side,
    });
  }
  return { entries, screens: Object.fromEntries(merged.screens), problems };
}

function bundledLayers(lang: string, problems: string[]): Layered {
  const merged: Layered = { entries: new Map(), screens: new Map() };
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
