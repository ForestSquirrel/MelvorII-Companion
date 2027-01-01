// SPDX-License-Identifier: MIT
import type { PlanDocument } from "./planDocument";
import { useSyncExternalStore } from "react";
import type { LuckLevel, OptimizeCandidate, TrainingSelection, WorldEnemyRequest, WorldGoalSources, WorldLevelChoice, WorldPlanRequest, WorldPlanResult, WorldSequenceGoal, WorldSkillTask } from "../api/types";
import { DEFAULT_PLAN_LOADOUT, loadoutSummary } from "./planLoadout";
import { formatLevel, formatNumber } from "../lib/format";

/** Per-goal finish chances match Luck.Quantile in the engine. */
export const LUCK_LEVELS: { value: LuckLevel; label: string; hint: string }[] = [
  { value: "Optimistic", label: "50%", hint: "Times you beat about half the time (the median)." },
  { value: "Practical", label: "84%", hint: "About 84 in 100 attempts finish by this time (the default)." },
  { value: "Cautious", label: "90%", hint: "Times you beat 9 times in 10." },
  { value: "VerySafe", label: "95%", hint: "Times you beat 19 times in 20." },
  { value: "Paranoid", label: "99%", hint: "Times you beat 99 times in 100: bad luck included." },
];

export const validCount = (n: number) => Number.isInteger(n) && n > 0 && n <= 2147483647;

export type FightChoice = WorldEnemyRequest & { minHit: number };
export const defaultFight: FightChoice = { measure: "kills", count: 100, minHit: 20 };
export const fightIds = (f: Pick<WorldEnemyRequest, "enemy" | "enemies">) => [...new Set([...(f.enemy ? [f.enemy] : []), ...f.enemies ?? []])];
const fightKey = (f?: Pick<WorldEnemyRequest, "enemy" | "enemies">) => f ? fightIds(f).sort().join(",") : "";
export const validFight = (f: FightChoice) => fightIds(f).length > 0 && validCount(f.count) && (f.measure !== "hits" || validCount(f.minHit));
export const requestFight = (f: FightChoice): WorldEnemyRequest => ({ ...f, minHit: f.measure === "hits" ? f.minHit : undefined });
export const estimateOnly = (f: WorldEnemyRequest) => f.measure === "hits" || !!f.style || !!f.stance;

export function groupTitle(choice?: WorldLevelChoice, target?: number) {
  if (choice?.group?.length && target != null)
    return choice.group.map(g => `${g.name} ${formatLevel(g.level)}`).join(" + ") + " → " + formatLevel(target) + levelSuffix(choice);
}

export function levelSuffix(choice?: WorldLevelChoice) {
  const rows = Object.values(choice?.rows ?? {});
  return (choice?.spot ? " · " + choice.spot : "") + (rows.length ? " · " + rows.join(" / ") : "")
    + (choice?.fastestXp ? " · rank by XP/h" : "") + (choice?.fromScratch ? " · from scratch" : "");
}

function trainingKey(spot?: TrainingSelection) {
  if (!spot) return "";
  const slots = (items: Record<string, string>) => Object.keys(items).sort().map(k => [k, items[k]]);
  return JSON.stringify([spot.enemy, spot.stance, slots(spot.equipment), slots(spot.toolbelt), [...spot.prayers].sort(), spot.spell, spot.imbuement]);
}

export function huntingSummary(choices: Record<string, string>, itemName: (id: string) => string) {
  const traps = Object.keys(choices).filter(k => k.startsWith("trap:")).sort().map(k => itemName(choices[k]));
  if (choices.compareTraps) traps.push("compare traps");
  if (choices.stockForLuck) traps.push("supplies at selected luck");
  if (choices.trapless) traps.push("trapless where unlocked");
  if (choices.bait) traps.push("preferred bait");
  return traps.join(", ");
}

export interface TechniqueChoice {
  id: string;
  name: string;
  cap: number;
  target: number | "";
}

