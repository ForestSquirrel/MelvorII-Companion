import type { Price } from "../api/types";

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
