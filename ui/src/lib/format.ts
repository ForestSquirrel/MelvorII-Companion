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
