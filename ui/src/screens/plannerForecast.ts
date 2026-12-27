import type { ObjectRef, WorldPlanRequest, WorldPlanResult } from "../api/types";
import { xpOf, type RoutePart } from "./plannerRoute";

/** Checkpoints always use a single original run. Gross receipts and inputs cannot
 * reconstruct net balances (preservation, capped wallets and equipped items). */
export function forecastAt(parts: RoutePart[], through: number) {
  const lines = new Map<string, { item: ObjectRef;
    start: number; end: number; trail: { part: RoutePart; change: number; used: number; made: number; outside: number }[] }>();
  for (const part of parts) {
    for (const m of part.quote.ledger?.materials ?? []) {
      const start = m.start + (m.setAside ?? 0);
      const row = lines.get(m.item.id) ?? { item: m.item, start, end: start, trail: [] };
      if (part.index < through) row.end = start + m.change;
      row.trail.push({ part, change: m.change, made: m.made, used: m.used, outside: m.outside });
      lines.set(m.item.id, row);
    }
  }
  const selected = parts.slice(0, through).map(p => ({ ...p, ledger: p.quote.ledger }));
  return {
    items: [...lines.values()].sort((a, b) => Math.abs(b.end - b.start) - Math.abs(a.end - a.start) || a.item.name.localeCompare(b.item.name)),
    skills: xpOf(selected),
    hours: selected.reduce((sum, p) => sum + (p.ledger?.hours ?? 0), 0),
    incomplete: selected.some(p => !p.quote.note && !p.ledger),
  };
}

export function previewDelta(base: WorldPlanResult, candidate: WorldPlanResult) {
  if (!base.reached || !candidate.reached || base.bestHours == null || candidate.bestHours == null ||
      base.mode !== candidate.mode || base.snapshotTime !== candidate.snapshotTime) return;
  return (candidate.bestHours - base.bestHours) * (base.mode === "advance" ? 1 : -1);
}

export function withoutSupplyCombat(req: WorldPlanRequest): WorldPlanRequest {
  return { ...req, combatSuppliers: false, bestLoadout: undefined, alwaysBestLoadout: false };
}
