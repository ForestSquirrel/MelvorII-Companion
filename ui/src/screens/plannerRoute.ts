// SPDX-License-Identifier: MIT
import type { ObjectRef, PlanGoal, PlanQuantity, PlanShopping, PlanSkillChange, WorldLedger,
  WorldMaterial, WorldPart, WorldPlanRequest, WorldPlanResult, WorldProductionStep, WorldSequenceGoal, WorldStretch, WorldTrack } from "../api/types";
import type { PlanTab } from "../data/planStore";
import type { TabStats } from "./plannerLogic";

/** A part in the host's order, including preparatory work before the goal tabs.
 * Never flatten by row ID. Two runs of the same row can have different bills. */
export interface RoutePart {
  index: number;
  number?: number;
  goal?: PlanGoal;
  question?: WorldSequenceGoal;
  tabId: string;
  title: string;
  quote: WorldPart;
  hours?: number;
  rows: WorldStretch[];
  ledger?: WorldLedger;
  shopping: PlanShopping[];
  current: boolean;
  done: boolean;
  waiting?: string;
  inventory?: { item: string; name: string; target: number; bank: number; protected: number };
  fraction?: number;
  updated: boolean;
  truncated: boolean;
}

export interface PlannerRoute {
  parts: RoutePart[];
  owners: Map<string, Set<number>>;
  result: WorldPlanResult;
  request: WorldPlanRequest;
  track?: WorldTrack;
  active?: RoutePart;
  shared: number;
  remaining: boolean;
}

export function inputs(s: WorldStretch): PlanQuantity[] {
  return s.equipItems ?? s.payment ?? s.production?.supplies ?? s.work?.inputs ?? s.fight?.supplies ?? s.loot?.supplies ?? [];
}

// A recipe checks stock before rolling preservation. Keep that requirement
// separate from the debit, including ingredients preserved on every action.
const whole = (value: number) => Math.max(0, Math.ceil(value - 1e-9));
function readyBill(costs: PlanQuantity[], required: PlanQuantity[] = []) {
  const lines = new Map<string, PlanQuantity & { spent: number }>();
  for (const { item, quantity } of costs) {
    const spent = (lines.get(item.id)?.spent ?? 0) + quantity;
    lines.set(item.id, { item, spent, quantity: whole(spent) });
  }
  for (const { item, quantity } of required) {
    const spent = lines.get(item.id)?.spent ?? 0;
    lines.set(item.id, { item, spent, quantity: whole(Math.max(quantity, spent)) });
  }
  return [...lines.values()].filter(q => q.quantity > 0);
}

export function productionBill(step: WorldProductionStep) {
  const hunt = step.hunt;
  return readyBill(step.supplies, hunt?.trap && hunt.requiredTraps > 0
    ? [...(step.requiredIngredients ?? []), { item: hunt.trap, quantity: hunt.requiredTraps }] : step.requiredIngredients);
}

export function readyInputs(step: WorldStretch) {
  return step.production ? productionBill(step.production) : readyBill(inputs(step));
}

export function outputs(s: WorldStretch): PlanQuantity[] {
  if (s.outside) return [s.outside];
  return s.production?.products ?? s.work?.outputs ?? s.fight?.drops ?? (s.loot ? [s.loot.target, ...s.loot.otherDrops] : []);
}

export function stepProduct(step: WorldStretch) {
  const products = outputs(step);
  return (products.find(p => p.item.id === step.work?.supplyItem) ?? products[0])?.item;
}

/** Prefer the activity over incidental loot. Older saved plans may only have a bill. */
export function stepIcon(step: WorldStretch, lookup: (id: string) => string | undefined) {
  const target = step.work?.supplyItem ?? ((step.kind === "equip" || step.kind === "wait") ? step.rowId : undefined);
  return step.work?.enemy?.icon ?? step.equipItems?.[0]?.item.icon ?? step.actionIcon ??
    step.outside?.item.icon ?? (target ? lookup(target) : undefined) ?? stepProduct(step)?.icon ??
    (step.kind === "manual" ? step.production?.supplies[0]?.item.icon : undefined);
}

export function activity(s: WorldStretch): string {
  return s.name ?? s.work?.enemy?.name ?? s.rowId ?? (s.kind === "idle" ? "Wait" : "Continue");
}

export function quotedPart(result: WorldPlanResult): WorldPart {
  return {
    ...result,
    skill: result.skill ?? result.mode, skillName: result.skillName ?? "Plan",
    fromLevel: result.fromLevel ?? 0, targetLevel: result.targetLevel ?? 0, startHours: 0,
    // In a time window bestHours measures the benefit, not the length of the route.
    hours: result.mode === "advance" ? result.ledger?.hours ?? result.horizonHours : result.bestHours,
  };
}