export function techniqueGoal(choice: TechniqueChoice | undefined, scratch: boolean): Extract<WorldSequenceGoal, { mode: "technique" }> | undefined {
  if (!choice?.target || !validCount(choice.target) || choice.target > choice.cap) return;
  return { mode: "technique", technique: choice.id, targetLevel: choice.target, fromScratch: scratch };
}

export function taskUnit(task: WorldSkillTask, amount = task.max) {
  if (amount !== 1) return task.unit;
  if (task.passiveItem) return task.unit === "harvests" ? "harvest" : "item";
  if (task.herdSize) return task.unit;
  if (task.ranchTask) return task.animal ? "animal hour" : "animal petted";
  if (task.observationTask) return "sighting";
  if (!task.journalTask || task.unit === "species") return task.unit;
  return task.unit === "catches" ? "catch" : task.unit.slice(0, -1);
}
export const taskProgress = (t: WorldSkillTask) => t.herdSize
  ? t.progress ? "Herd confirmed" : `${t.largestHerd ?? 0} / ${t.herdSize} in one enclosure`
  : `${formatNumber(t.progress)} / ${formatNumber(t.max)} ${taskUnit(t)}`;

/** Shared steps come before the goals the player entered. Keep the original goal numbers. */
export const orderLabel = (position: number, shared: number) =>
  position <= shared ? `Shared step ${position}` : `Goal ${position - shared}`;

const LUCK_KEY = "melvor-calc.luck";
const PLANS_KEY = "melvor-calc.worldPlans";

/** A named plan: the question, the answer and when it was saved (the answer carries its snapshot time and choices). */
export interface NamedPlan {
  editor?: PlanDocument;
  name: string;
  savedAt: string;
  request: WorldPlanRequest;
  result: WorldPlanResult;
}

/** Ordered goals can be saved before the first estimate. */
export type SavedPlan = NamedPlan | {
  name: string;
  savedAt: string;
  editor: PlanDocument;
  request: WorldPlanRequest;
  result?: undefined;
};

export function nextPlanName(plans: readonly { name: string }[]) {
  let highest = 0;
  for (const { name } of plans) {
    const n = Number(/^plan\s+(\d+)$/i.exec(name.trim())?.[1]);
    if (Number.isSafeInteger(n)) highest = Math.max(highest, n);
  }
  return "Plan " + (highest + 1);
}

const listeners = new Set<() => void>();
const emit = () => listeners.forEach((l) => l());
const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => listeners.delete(l);
};

function read<T>(key: string, fallback: T, failed: T = fallback): T {
  try {
    const raw = localStorage.getItem(key);
    if (!raw) return fallback;
    const value = JSON.parse(raw);
    // Drop the retired setting only from saved questions. Leave the (often large) answer untouched.
    if (key === PLANS_KEY) {
      for (const { request } of value as SavedPlan[]) {
        if ("awayHours" in request) delete request.awayHours;
      }
    }
    return value as T;
  } catch {
    return failed;
  }
}

function write(key: string, value: unknown) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Don't report success or discard a previous saved plan on quota errors.
    if (key === PLANS_KEY) return false;
  }
  cache.set(key, value);
  emit();
  return true;
}

// Stable snapshots for useSyncExternalStore: re-read only after a write.
const cache = new Map<string, unknown>();
function cached<T>(key: string, fallback: T): T {
  if (!cache.has(key)) cache.set(key, read(key, fallback));
  return cache.get(key) as T;
}

/** The goal list’s luck setting also seeds a local copy for new questions. */
export function useLuck(): [LuckLevel, (l: LuckLevel) => void] {
  const luck = useSyncExternalStore(subscribe, () => cached<LuckLevel>(LUCK_KEY, "Practical"));
  return [luck, (l) => write(LUCK_KEY, l)];
}

export function useNamedPlans(): SavedPlan[] {
  return useSyncExternalStore(subscribe, () => cached<SavedPlan[]>(PLANS_KEY, []));
}

/** Saves (or replaces, by name) a plan. */
export function savePlan(plan: SavedPlan) {
  const list = read<SavedPlan[]>(PLANS_KEY, []).filter((p) => p.name !== plan.name);
  return write(PLANS_KEY, [...list, plan]);
}

