// SPDX-License-Identifier: MIT
import type { Price } from "../api/types";

// Match ExperienceTable. Higher levels are XP targets only.
export const SKILL_CAP = 99;
export const VIRTUAL_CAP = 120;

export function formatLevel(level?: number | null): string {
  return level == null ? "—" : level > SKILL_CAP ? `virtual ${level}` : String(level);
}

export function formatLevelRange(from?: number | null, to?: number | null): string {
  if (from == null || to == null) return formatLevel(to);
  return from === to ? formatLevel(to) : `${from} → ${to}${to > SKILL_CAP ? " (virtual)" : ""}`;
}

export function formatNumber(value: number): string {
  return value.toLocaleString();
}

export function formatPrice(price: Price | undefined): string {
  if (!price) return "Not sold";
  return `${formatNumber(price.amount)} ${price.currency.name}`;
}

export function formatChance(chance: number): string {
  const percent = chance * 100;
  if (percent >= 10) return `${Math.round(percent)}%`;
  return `${percent.toFixed(1)}%`;
}

/**
 * A probability in [0, 1] as a percentage, keeping the tail visible (small values keep
 * significant digits, near-100% doesn't collapse to "100%"). Used for cumulative pet odds.
 */
export function formatProbability(p: number): string {
  if (!Number.isFinite(p)) return "—";
  const v = p * 100;
  if (v <= 0) return "0%";
  if (v >= 99.9995) return "≈100%";
  if (v < 0.0005) return "≈0%";
  if (v < 0.1) return `${v.toPrecision(2)}%`; // 0.034%
  if (v < 1) return `${v.toFixed(2)}%`; // 0.34%
  if (v < 99.95) return `${v.toFixed(1)}%`; // 36.8%
  return `${v.toFixed(2)}%`; // 99.97%
}

export function formatOwned(owned: number | undefined): string {
  return owned === undefined ? "—" : formatNumber(owned);
}

export function formatFound(found: boolean | undefined): string {
  if (found === undefined) return "Unknown";
  return found ? "Found" : "Not found";
}

/** "3 min ago", "2 h ago", "5 days ago"; falls back to the date for anything older than 30 days. */
export function formatRelativeTime(iso: string, now: Date = new Date()): string {
  const then = new Date(iso);
  const seconds = Math.round((now.getTime() - then.getTime()) / 1000);
  if (Number.isNaN(seconds)) return "unknown";
  if (seconds < 45) return "just now";
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  const days = Math.round(hours / 24);
  if (days <= 30) return `${days} day${days === 1 ? "" : "s"} ago`;
  return then.toLocaleDateString();
}

/** Hours as "25 min", "3.2 h" or "4.5 d". */
export function formatHours(h: number): string {
  return h < 1 ? `${Math.max(1, Math.round(h * 60))} min` : h < 48 ? `${h.toFixed(1)} h` : `${(h / 24).toFixed(1)} d`;
}