function fractionOf(index: number, part: WorldPart, track: WorldTrack | undefined, current: boolean) {
  if (!track?.tracking) return;
  const list = track.sequence ?? track.levelList;
  const row = list?.goals[index];
  const combat = row?.combat ?? (current ? track.combat : undefined);
  const production = row?.production ?? (current ? track.production : undefined);
  const drops = row?.targetDrops ?? (current ? track.targetDrops : undefined);
  if (combat?.target) return combat.done / combat.target;
  if (production?.target) return production.done / production.target;
  if (drops) return (row?.dropsDone ?? track.dropsDone ?? 0) / drops;
  if (row && part.targetLevel > part.fromLevel)
    return (row.level - part.fromLevel) / (part.targetLevel - part.fromLevel);
  if (current && part.hours && track.planHours != null) return 1 - track.planHours / part.hours;
}

function titleOf(part: WorldPart) {
  if (part.note) return part.note;
  if (part.production?.sale) return "Sell " + part.production.name;
  if (part.production?.guild) return part.production.guild.label;
  if (part.production) return part.production.name;
  if (part.targetLevel) return part.skillName + " → " + part.targetLevel;
  return part.skillName;
}

export function plannerRoute(request: WorldPlanRequest, result: WorldPlanResult, goals: PlanGoal[],
    last?: WorldTrack, original = false): PlannerRoute {
  const track = result.trackingId && last?.trackingId === result.trackingId ? last : undefined;
  const quotes = result.parts ?? [quotedPart(result)];
  const shared = quotes.filter(p => p.sharedFor?.length).length;
  const position = (track?.sequence ?? track?.levelList)?.position ?? 1;
  const complete = track?.status === "complete";
  const remaining = !original && !!track?.tracking && (complete || !!track.remaining || position > 1 || !!track.saves);
  const rows = quotes.map(() => [] as WorldStretch[]);
  for (const stretch of result.stretches) rows[(stretch.goalNumber ?? 1) - 1]?.push(stretch);
  const parts: RoutePart[] = quotes.map((quote, index) => {
    const number = index < shared ? undefined : index + 1 - shared;
    const goal = number && goals[number - 1] || undefined;
    const question = number && request.sequence?.[number - 1] || undefined;
    const current = !!track?.tracking && !complete && position === index + 1;
    const done = !!track?.tracking && (complete || index + 1 < position);
    const omit = remaining && done;
    const progress = done ? 1 : request.mode === "advance" ? undefined : fractionOf(index, quote, track, current);
    const active = remaining && current;
    const replay = active ? track?.remaining : undefined;
    const waiting = active && (track?.status === "waiting for source" || track?.status === "waiting for sale")
      ? track.why || "Following is waiting for this step to become available." : undefined;
    const item = (active && track?.production) || quote.production;
    let inventory: RoutePart["inventory"];
    if (!omit && item?.item && !item.sale) {
      // Protected copies count towards an inventory goal, but can never be
      // allocated to a recipe. A from-scratch goal only counts new finds.
      const kept = item.fromScratch ? 0 : (active ? track : result)?.reservedBank?.[item.item] ?? 0;
      inventory = {
        item: item.item, name: item.name, target: Math.max(0, item.target - (item.fromScratch ? item.done : 0)),
        bank: item.fromScratch ? 0 : Math.max(0, item.done - kept), protected: kept,
      };
    }
    const title = titleOf(quote);
    return {
      index, number, goal, question, quote, title, inventory, waiting,
      tabId: goal?.group ?? goal?.id ?? (number ? "goal-" + number : "shared-" + index),
      hours: omit || quote.note ? 0 : active ? track?.planHours ?? undefined : quote.hours ?? undefined,
      rows: omit || waiting ? [] : replay?.stretches ?? rows[index],
      ledger: omit || waiting ? undefined : replay?.ledger ?? quote.ledger,
      shopping: omit || waiting ? [] : active ? track?.shopping ?? [] : quote.shopping ?? [],
      current, done, updated: !!replay, fraction: progress == null ? undefined : Math.max(0, Math.min(1, progress)),
      truncated: replay?.moreSteps ?? !!(result.slayer?.moreSteps || quote.production?.passiveXp?.truncated),
    };
  });
  // A single tab shows its own amounts and links to every other goal
  // needing the same material. Build the links once for the whole plan.
  const owners = new Map<string, Set<number>>();
  for (const p of parts) {
    const need = (id: string) => {
      const numbers = owners.get(id) ?? new Set<number>();
      if (p.number) numbers.add(p.number);
      else p.quote.sharedFor?.forEach(n => numbers.add(n));
      owners.set(id, numbers);
    };
    if (p.inventory) need(p.inventory.item);
    for (const line of p.ledger?.materials ?? []) if (line.used > 0) need(line.item.id);
  }
  return { request, result, track, shared, parts, owners, active: parts.find(p => p.current), remaining };
}