/** Always append a new plan. Reserve names from the open workspace and drafts too. */
export function savePlanCopy(plan: SavedPlan & { editor: PlanDocument }, reserved: (string | undefined)[]) {
  const list = read<SavedPlan[] | null>(PLANS_KEY, [], null);
  if (!list) return;
  const used = new Set([...reserved, ...list.map(p => p.name)].map(name => name?.trim().toLowerCase()));
  let name = plan.name;
  for (let n = 2; used.has(name.toLowerCase()); n++) name = `${plan.name} (${n})`;
  const copy = { ...plan, name };
  return write(PLANS_KEY, [...list, copy]) ? copy : undefined;
}

export function deletePlan(name: string) {
  return write(
    PLANS_KEY,
    read<SavedPlan[]>(PLANS_KEY, []).filter((p) => p.name !== name),
  );
}

/** Also describes saved kill plans from before combat measures were added. */
export function combatTitle(result: Pick<WorldPlanResult, "combat" | "kills" | "skillName">): string {
  const c = result.combat;
  const n = formatNumber(c?.count ?? result.kills ?? 0);
  const enemy = result.skillName;
  const using = [c?.style, c?.stance].filter(Boolean).join(" · ");
  const suffix = using ? ` · ${using}` : "";
  switch (c?.measure) {
    case "damage": return `Deal ${n} HP damage to ${enemy}${suffix}`;
    case "hits": return `${enemy} · ${n} hits of ${formatNumber(c.minHit!)}+ HP${suffix}`;
    case "evades": return `Evade ${n} attacks from ${enemy}${suffix}`;
    case "prayerPoints": return `Spend ${n} base Prayer Points`;
    case "autoEat": return `Restore ${n} HP with Auto Eat`;
    case "lifesteal": return `Restore ${n} HP with lifesteal`;
    case "bleed": return `Deal ${n} Bleed damage`;
    case "stuns": return `Apply Stun ${n} times${suffix}`;
    case "ward": return `Have enemy Ward block ${n} damage`;
    default: return `Kill ${n} × ${enemy}${suffix}`;
  }
}

export function fightSetup(gear: OptimizeCandidate): string {
  const slot = (id: string) => gear.items.find((item) => item.id === gear.equipment[id])?.name;
  return [gear.stance.name, gear.spell?.name, slot("MelvorBase:Weapon") ?? "Unarmed", slot("MelvorBase:Ammo"),
    ...(gear.prayers.length ? gear.prayers.map((p) => p.name) : ["prayers off"])].filter(Boolean).join(" · ");
}

/** Manual changes between two fights. A new measured rate or a smaller stack needs no new instruction. */
export function setupChanges(before?: OptimizeCandidate, after?: OptimizeCandidate): string[] {
  if (!before || !after) return [];
  const changes: string[] = [];
  for (const [slots, items] of [["equipment", "items"], ["toolbelt", "toolbeltItems"]] as const) {
    const name = (gear: OptimizeCandidate, id: string) => gear[items].find((item) => item.id === id)?.name ?? id;
    for (const slot of new Set([...Object.keys(before[slots]), ...Object.keys(after[slots])])) {
      const old = before[slots][slot];
      const next = after[slots][slot];
      if (next !== old) changes.push(next ? name(after, next) : `remove ${name(before, old)}`);
    }
  }
  if (before.stance.id !== after.stance.id) changes.push(after.stance.name);
  if (before.spell?.id !== after.spell?.id && after.spell) changes.push(after.spell.name);
  if (before.imbuement?.id !== after.imbuement?.id) changes.push(after.imbuement?.name ?? "turn off imbuement");
  for (const p of before.prayers) if (!after.prayers.some((q) => p.id === q.id)) changes.push(`turn off ${p.name}`);
  for (const p of after.prayers) if (!before.prayers.some((q) => p.id === q.id)) changes.push(`turn on ${p.name}`);
  return changes;
}

