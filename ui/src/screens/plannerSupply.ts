// SPDX-License-Identifier: MIT
import type { ObjectRef, PlanQuantity, WorldPlanRequest } from "../api/types";
import { freeInput, readyInputs, outputs, type RoutePart } from "./plannerRoute";

interface Lot {
  row: number;
  quantity: number;
}

export interface Allocation extends PlanQuantity {
  bank: number;
  protected: number;
  free: number;
  other: number;
  lots: Lot[];
}

/** Trace the selected example in time order. Matching identical copies FIFO
 * is only for navigation. It cannot change the run, its timings or its bill. */
export function supplyTree(part: RoutePart, request: WorldPlanRequest) {
  const opening = new Map(part.ledger?.materials.map(m => [m.item.id, m.start]));
  const produced = new Map<string, { first: number; lots: Lot[] }>();
  const linked = new Set<number>();
  const allowed = new Set(part.ledger?.materials.filter(m => freeInput(request, m)).map(m => m.item.id));
  const allocate = ({ item, quantity }: PlanQuantity, target = false, spent = quantity): Allocation => {
    const free = !target && allowed.has(item.id) ? quantity : 0;
    const bank = Math.min(quantity - free, Math.max(0, opening.get(item.id) ?? 0));
    // Trace every copy that must be present, but debit only expected use.
    opening.set(item.id, (opening.get(item.id) ?? 0) - Math.min(spent, bank));
    let debit = Math.max(0, spent - bank - free);
    const stock = produced.get(item.id);
    let other = quantity - free - bank;
    const lots: Lot[] = [];
    for (let i = stock?.first ?? 0; other > 1e-8 && stock && i < stock.lots.length; i++) {
      const lot = stock.lots[i];
      const used = Math.min(lot.quantity, other);
      lots.push({ row: lot.row, quantity: used });
      linked.add(lot.row);
      other -= used;
      const cost = Math.min(debit, used);
      lot.quantity -= cost;
      debit -= cost;
      if (lot.quantity < 1e-8) stock.first++;
    }
    return { item, quantity, free, bank, lots, protected: 0, other: other > 1e-8 ? other : 0 };
  };
  const costs = part.rows.map((step, row) => {
    const bill = readyInputs(step).map(q => allocate(q, false, q.spent));
    for (const { item, quantity } of outputs(step)) {
      if (!(quantity > 0)) continue;
      const stock = produced.get(item.id) ?? { first: 0, lots: [] };
      stock.lots.push({ row, quantity });
      produced.set(item.id, stock);
    }
    return bill;
  });
  const goal = part.inventory;
  let target: Allocation | undefined;
  if (goal) {
    const material = part.ledger?.materials.find(m => m.item.id === goal.item);
    const item: ObjectRef = material?.item ?? { type: "Item", id: goal.item, name: goal.name };
    if (!opening.has(item.id)) opening.set(item.id, goal.bank);
    const kept = Math.min(goal.protected, goal.target);
    target = { ...allocate({ item, quantity: goal.target - kept }, true), protected: kept, quantity: goal.target };
  }
  return { costs, target, roots: part.rows.map((_, i) => i).filter(i => !linked.has(i)) };
}
