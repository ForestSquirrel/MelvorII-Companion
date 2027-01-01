// SPDX-License-Identifier: MIT
import type { OptimizeCandidate } from "../api/types";

const resources = [
  ["ammoPerHour", "ammo"],
  ["runesPerHour", "runes"],
  ["consumablesPerHour", "consumables"],
  ["foodPerHour", "food"],
  ["prayerPointsPerHour", "prayer points"],
] as const;

const difference = new Intl.NumberFormat("en-US", { maximumFractionDigits: 2 });
const smallDifference = new Intl.NumberFormat("en-US", { maximumSignificantDigits: 2 });

/** Arrows describe the tradeoff. The tooltip keeps the actual numerical sign. */
export function loadoutDelta(value: number, baseline: number | undefined, lowerIsBetter = false) {
  if (baseline == null) return;
  const delta = value - baseline;
  if (Math.abs(delta) < 1e-9) return;
  const sign = delta < 0 ? "−" : "+";
  const signed = (amount: number) => sign + (amount < 0.01 ? smallDifference : difference).format(amount);
  return {
    better: lowerIsBetter ? delta < 0 : delta > 0,
    change: signed(Math.abs(delta)),
    percent: baseline > 0 ? signed(100 * Math.abs(delta) / baseline) + "%" : undefined,
  };
}

function loadoutKey(c: OptimizeCandidate) {
  return JSON.stringify([
    c.stance.id, c.spell?.id, c.imbuement?.id, c.prayers.map(p => p.id).sort(),
    Object.entries(c.equipment).sort(), Object.entries(c.toolbelt).sort(),
  ]);
}

/** Keep the server's speed order, plus the cheapest competitive choice for each supply. */
export function loadoutResults(ranked: OptimizeCandidate[]) {
  const dungeon = ranked[0]?.dungeonsPerHour > 0;
  const seen = new Set<string>();
  const rows = ranked.flatMap(c => {
    const key = loadoutKey(c);
    if (seen.has(key)) return [];
    seen.add(key);
    const pace = dungeon ? c.dungeonsPerHour : c.killsPerHour;
    const costs = resources.map(([field, label]) => ({ label, amount: pace > 0 ? 100 * c[field] / pace : 0 }));
    return [{ key, c, pace, costs, savings: [] as string[] }];
  });
  const first = rows[0];
  if (!first || first.pace <= 0 || first.c.deathsPerHour > 0) return rows.slice(0, 3);

  const close = rows.filter(r => r.pace >= first.pace * 0.75 && r.c.deathsPerHour === 0);
  first.costs.forEach(({ amount, label }, i) => {
    if (amount <= 0) return;
    const best = close.reduce((a, b) => b.costs[i].amount < a.costs[i].amount ? b : a, first);
    const cost = best.costs[i].amount;
    if (cost > amount * 0.95) return;
    // Meals and charged items can be sparse. Require a gap larger than
    // twice the square-root count noise on a 100-kill (or run) comparison.
    // This is a display heuristic, not a confidence interval.
    if ((label === "food" || label === "consumables") && amount - cost <= 2 * Math.sqrt(amount + cost)) return;
    const percent = Math.min(99, Math.round(100 * (1 - cost / amount)));
    best.savings.push(cost === 0 ? "No " + label : "−" + percent + "% " + label);
  });
  return rows.filter((r, i) => i < 3 || r.savings.length > 0);
}