/** Where two plans differ, in plain sentences: the question, the first different step, the choices only one makes, the time. */
export function planDifferences(a: NamedPlan, b: NamedPlan): string[] {
  const out: string[] = [];
  const ra = a.request;
  const rb = b.request;
  if (ra.mode !== rb.mode) out.push(`They answer different questions: ${ra.mode} vs ${rb.mode}.`);
  if (!!ra.fastestXp !== !!rb.fastestXp) out.push(`Only "${ra.fastestXp ? a.name : b.name}" ranks training activities by XP/h before supply time.`);
  if (trainingKey(ra.trainAt) !== trainingKey(rb.trainAt)) {
    const place = (p: NamedPlan) => p.result.levelChoice?.spot ?? p.result.parts?.[0]?.levelChoice?.spot ?? "automatic search";
    out.push(place(a) === place(b) ? `Selected loadouts differ at ${place(a)}.` : `Training setups differ (${place(a)} vs ${place(b)}).`);
  }
  const hunt = (options?: Record<string, string>) => Object.entries(options ?? {}).sort(([a], [b]) => a.localeCompare(b));
  if (JSON.stringify(hunt(ra.hunting)) !== JSON.stringify(hunt(rb.hunting)))
    out.push("Hunting setups differ. Check the traps and preferred bait for this goal.");
  const actions = (r: WorldPlanRequest) => [...new Set(r.rows)].sort().join("|");
  if (ra.mode === "goal" && rb.mode === "goal" && actions(ra) !== actions(rb)) {
    const training = (p: NamedPlan) => Object.values(p.result.levelChoice?.rows ?? {}).join(" / ") || "any activity";
    out.push(`Training activities differ (${training(a)} vs ${training(b)}).`);
  }
  const differentActions = ra.mode === "actions" && rb.mode === "actions"
    && (ra.skill !== rb.skill || ra.count !== rb.count || actions(ra) !== actions(rb));
  const techniques = ra.mode === "technique" && rb.mode === "technique";
  const differentTechniques = techniques && (ra.technique !== rb.technique || ra.targetLevel !== rb.targetLevel);
  if (differentTechniques) {
    const target = (p: NamedPlan) => `${p.result.production?.name} level ${p.request.targetLevel}`;
    out.push(`The technique goals differ (${target(a)} vs ${target(b)}).`);
  } else if (techniques && a.result.production && b.result.production && a.result.production.done !== b.result.production.done) {
    out.push(`${b.result.production.name} XP changed from ${formatNumber(a.result.production.done)} to ${formatNumber(b.result.production.done)}.`);
  }
  if (differentActions) {
    const work = (p: NamedPlan) => `${p.result.skillName} · ${formatNumber(p.request.count ?? 0)} × ${p.result.production?.name}`;
    out.push(`The activities differ (${work(a)} vs ${work(b)}).`);
  }
  if (!!ra.fromScratch !== !!rb.fromScratch) out.push(`Only "${ra.fromScratch ? a.name : b.name}" sets aside starting stock.`);
  const saGoal = a.result.slayer?.status;
  const sbGoal = b.result.slayer?.status;
  if (saGoal && sbGoal) {
    if (saGoal.assignment.master.id !== sbGoal.assignment.master.id)
      out.push(`The Slayer master changed from ${saGoal.assignment.master.name} to ${sbGoal.assignment.master.name}.`);
    if (saGoal.measure !== sbGoal.measure || (saGoal.measure !== "xp" && saGoal.target !== sbGoal.target))
      out.push(`The Slayer goals differ (${a.result.skillName} vs ${b.result.skillName}).`);
    const task = (s: typeof saGoal) => `${s.assignment.enemy?.name ?? "No assignment"} (${s.assignment.progress}/${s.assignment.length})`;
    if (task(saGoal) !== task(sbGoal)) out.push(`The assignment changed from ${task(saGoal)} to ${task(sbGoal)}.`);
    if (saGoal.coins !== sbGoal.coins)
      out.push(`The balance changed from ${formatNumber(saGoal.coins)} to ${formatNumber(sbGoal.coins)} Slayer coins.`);
  } else if (!differentActions && !techniques && (ra.skill !== rb.skill || ra.targetLevel !== rb.targetLevel ||
      (ra.trainWith ?? []).join("|") !== (rb.trainWith ?? []).join("|")))
    out.push(`Goals: ${a.result.skillName ?? "—"} ${ra.targetLevel ?? ""} vs ${b.result.skillName ?? "—"} ${rb.targetLevel ?? ""}.`);
  const fight = (p: NamedPlan) => p.result.combatPair
    ? p.result.combatPair.goals.filter((g) => g.combat).map((g) => g.name).join(" + ")
    : p.request.mode === "kills" ? combatTitle(p.result) : "none";
  if (fightKey(ra) !== fightKey(rb) || fightKey(ra.secondFight) !== fightKey(rb.secondFight) || fight(a) !== fight(b)) out.push(`Combat goals differ (${fight(a)} vs ${fight(b)}).`);
  const ta = a.result.guildTask ?? a.result.production?.guild;
  const tb = b.result.guildTask ?? b.result.production?.guild;
  if (ra.taskId !== rb.taskId || ra.secondTaskId !== rb.secondTaskId) {
    const task = (p: NamedPlan) => {
      const guild = p.result.production?.guild;
      return guild ? `${guild.skill.name} · ${guild.label}`
        : p.result.combatPair?.goals.find((g) => g.guild)?.name ?? (p.request.taskId ? p.result.skillName : "none");
    };
    out.push(`Guild tasks differ (${task(a)} vs ${task(b)}).`);
  } else if (ta && tb && ta.progress !== tb.progress) {
    out.push(`Guild progress changed from ${formatNumber(ta.progress)} to ${formatNumber(tb.progress)} of ${formatNumber(tb.max)}.`);
  } else if (a.result.combatPair && b.result.combatPair) {
    for (const [index, g] of a.result.combatPair.goals.entries()) {
      if (!g.guild) continue;
      const current = b.result.combatPair.goals.find((x) => x.id === g.id);
      if (current && g.progress !== current.progress)
        out.push(`Goal ${index + 1} (${g.guild.skill.name}) changed from ${formatNumber(g.progress)} to ${formatNumber(current.progress)} of ${formatNumber(g.max)}.`);
    }
  } else if (a.result.guildPair && b.result.guildPair) {
    for (const [index, t] of a.result.guildPair.tasks.entries()) {
      const current = b.result.guildPair.tasks.find((x) => x.id === t.id);
      if (current && t.progress !== current.progress)
        out.push(`Task ${index + 1} (${t.skill.name}) changed from ${formatNumber(t.progress)} to ${formatNumber(current.progress)} of ${formatNumber(t.max)}.`);
    }
  }
  const pa = a.result.production?.pet;
  const pb = b.result.production?.pet;
  if (pa && pb && pa.additionalXp !== pb.additionalXp)
    out.push(`The extra XP for the pet chance changed from ${formatNumber(pa.additionalXp)} to ${formatNumber(pb.additionalXp)}.`);
  const gearA = loadoutSummary(ra.loadout ?? pa?.loadout ?? DEFAULT_PLAN_LOADOUT);
  const gearB = loadoutSummary(rb.loadout ?? pb?.loadout ?? DEFAULT_PLAN_LOADOUT);
  if (gearA !== gearB) out.push(`Combat loadout searches differ (${gearA} vs ${gearB}).`);
  const differentItems = ra.item !== rb.item || ra.quantity !== rb.quantity;
  if (differentItems) {
    const item = (p: NamedPlan) => p.request.item ? `${formatNumber(p.request.quantity ?? 0)} × ${p.result.skillName}` : "none";
    const what = ra.mode === "item" || rb.mode === "item" ? "Item goals" : "Combat drops";
    out.push(`${what} differ (${item(a)} vs ${item(b)}).`);
  } else if (ra.mode === "item" && rb.mode === "item" && !ra.fromScratch && !rb.fromScratch &&
    a.result.production?.done !== b.result.production?.done) {
    out.push(`Starting stock changed from ${formatNumber(a.result.production?.done ?? 0)} to ${formatNumber(b.result.production?.done ?? 0)}.`);
  }
  if (!!ra.repairPastures !== !!rb.repairPastures)
    out.push(`Only "${ra.repairPastures ? a.name : b.name}" plans enclosure repairs.`);
  if (!!ra.gatherUpkeep !== !!rb.gatherUpkeep)
    out.push(`Only "${ra.gatherUpkeep ? a.name : b.name}" gathers missing pasture supplies.`);
  if (!!ra.gatherPlanting !== !!rb.gatherPlanting)
    out.push(`Only "${ra.gatherPlanting ? a.name : b.name}" gathers missing planting supplies.`);
  function compareSources(before: WorldGoalSources, after: WorldGoalSources,
      oldChoices: WorldPlanResult["sources"], newChoices: WorldPlanResult["sources"], goal?: number) {
    for (const id of new Set([...Object.keys(before.sources ?? {}), ...Object.keys(after.sources ?? {})])) {
      const plots = (r: WorldGoalSources) => r.farming?.[id]?.plots.slice().sort().join("|");
      if (before.sources?.[id] === after.sources?.[id] && plots(before) === plots(after) &&
          before.farming?.[id]?.compost === after.farming?.[id]?.compost) continue;
      const via = (r: WorldGoalSources, choices: WorldPlanResult["sources"]) =>
        choices?.[id]?.name ?? r.sources?.[id] ?? (goal ? "the plan default" : "automatic");
      const name = oldChoices?.[id]?.itemName ?? newChoices?.[id]?.itemName ?? id;
      out.push(`The source for ${name}${goal ? ` in goal ${goal}` : ""} changed from ${via(before, oldChoices)} to ${via(after, newChoices)}.`);
    }
  }
  compareSources(ra, rb, a.result.sources, b.result.sources);
  if (ra.sequence && rb.sequence) {
    const before = a.result.parts?.filter(p => !p.sharedFor), after = b.result.parts?.filter(p => !p.sharedFor);
    for (let i = 0; i < Math.min(ra.sequence.length, rb.sequence.length); i++)
      compareSources(ra.sequence[i], rb.sequence[i], before?.[i]?.sources, after?.[i]?.sources, i + 1);
  }
  const shopping = (p: NamedPlan) => new Map(p.result.shopping?.map(l => [l.item.id, l]));
  const previous = shopping(a), current = shopping(b);
  for (const id of new Set([...previous.keys(), ...current.keys()])) {
    const before = previous.get(id), after = current.get(id);
    if (before?.quantity !== after?.quantity)
      out.push(`Shopping for ${after?.item.name ?? before?.item.name} changed from ${formatNumber(before?.quantity ?? 0)} to ${formatNumber(after?.quantity ?? 0)}.`);
  }
  if (!!ra.protectLocked !== !!rb.protectLocked) out.push(`Only "${ra.protectLocked ? a.name : b.name}" protects locked bank stock.`);
  const reserves = (r?: Record<string, number>) => JSON.stringify(Object.entries(r ?? {}).sort(([x], [y]) => x.localeCompare(y)));
  if (reserves(ra.keep) !== reserves(rb.keep)) out.push("The amounts requested to keep in the bank differ.");
  else if (reserves(a.result.reservedBank) !== reserves(b.result.reservedBank)) out.push("The bank stock set aside for each plan differs.");
  if (!!ra.alwaysBestLoadout !== !!rb.alwaysBestLoadout) out.push(`Only "${ra.alwaysBestLoadout ? a.name : b.name}" checks gear for the top four loot enemies per item.`);
  const lootEnemies = (r: WorldPlanRequest) => [...new Set(r.bestLoadout)].sort().join("|");
  if (lootEnemies(ra) !== lootEnemies(rb)) out.push("The enemies selected for loot gear searches differ.");
  if (!!ra.combatSuppliers !== !!rb.combatSuppliers) out.push(`Only "${ra.combatSuppliers ? a.name : b.name}" allows fighting for items.`);
  if ((ra.fightSupplies ?? true) !== (rb.fightSupplies ?? true))
    out.push(`Only "${ra.fightSupplies === false ? a.name : b.name}" puts missing fight supplies on the shopping list by default.`);
  if (!!ra.mergeShared !== !!rb.mergeShared) out.push(`Only "${ra.mergeShared ? a.name : b.name}" compares shared supplies.`);
  if (!!a.result.merge?.applied !== !!b.result.merge?.applied)
    out.push(`Only "${a.result.merge?.applied ? a.name : b.name}" makes shared supplies first.`);
  let differentLists = false;
  if (ra.sequence || rb.sequence) {
    const ids = (r: WorldPlanRequest) => (r.sequence ?? []).map(g => JSON.stringify([
      g.mode, "hunting" in g ? hunt(g.hunting) : [],
      g.mode === "note" ? g.text.trim()
        : g.mode === "kills" ? [fightKey(g), g.measure, g.count, g.minHit, g.style, g.stance]
        : g.mode === "drops" || g.mode === "sell" ? [g.item, g.quantity]
        : g.mode === "item" ? [g.item, g.quantity, !!g.fromScratch]
        : g.mode === "actions" ? [g.skill, [...g.rows].sort(), g.count, !!g.fromScratch]
        : g.mode === "technique" ? [g.technique, g.targetLevel, !!g.fromScratch]
        : g.mode === "guildrank" ? [g.skill, g.rankId]
        : [g.skill, g.targetLevel, g.trainWith ?? [], trainingKey(g.trainAt), [...new Set(g.rows)].sort(), g.openingRow, !!g.fromScratch, !!g.fastestXp],
    ]));
    const one = ids(ra), two = ids(rb);
    const changed = Array.from({ length: Math.max(one.length, two.length) }, (_, i) => i)
      .filter(i => one[i] !== two[i]).map(i => i + 1);
    const overrides = (r: WorldPlanRequest, i: number) => r.sequence?.[i]?.fightSupplies;
    const supplies = Array.from({ length: Math.min(one.length, two.length) }, (_, i) => i)
      .filter(i => overrides(ra, i) !== overrides(rb, i)).map(i => i + 1);
    if (supplies.length) out.push(`Fight supply settings differ for ${supplies.length === 1 ? "goal" : "goals"} ${supplies.join(", ")}.`);
    differentLists = changed.length > 0;
    if (differentLists) out.push(`The lists differ at ${changed.length === 1 ? "goal" : "goals"} ${changed.join(", ")}.`);
  }
  const thenText = (r: typeof ra) => (r.then ?? []).map((t) => `${t.skill} ${t.level}`).join(", ") || "none";
  if (thenText(ra) !== thenText(rb)) out.push(`Then: ${thenText(ra)} vs ${thenText(rb)}.`);
  for (const key of ["whitelist", "blacklist"] as const) {
    const before = new Set(ra[key]);
    const after = new Set(rb[key]);
    if (before.size !== after.size || [...before].some((id) => !after.has(id))) {
      const label = key === "whitelist" ? "Free inputs" : "Excluded items";
      out.push(`${label} differ between the two plans.`);
    }
  }
  if (!!ra.freeInputs !== !!rb.freeInputs) out.push(`Inputs: ${ra.freeInputs ? "free" : "from the bank"} vs ${rb.freeInputs ? "free" : "from the bank"}.`);
  if (ra.luck !== rb.luck) out.push(`Luck: ${ra.luck ?? "Practical"} vs ${rb.luck ?? "Practical"}.`);
  if (a.result.snapshotTime !== b.result.snapshotTime)
    out.push(`Made from different saves (${new Date(a.result.snapshotTime).toLocaleString()} vs ${new Date(b.result.snapshotTime).toLocaleString()}).`);
  const sa = a.result.stretches;
  const sb = b.result.stretches;
  const setup = (s?: typeof sa[number]) => s?.fight?.loadout ?? s?.loot?.loadout;
  const action = (s: typeof sa[number]) => {
    const gear = setup(s);
    return (s.name ?? "idle") + (gear ? ` · ${fightSetup(gear)}` : "");
  };
  const i = sa.findIndex((s, k) => sb[k]?.kind !== s.kind || sb[k].rowId !== s.rowId || action(sb[k]) !== action(s)
    || setupChanges(setup(s), setup(sb[k])).length > 0);
  if (i >= 0 || sa.length !== sb.length) {
    const k = i >= 0 ? i : Math.min(sa.length, sb.length);
    const step = (s: typeof sa[number] | undefined) => s ? `${action(s)} at ${hours(s.from)}` : "end of plan";
    const changes = setupChanges(setup(sa[k]), setup(sb[k]));
    if (!changes.length || step(sa[k]) !== step(sb[k]))
      out.push(`Step ${k + 1} differs (${step(sa[k])} vs ${step(sb[k])}).`);
    if (changes.length) out.push(`Loadout changes for step ${k + 1} include ${changes.join(", ")}.`);
  } else if (!differentLists) out.push("Same steps in the same order.");
  const wa = new Set(a.result.why.map((c) => c.what));
  const wb = new Set(b.result.why.map((c) => c.what));
  for (const c of a.result.why) if (!wb.has(c.what)) out.push(`Only "${a.name}": ${c.what} (saves ${hours(c.savesHours)}).`);
  for (const c of b.result.why) if (!wa.has(c.what)) out.push(`Only "${b.name}": ${c.what} (saves ${hours(c.savesHours)}).`);
  const differentLevels = ra.mode === "goal" && (ra.skill !== rb.skill || ra.targetLevel !== rb.targetLevel ||
    (ra.trainWith ?? []).join("|") !== (rb.trainWith ?? []).join("|") || thenText(ra) !== thenText(rb));
  if (a.result.mode === b.result.mode && a.result.mode !== "advance" && !differentLevels && !differentLists && !differentTechniques && !differentActions && !differentItems && !!ra.fromScratch === !!rb.fromScratch) {
    const d = (b.result.bestHours ?? NaN) - (a.result.bestHours ?? NaN);
    if (pa && b.result.production?.guild?.pet && !pb && b.result.reached && b.result.bestHours === 0)
      out.push(`${b.result.production.guild.pet.name} is now unlocked.`);
    else if (pa && pb && Number.isFinite(d))
      out.push(Math.abs(d) < 1 / 3600 ? "Same time to earn the XP." : `"${d > 0 ? a.name : b.name}" takes ${hours(Math.abs(d))} less to earn the XP.`);
    else if (Number.isFinite(d)) out.push(Math.abs(d) < 1 / 3600 ? "Same time to the goal." : `"${d > 0 ? a.name : b.name}" is faster by ${hours(Math.abs(d))}.`);
  } else if (a.result.mode === "advance" && b.result.mode === "advance") {
    const refs = (p: NamedPlan) => (p.result.referenceGoals ?? []).map((g) => `${g.skillName} ${g.level}`).sort();
    const left = refs(a), right = refs(b);
    const same = left.join("|") === right.join("|");
    if (ra.hours !== rb.hours) out.push(`The windows differ (${hours(ra.hours ?? 0)} vs ${hours(rb.hours ?? 0)}).`);
    if (!same) {
      const only = (p: NamedPlan, levels: string[]) => {
        if (levels.length) out.push(`Only "${p.name}" measures ${levels.join(", ")}.`);
      };
      only(a, left.filter((g) => !right.includes(g)));
      only(b, right.filter((g) => !left.includes(g)));
    } else if (ra.hours === rb.hours) {
      const d = (a.result.bestHours ?? 0) - (b.result.bestHours ?? 0);
      out.push(Math.abs(d) < 1 / 3600 ? "Both plans save the same time on these goals."
        : `"${d > 0 ? a.name : b.name}" saves ${hours(Math.abs(d))} more on the reference goals.`);
    }
  }
  return out;
}

function hours(h?: number): string {
  if (h === undefined || !Number.isFinite(h)) return "—";
  if (h > 0 && h < 1 / 60) return `${Math.max(1, Math.round(h * 3600))} s`;
  return h < 1 ? `${Math.max(0, Math.round(h * 60))} min` : `${h.toFixed(1)} h`;
}