export function tabProgress(tab: PlanTab, route?: PlannerRoute): TabStats {
  const parts = route?.parts.filter(p => p.tabId === tab.id) ?? [];
  const hours = timeOf(parts);
  const basis = parts.reduce((h, p) => h + (p.quote.hours ?? 0), 0);
  const weighed = parts.reduce((h, p) => h + (p.fraction ?? 0) * (p.quote.hours ?? 0), 0);
  return { planned: !!parts.length, hours, now: parts.some(p => p.current), stuck: parts.some(p => p.waiting || !p.quote.reached),
    fraction: parts.some(p => p.fraction != null)
      ? basis ? weighed / basis : parts.reduce((sum, p) => sum + (p.fraction ?? 0), 0) / parts.length
      : undefined };
}

export function timeOf(parts: RoutePart[]) {
  return parts.every(p => p.hours != null) ? parts.reduce((sum, p) => sum + p.hours!, 0) : undefined;
}

export function xpOf(parts: RoutePart[]) {
  const xp = new Map<string, PlanSkillChange>();
  for (const { ledger } of parts) {
    if (!ledger) continue;
    for (const change of [...ledger.skills, ...ledger.techniques]) {
      const first = xp.get(change.skill.id);
      if (first) {
        first.xpGained += change.xpGained;
        first.toLevel = change.toLevel;
      } else xp.set(change.skill.id, { ...change });
    }
  }
  return [...xp.values()];
}

export function shoppingOf(parts: RoutePart[]) {
  const result = new Map<string, PlanShopping>();
  for (const p of parts) for (const line of p.shopping) {
    const before = result.get(line.item.id);
    result.set(line.item.id, before ? {
      ...line, quantity: before.quantity + line.quantity,
      hours: before.hours != null && line.hours != null ? before.hours + line.hours : undefined,
    } : line);
  }
  return [...result.values()];
}

export interface Material extends WorldMaterial {
  ready: number;
  /** Stock targets are inventory requirements, never another debit. */
  target: number;
  shortage: number;
  owners: Set<number>;
  free: boolean;
}

/** Even with free inputs the game charges currencies, gear and shop
 * purchases. Only label a whole line as free when the run waived it. */
export function freeInput(request: WorldPlanRequest, m: WorldMaterial) {
  return m.used > 0 && (!!request.freeInputs || !!request.whitelist?.includes(m.item.id)) &&
    !request.blacklist?.includes(m.item.id) && Math.abs(m.change - m.made - m.outside) < 1e-8;
}

export function materialsOf(route: PlannerRoute, parts: RoutePart[]) {
  const items = new Map<string, Material>();
  for (const p of parts) {
    if (p.done && route.remaining) continue;
    const inventory = p.inventory;
    // To supply successive batches, cover the peak of earlier spending
    // plus the next batch's requirement. Never spend the reserve twice.
    const bills = new Map<string, { item: ObjectRef; ready: number; spent: number }>();
    for (const step of p.rows) {
      for (const { item, quantity, spent } of readyInputs(step)) {
        const bill = bills.get(item.id) ?? { item, ready: 0, spent: 0 };
        bill.ready = Math.max(bill.ready, bill.spent + quantity);
        bill.spent += spent;
        bills.set(item.id, bill);
      }
    }
    const add = (line: WorldMaterial) => {
      const id = line.item.id;
      const item = items.get(id) ?? { ...line, start: line.start + (parts.length > 1 ? line.setAside ?? 0 : 0),
        change: 0, used: 0, ready: 0, made: 0, outside: 0, target: 0, shortage: 0, owners: route.owners.get(id) ?? new Set<number>(),
        free: true };
      if (line.used > 0 && !freeInput(route.request, line)) item.free = false;
      item.change += line.change;
      item.made += line.made;
      item.outside += line.outside;
      item.ready = Math.max(item.ready, whole(item.used + Math.max(line.used, bills.get(id)?.ready ?? 0)));
      item.used += line.used;
      bills.delete(id);
      if (inventory?.item === id) {
        item.target = Math.max(item.target, inventory.target);
        item.shortage = Math.max(item.shortage, inventory.target - inventory.bank - inventory.protected);
      }
      items.set(id, item);
    };
    for (const m of p.ledger?.materials ?? []) add(m);
    if (inventory?.item && !p.ledger?.materials.some(m => m.item.id === inventory.item)) {
      const item: ObjectRef = { id: inventory.item, type: "Item", name: inventory.name };
      add({ item, start: inventory.bank, change: 0, made: 0, used: 0, outside: 0 });
    }
    // A fully preserved ingredient can have no entry in the spend ledger.
    for (const { item, spent } of bills.values()) {
      add({ item, start: 0, change: 0, made: 0, used: spent, outside: 0 });
    }
  }
  return [...items.values()].sort((a, b) => b.outside - a.outside || b.target - a.target || b.used - a.used || a.item.name.localeCompare(b.item.name));
}
