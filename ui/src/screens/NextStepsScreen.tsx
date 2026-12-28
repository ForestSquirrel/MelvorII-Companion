// SPDX-License-Identifier: MIT
import { SkillPicker } from "./PlannerPickers";
import { PlannerDeleteDialog } from "./PlannerDeleteDialog";
import { useEffect, useMemo, useState, type ReactNode } from "react";
import { setPlannerLayout, usePlannerLayout } from "../data/plannerLayout";
import { Dawnline } from "./dawnline/Dawnline";
import { followingFrame } from "./dawnline/frames";
import { activity, outputs, readyInputs, stepIcon, type RoutePart } from "./plannerRoute";
import { ExploreRow, ExploreTable } from "./ExploreTable";
import { Bill } from "./PlannerBill";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
import { api } from "../api/client";
import { GoalsEditor, ReferenceSavings } from "./NextStepsGoals";
import { SkillTaskHint, SkillTaskPicker, SkillTaskSummary } from "./NextStepsSkillTasks";
import type { GuildLink, TrainingLink } from "../data/Navigation";
import { DropInputs, EnemyPicker } from "./NextStepsCombat";
import { withHunting } from "../data/plannerRequest";
import { ActionInputs, ItemInputs, ProductionDetails, ProductionNote, TechniqueInputs, TrainingInputs, productTitle, studyChance, type ActionChoice, type ItemChoice, type TrainingChoice } from "./NextStepsProduction";
import { AssignmentProgress, MasterPicker, SlayerInputs, SlayerOutlook, SlayerRates, slayerTitle } from "./NextStepsSlayer";
import { iconUrl } from "../api/icons";
import type { EnemySummary, PlanLoadout, PlanQuantity, SlayerMeasure, WorldAlt, WorldFight,
  WorldCombatGoal, WorldCombatMeasure, WorldCombatRisk, WorldCombatStock, WorldCombatTiming, WorldFightRisk, WorldGuildTask, WorldHuntingStock, WorldLoot, WorldPairGoal, WorldPlanRequest, WorldPlanResult, WorldRefGoal, WorldResponse, WorldSequenceGoal, WorldSkillTask, WorldTrack } from "../api/types";
import type { PlanItemLists } from "../data/planLists";
import { newGoalId, planTabs, usePlan } from "../data/planStore";
import { AppliedLists, ItemLists, ReservedStock } from "./NextStepsLists";
import { AppliedSources, GoldReport, LootEnemies, PassiveReport, ShoppingList } from "./NextStepsSources";
import { ChecklistInput, FightSupplyChoice, SequenceEditor, type QueuedGoal } from "./NextStepsSequence";
import { DEFAULT_PLAN_LOADOUT, loadoutSummary } from "../data/planLoadout";
import { LoadoutOptions } from "../components/combat/LoadoutOptions";
import { CandidateGear } from "../components/combat/CandidateGear";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { IconPicker } from "../components/IconPicker";
import { Select } from "../components/Select";
import { useFetch } from "../data/useFetch";
import { combatTitle, defaultFight, deletePlan, estimateOnly, fightSetup, requestFight, validFight, groupTitle, levelSuffix, LUCK_LEVELS, orderLabel, planDifferences, setupChanges, useLuck, useNamedPlans, techniqueGoal, validCount, type TechniqueChoice, type SavedPlan, type NamedPlan } from "../data/worldPlans";
import type { CalcSkill } from "../api/types";
import { materialCount, tabName, planHours as hrs, units as stepUnits } from "./plannerLogic";
import { formatNumber, formatLevel, SKILL_CAP, VIRTUAL_CAP, formatLevelRange } from "../lib/format";
import { guildOutlook, levelOutlook, NEAR_TERM_LEVELS, planOutlook, singleOutlook, type LevelRange } from "../data/worldOutlook";


// Show seconds for estimates that can be just a few ticks apart.
function elapsedClock(hours: number) {
  const seconds = Math.round(hours * 3600);
  const two = (n: number) => String(n).padStart(2, "0");
  return `${Math.floor(seconds / 3600)}:${two(Math.floor(seconds / 60) % 60)}:${two(seconds % 60)}`;
}

const chance = (p: number) => {
  if (p > 0 && p < 0.001) return "<0.1%";
  if (p > 0.999 && p < 1) return ">99.9%";
  return `${Number((Math.min(p, 1) * 100).toFixed(1))}%`;
};
const perKillChance = (p: number) => {
  if (p === 1) return "Every kill";
  return p > 0.999 ? ">99.9% per kill" : `${Number((p * 100).toPrecision(4))}% per kill`;
};
const deathRisk = (p: number) => p > 0.999 ? "Over 99.9%" : p < 0.001 ? "Under 0.1%" : `About ${chance(p)}`;
const actionLabel = { buy: "Buy ", equip: "Equip ", unlock: "Unlock ", earn: "Earn ", get: "", run: "", done: "", manual: "", wait: "" };
const taskGroup = (task: WorldSkillTask) => task.pet ? "pets" : task.equipItem ? "equipment" : task.combat ? "levels" : "skilltask";
const units: Record<WorldCombatMeasure, string> = {
  kills: "kills", damage: "HP damage", hits: "hits", evades: "evades", prayerPoints: "base Prayer Points",
  autoEat: "HP healed by Auto Eat", lifesteal: "HP stolen", bleed: "Bleed damage",
  stuns: "Stuns applied", ward: "damage blocked by enemy Ward",
};
function guildEvent(t?: WorldGuildTask) {
  switch (t?.measure) {
    case "autoEat": return t.combatFood ? `Auto Eat uses your selected ${t.combatFood.name}. Only HP restored counts, even when food is preserved.` : undefined;
    case "lifesteal": return "Lifesteal needs missing HP. Both attacks and effects can restore it.";
    case "bleed": return "Bleed has to deal damage before the enemy dies. Only HP lost to your Bleed counts.";
    case "stuns": return "Each successful Stun counts once. Hitting an already stunned enemy adds no extra Stun.";
    case "ward": return "The task counts attack damage blocked by the enemy’s Ward before armour is applied.";
  }
}
const guildUnits = (t: WorldGuildTask, count: number) => t.dungeon ? `boss ${count === 1 ? "kill" : "kills"}` : units[t.measure];
const guildProgress = (t: WorldGuildTask) => `${formatNumber(t.progress)} / ${formatNumber(t.max)} ${guildUnits(t, t.max)}`;
const guildDetails = (t: WorldGuildTask) => `${t.skill.name} · ${t.category} · ${t.points} Guild ${t.points === 1 ? "point" : "points"}${t.dungeon ? ` · ${t.dungeon.name}` : ""}`;
const guildSearch = (t: WorldGuildTask) => t.dungeon
  ? `Each attempt starts at the entrance to ${t.dungeon.name}.${t.timeLimitMs ? " The timer starts when the boss begins spawning." : ""}`
  : t.searchLimit < t.openEnemies
  ? `The search compares gear and supplies for up to ${t.searchLimit} of ${t.openEnemies} accessible enemies.`
  : t.openEnemies === 1 ? "One matching enemy is accessible." : `${t.openEnemies} matching enemies are accessible.`;
const signed = (h?: number) => (h === undefined || !Number.isFinite(h) ? "—" : Math.abs(h) * 3600 < 0.5 ? "same" : `${h > 0 ? "+" : "−"}${hrs(Math.abs(h))}`);

const commonFights = (count: number) => count === 1 ? "1 possible shared enemy" : count > 0 ? `${count} possible shared enemies` : "Separate fights";

function GuildPicker({ tasks, loading, value, onChange, first, paired, second }: {
  tasks?: WorldGuildTask[]; loading: boolean; value?: string; onChange: (id?: string) => void; first?: string; paired?: boolean; second?: boolean;
}) {
  const [skill, setSkill] = useState("");
  const guilds = useMemo(() => [...new Map(tasks?.filter(t => t.id !== first).map(t => [t.skill.id, t.skill])).values()], [tasks, first]);
  const selected = guilds.some(g => g.id === skill) ? skill : "";
  const options = useMemo(() => {
    const group = (t: WorldGuildTask) => t.unavailable ? 2 : t.commonEnemies ? 0 : 1;
    return (tasks ?? [])
      .filter((t) => t.id !== first && (!selected || selected === t.skill.id))
      .sort((a, b) => (first ? group(a) - group(b) : 0) || a.skill.name.localeCompare(b.skill.name)
        || Number(!!a.unavailable) - Number(!!b.unavailable) || b.progress / b.max - a.progress / a.max)
      .map((t) => ({
        id: t.id, name: t.label, icon: t.skill.icon, dim: !!t.unavailable,
        group: first ? ["Possible shared fights", "Separate fights", "Unavailable"][group(t)] : t.skill.name,
        sub: `${guildDetails(t)} · ${guildProgress(t)}` + (t.unavailable ? " · Unavailable"
          : first && t.commonEnemies != null ? ` · ${commonFights(t.commonEnemies)}` : ""),
      }));
  }, [tasks, selected, first]);
  return (
    <div className="next-guild">
      <div className="field field--inline" data-help="next.guildSkill">
        <span className="field-label">Guild</span>
        <IconPicker portal searchable options={guilds} value={selected} noneLabel="All combat skills"
          label={second ? "Second Mastery Guild skill" : "Mastery Guild skill"}
          onChange={id => {
            if ((id ?? "") === selected) return;
            setSkill(id ?? "");
            onChange(undefined);
          }} />
      </div>
      <div className="field field--inline next-guild-task" data-help="next.guildTask">
        <span className="field-label">{second ? "Task 2" : paired ? "Task 1" : "Task"}</span>
        <IconPicker value={value} options={options} onChange={onChange} disabled={!options.length || (!!first && loading && !value)}
          placeholder={loading && (!tasks || first) ? "Loading tasks…" : first ? "Pick a different task" : "Pick an unfinished combat task"} />
      </div>
    </div>
  );
}

/** More ways to build a question for the Planner's single job. */
export type QuickQuestion = Exclude<WorldPlanRequest["mode"], "sequence"> | "note" | "sell" | "pets" | "combat";

export function PlannerQuestions({ open, title, standalone, initialRequest: initial, initialMode, saveReadAt, initialTask, initialTraining, initialItems, onRun }: {
  initialRequest?: WorldPlanRequest; initialMode?: QuickQuestion; open: boolean; title?: string; standalone?: boolean;
  saveReadAt?: string; initialTask?: GuildLink; initialTraining?: TrainingLink; initialItems?: PlanQuantity[];
  onRun: (request: WorldPlanRequest) => void;
}) {
  const hostConnected = open;
  const [defaultLuck] = useLuck();
  const [luck, setLuck] = useState(initial?.luck ?? defaultLuck);
  const plan = usePlan();
  const hunting = plan.hunting;
  const skills = useFetch(hostConnected ? api.worldSkills : null, hostConnected ? `world-skills-${saveReadAt}` : "");
  const [mode, setMode] = useState<Exclude<WorldPlanRequest["mode"], "sequence"> | "note" | "sell">(initialTask?.mode ?? (initialMode === "pets" ? "skilltask" : initialMode === "combat" ? "goal" : initialMode) ?? (initialItems?.length ? "item" : initialTraining ? "goal" : "advance"));
  const [note, setNote] = useState("");
  const tab = mode === "skilltask" ? "task" : mode;
  const enemies = useFetch(hostConnected ? api.enemies : null, "enemies");
  const [primary, setPrimary] = useState(initial?.mode === "kills" ? {
    enemy: initial.enemy, enemies: initial.enemies, count: initial.count ?? initial.kills ?? 1, style: initial.style,
    stance: initial.stance, minHit: initial.minHit ?? 20, measure: (initial.measure as typeof defaultFight.measure) ?? "kills",
  } : defaultFight);
  const [secondary, setSecondary] = useState(initial?.secondFight ? { ...initial.secondFight, minHit: initial.secondFight.minHit ?? 20 } : defaultFight);
  const [extra, setExtra] = useState<"task" | "kills" | undefined>(initial?.secondTaskId ? "task" : initial?.secondFight ? "kills" : undefined);
  const [masterId, setMasterId] = useState<string | undefined>(initial?.masterId);
  const [slayerMeasure, setSlayerMeasure] = useState<SlayerMeasure>(initial?.mode === "slayer" ? initial.measure as SlayerMeasure ?? "tasks" : "tasks");
  const [slayerCount, setSlayerCount] = useState<number | "" | undefined>(initial?.count ?? initial?.targetLevel);
  const [skillTaskId, setSkillTaskId] = useState<string | undefined>(initialTask?.mode === "skilltask" ? initialTask.id : undefined);
  const wantsSkillTask = hostConnected && mode === "skilltask";
  const skillTasks = useFetch(wantsSkillTask ? api.worldSkillTasks : null, wantsSkillTask ? `world-skill-tasks-${saveReadAt}` : "");
  const skillTask = wantsSkillTask ? skillTasks.value?.find((t) => t.id === skillTaskId) : undefined;
  const [guildFilter, setGuildFilter] = useState<ReturnType<typeof taskGroup>>(initialMode === "pets" ? "pets" : "skilltask");
  const skillGroup = skillTask ? taskGroup(skillTask) : guildFilter;
  const guildGroup = mode === "task" ? "task" : skillGroup;
  const guildChoices = useMemo(() => skillTasks.value?.filter((t) => taskGroup(t) === skillGroup), [skillTasks.value, skillGroup]);
  const chooseMaster = skillTask?.key === "slayer" && !skillTask.master && !skillTask.equipItem;
  const wantsSlayer = hostConnected && (mode === "slayer" || chooseMaster);
  const slayer = useFetch(wantsSlayer ? api.worldSlayer : null, wantsSlayer ? `world-slayer-${saveReadAt}` : "");
  const assignment = slayer.value?.assignments.find((t) => t.master.id === masterId);
  useEffect(() => {
    if (!wantsSlayer || !slayer.value) return;
    if (!masterId || (chooseMaster && !assignment)) {
      // Start on the assignment closest to completion. Keep the chosen master across saves.
      const open = slayer.value.assignments.filter((a) => !a.locked);
      const first = open.sort((a, b) => (a.length - a.progress) - (b.length - b.progress))[0] ?? slayer.value.assignments[0];
      if (first) setMasterId(first.master.id);
    }
    if (mode === "slayer" && slayerCount === undefined)
      setSlayerCount(slayerMeasure === "coins" ? slayer.value.coins + 1000 : slayerMeasure === "level" ? Math.min(VIRTUAL_CAP, slayer.value.level + 1) : 1);
  }, [wantsSlayer, slayer.value, masterId, slayerMeasure, slayerCount, mode, chooseMaster, assignment]);
  const invalidSlayer = mode === "slayer" && (!assignment || assignment.locked || !!slayer.error || !slayerCount ||
    !validCount(slayerCount) || (slayerMeasure === "level" && slayerCount > VIRTUAL_CAP));
  const [taskId, setTaskId] = useState<string | undefined>(initialTask?.mode === "task" ? initialTask.id : undefined);
  const [secondTaskId, setSecondTaskId] = useState<string | undefined>(initial?.secondTaskId);
  const manual = [...(mode === "kills" ? [primary] : []), ...(extra === "kills" ? [secondary] : [])];
  const wantsFight = hostConnected && manual.length > 0;
  const setup = useFetch(wantsFight ? () => api.combatSetup({}) : null, wantsFight ? "world-combat" : "");
  const picker = { enemies: enemies.value ?? [], stances: setup.value?.allStances ?? [] };
  const wantsTask = hostConnected && (mode === "task" || extra === "task");
  const withTaskId = mode === "task" && extra === "task" ? taskId : undefined;
  const tasks = useFetch(wantsTask ? () => api.worldCombatTasks(withTaskId) : null, wantsTask ? `world-tasks-${saveReadAt}-${withTaskId ?? ""}` : "");
  const task = mode === "task" ? tasks.value?.find((t) => t.id === taskId) : undefined;
  const second = extra === "task" ? tasks.value?.find((t) => t.id === secondTaskId && t.id !== withTaskId) : undefined;
  const timedBoss = !!(task?.timeLimitMs || second?.timeLimitMs);
  const invalidTask = (mode === "task" && (!task || !!task.unavailable)) || (extra === "task" && (!second || !!second.unavailable))
    || (chooseMaster && (!assignment || assignment.locked || !!slayer.error))
    || (wantsTask && !!tasks.error) || (wantsSkillTask && (!skillTask || !!skillTask.unavailable || !!skillTasks.error));
  const estimate = manual.some(estimateOnly);
  const pairWith = (kind?: "task" | "kills") => {
    setExtra(kind);
    setSecondTaskId(undefined);
    if (kind === "kills") setSecondary(mode === "kills"
      ? { ...defaultFight, enemy: primary.enemy, enemies: primary.enemies, measure: primary.measure === "kills" ? "damage" : "kills" }
      : defaultFight);
  };
  const drops = useFetch(hostConnected ? api.worldDrops : null, hostConnected ? "world-drops" : "");
  const [item, setItem] = useState<string>();
  const [quantity, setQuantity] = useState(100);
  const [activity, setActivity] = useState<ActionChoice>({ skill: "woodcutting", rows: [], count: 100 });
  const [scratch, setScratch] = useState(false);
  const [product, setProduct] = useState<ItemChoice>(
    initialItems?.[0] ? { item: initialItems[0].item.id, quantity: initialItems[0].quantity } : { quantity: 100 });
  const [technique, setTechnique] = useState<TechniqueChoice>();
  const invalidProduct = (mode === "item" || mode === "sell") && (!product.item || !product.quantity || !validCount(product.quantity));
  const invalidAction = mode === "actions" && (!activity.rows.length || !activity.count || !validCount(activity.count));
  const [fight, setFight] = useState(initial?.combatSuppliers ?? false);
  const [fightSupplies, setFightSupplies] = useState(initial ? initial.fightSupplies !== false : plan.fightSupplies);
  const [firstSupplies, setFirstSupplies] = useState<boolean>();
  const [prayerFights, setPrayerFights] = useState(initial?.combatSuppliers ?? false);
  const [bestLoot, setBestLoot] = useState(initial?.alwaysBestLoadout ?? false);
  const [lootEnemies, setLootEnemies] = useState<string[]>(initial?.bestLoadout ?? []);
  const [skill, setSkill] = useState(initialTraining?.skill ?? (initialMode === "combat" ? "attack" : "woodcutting"));
  const [trainingChoice, setTrainingChoice] = useState<TrainingChoice>({
    trainWith: initialTraining?.trainWith, trainAt: initialTraining?.trainAt,
  });
  const invalidTraining = mode === "goal" && trainingChoice.rows?.length === 0;
  const [target, setTarget] = useState<number | undefined>(initialTraining?.targetLevel);
  const [hours, setHours] = useState(initial?.hours ?? 4);
  const [free, setFree] = useState(initial?.freeInputs ?? false);
  const [lists, setLists] = useState<PlanItemLists>({ whitelist: initial ? initial.whitelist ?? [] : plan.whitelist, blacklist: initial ? initial.blacklist ?? [] : plan.blacklist });
  const [protectLocked, setProtectLocked] = useState(initial ? !!initial.protectLocked : plan.rules.protectLocked);
  const [keep, setKeep] = useState(initial ? initial.keep ?? {} : plan.rules.keep);
  const [gatherPlanting, setGatherPlanting] = useState(initial ? !!initial.gatherPlanting : true);
  const [repairPastures, setRepairPastures] = useState(initial?.repairPastures ?? false);
  const [gatherUpkeep, setGatherUpkeep] = useState(initial?.gatherUpkeep ?? false);
  const [customLoadout, setCustomLoadout] = useState<PlanLoadout | undefined>(initial?.loadout);
  const [goals, setGoals] = useState<WorldRefGoal[] | undefined>(initial?.goals);
  const [queue, setQueue] = useState<QueuedGoal[]>(() => (initialItems ?? []).slice(1).map(({ item, quantity }) => ({
    id: newGoalId(), step: { mode: "item", item: item.id, quantity }, names: [item.name],
  })));
  const [mergeShared, setMergeShared] = useState(false);
  const activityGoal = mode === "actions" || mode === "technique";
  const canList = mode === "goal" || activityGoal || mode === "item" || mode === "sell" || mode === "note" || mode === "drops" || (mode === "kills" && !extra);
  const selectedTechnique = techniqueGoal(technique, scratch && !free);
  const then = canList ? queue.map(({ step }) => (step.mode === "actions" || step.mode === "technique") && free ? { ...step, fromScratch: false } : step) : [];
  const onlyNotes = mode === "note" && then.every(g => g.mode === "note");
  const manualOnly = (mode === "sell" || mode === "note") && then.every(g => g.mode === "sell" || g.mode === "note");
  const firstLevels = [skill, ...trainingChoice.trainWith ?? []];
  const levels = [...(mode === "goal" ? firstLevels : []), ...then.flatMap(g => g.mode === "goal" ? [g.skill, ...g.trainWith ?? []] : [])];
  const laterItems = then.flatMap(g => g.mode === "item" ? [g.item] : []);
  const laterDrops = then.flatMap(g => g.mode === "drops" ? [g.item] : []);
  const hasDrops = mode === "drops" || laterDrops.length > 0;
  const laterFights = then.some(g => g.mode === "kills");
  const currentLevels = firstLevels.map(k => skills.value?.find(s => s.key === k)?.level ?? 1);
  const level = Math.min(...currentLevels);
  const goalLevel = target ?? Math.min(VIRTUAL_CAP, currentLevels[0] + 1);
  const outlook = mode === "skilltask" ? guildOutlook(skillTask)
    : mode === "slayer" && slayerMeasure === "level" ? singleOutlook("Slayer", slayer.value?.level, slayerCount || undefined)
    : levelOutlook(skills.value ?? [], mode === "goal"
      ? [{ mode, skill, targetLevel: goalLevel, trainWith: trainingChoice.trainWith }, ...then] : then);
  const atLimit = mode === "goal" && level >= VIRTUAL_CAP && !then.length;
  const combatSkill = (k: string) => skills.value?.some((s) => s.key === k && s.combat);
  const training = levels.some(combatSkill);
  const searchTraining = (mode === "goal" && !trainingChoice.trainAt && combatSkill(skill))
    || then.some(g => g.mode === "goal" && !g.trainAt && combatSkill(g.skill));
  const skillingKey = (key: string) => skills.value?.some((s) => s.key === key && !s.combat);
  const nodeTask = mode === "skilltask" && !!skillTask?.nodeTask;
  const observationTask = mode === "skilltask" && !!skillTask?.observationTask;
  const ranchTask = mode === "skilltask" && !!skillTask?.ranchTask;
  const passiveTraining = mode === "skilltask" && !!skillTask?.passiveTraining;
  const savedSetup = ranchTask || passiveTraining;
  const chooseBank = !nodeTask && !observationTask && !onlyNotes;
  const chooseSources = chooseBank && !savedSetup && !manualOnly;
  const invalidReserve = chooseBank && Object.values(keep).some((n) => !validCount(n));
  const sourceList = canList && then.length > 0;
  const producer = skillTask?.passiveItem ? (skillTask.key === "farming" ? "farm" : "ranch") : undefined;
  const pastures = (passiveTraining && skillTask?.key === "ranching")
    || (chooseSources && producer === "ranch");
  const plots = chooseSources && producer === "farm";
  const findItem = mode === "item" || laterItems.length > 0 || (mode === "skilltask" && skillGroup === "equipment");
  const skilling = mode === "advance" ? !goals || goals.some((g) => skillingKey(g.skill))
    : findItem || activityGoal || (mode === "skilltask" && chooseSources &&
        (skillGroup === "skilltask" || (!!skillTask?.pet && !skillTask.combat))) ||
      levels.some(skillingKey) || then.some(g => g.mode === "actions" || g.mode === "technique");
  const prayerLevel = canList ? levels.includes("prayer")
    : mode === "advance" ? goals?.some((g) => g.skill === "prayer")
    : mode === "skilltask" && skillTask?.key === "prayer" && (skillTask.unit === "levels" || !!skillTask.pet);
  const fundPrayers = !free && !skilling && (prayerLevel || ((task?.minPrayerCost ?? 0) > 0 && (!extra || (second?.minPrayerCost ?? 0) > 0)));

  const combatSuppliers = fundPrayers ? prayerFights : skilling && (!free || findItem) && fight;
  const offerLoot = hasDrops || (mode === "skilltask" && !!skillTask?.combatItem) || combatSuppliers;
  const searchLoot = offerLoot && (bestLoot || lootEnemies.length > 0);
  const searchGear = searchLoot || laterFights || searchTraining || mode === "slayer" || mode === "kills" || mode === "task"
    || (mode === "advance" && goals?.some((g) => skills.value?.some((s) => s.key === g.skill && s.combat)))
    || (mode === "skilltask" && skillTask?.combat && !skillTask.combatItem && !skillTask.equipItem);
  const killChance = (
    (mode === "kills" && !extra && primary.measure === "kills") ||
    (mode === "task" && !extra && task?.measure === "kills" && !task.dungeon) ||
    (canList && then.some(g => g.mode === "kills" && g.measure === "kills")));
  const luckLabel = timedBoss ? "Boss kill chance" : mode === "skilltask" && skillGroup === "pets" ? "Pet chance"
    : !free && mode === "actions" && activity.skill === "hunting" && !then.length ? "Hunting supplies"
    : killChance && canList && then.length ? (free ? "Finish chance" : "Time and supply targets")
    : killChance ? (free ? "Fight time" : "Fight time and supplies") : "Finish chance";
  const showSupplies = chooseSources && !free && !!(offerLoot || training || searchGear);
  const usesSupplies = (kind: typeof mode | "guildrank", key?: string) => kind !== "note" && kind !== "sell" && (combatSuppliers
    || kind === "kills" || kind === "drops" || (kind === "goal" && !!key && !!combatSkill(key)));
  const overrideFirst = showSupplies && then.length && usesSupplies(mode, skill) ? firstSupplies : undefined;
  const overrideLater = (g: WorldSequenceGoal) => showSupplies && usesSupplies(g.mode, g.mode === "goal" ? g.skill : undefined);
  const requiresPrayers = !!prayerLevel || (task?.minPrayerCost ?? 0) > 0 || (second?.minPrayerCost ?? 0) > 0;
  const preferred = customLoadout ?? (!free ? skillTask?.paidLoadout : undefined) ?? DEFAULT_PLAN_LOADOUT;
  // A Prayer goal must allow prayers. Remember the preference for the next goal.
  const loadout: PlanLoadout = requiresPrayers ? { ...preferred, prayers: "search" } : preferred;

  const ask = () => {
    const stock = {
      whitelist: (savedSetup || !free) && lists.whitelist.length ? lists.whitelist : undefined,
      blacklist: lists.blacklist.length ? lists.blacklist : undefined,
      protectLocked: protectLocked || undefined,
      repairPastures: (pastures && repairPastures) || undefined,
      keep: Object.keys(keep).length ? keep : undefined,
    };
    const options = {
      ...stock, luck, freeInputs: free, combatSuppliers, alwaysBestLoadout: (offerLoot && bestLoot) || undefined,
      fightSupplies: showSupplies && !fightSupplies ? false : undefined,
      bestLoadout: offerLoot && lootEnemies.length ? lootEnemies : undefined,
      loadout: searchGear && customLoadout ? loadout : undefined,
      mergeShared: then.length && !free && mergeShared ? true : undefined,
      gatherPlanting: (plots && gatherPlanting && !free) || undefined,
      gatherUpkeep: (pastures && gatherUpkeep && !free) || undefined,
    };
    const other = extra === "kills" ? { secondFight: requestFight(secondary) } : { secondTaskId: second?.id };
    let req: WorldPlanRequest;
    switch (mode) {
      case "note":
        if (!note.trim()) return;
        req = { mode: "sequence", sequence: [{ mode, text: note.trim() }, ...then], ...(onlyNotes ? { protectLocked } : manualOnly ? stock : options) };
        break;
      case "sell":
        if (invalidProduct || !product.item || !product.quantity) return;
        req = { mode: "sequence", sequence: [{ mode, item: product.item, quantity: product.quantity }, ...then], ...(manualOnly ? stock : options) };
        break;
      case "goal": case "item": case "actions": case "technique": {
        let first: Exclude<WorldSequenceGoal, { mode: "note" | "sell" | "kills" | "drops" }>;
        if (mode === "goal") {
          if (invalidTraining) return;
          first = { mode, skill, targetLevel: goalLevel, rows: trainingChoice.rows, fromScratch: trainingChoice.fromScratch,
            trainWith: trainingChoice.trainWith, trainAt: trainingChoice.trainAt, fastestXp: trainingChoice.fastestXp };
        } else if (mode === "item") {
          if (invalidProduct || !product.item || !product.quantity) return;
          first = { mode, item: product.item, quantity: product.quantity, fromScratch: scratch };
        } else if (mode === "technique") {
          if (!selectedTechnique) return;
          first = selectedTechnique;
        } else {
          if (invalidAction || !activity.count) return;
          first = { mode, ...activity, count: activity.count, fromScratch: scratch && !free };
        }
        first = withHunting(first, hunting);
        if (!sourceList) req = { ...first, ...options };
        else if (mode === "goal" && !hunting && overrideFirst == null && then.every(g => g.mode === "goal") &&
          then.every(g => !g.sources && !g.rows && !g.fromScratch && !g.fastestXp && !g.trainWith && !g.trainAt && !g.hunting && (!overrideLater(g) || g.fightSupplies == null)))
          req = { ...first, then: then.map(g => ({ skill: g.skill, level: g.targetLevel })), ...options };
        else req = { mode: "sequence", sequence: [first, ...then], ...options };
        break;
      }
      case "slayer":
        if (!slayerCount || invalidSlayer) return;
        req = { mode, masterId, measure: slayerMeasure, ...options,
          ...(slayerMeasure === "level" ? { targetLevel: slayerCount } : { count: slayerCount }) };
        break;
      case "task": req = { mode, taskId, ...other, ...options }; break;
      case "skilltask":
        if (!skillTask || invalidTask) return;
        req = { mode, taskId: skillTask.id, ...(chooseMaster ? { masterId } : {}),
          ...(savedSetup ? { ...stock, ...(skillTask.pet && { luck }) } : observationTask ? { luck } : !nodeTask && options) };
        break;
      case "kills": {
        if (!validFight(primary)) return;
        const first = requestFight(primary);
        req = sourceList ? { mode: "sequence", sequence: [{ mode, ...first }, ...then], ...options }
          : { mode, ...first, ...other, ...options };
        break;
      }
      case "drops":
        if (!item || !validCount(quantity)) return;
        req = sourceList ? { mode: "sequence", sequence: [{ mode, item, quantity }, ...then], ...options }
          : { mode, item, quantity, ...options };
        break;
      case "advance": req = { mode, hours, ...options, goals }; break;
    }
    if (req.sequence) {
      req.sequence = req.sequence.map((g, i) => ({
        ...withHunting(g, hunting), fightSupplies: !i ? overrideFirst : overrideLater(g) ? g.fightSupplies : undefined,
      }));
    }
    onRun({ ...req, sources: initial?.sources, farming: initial?.farming });
  };

  // Keep the draft when the user opens a result, without leaving any
  // hidden controls or save-dependent requests running.
  if (!open) return null;
  return (
    <section className="planner-card next-ask">
      <div className="planner-card-head"><h3>{title ?? "Plan from your save"}</h3></div>
      {standalone && !initial && <p className="planner-hint">This goal runs separately. Starting it switches Following. Your ordered goals stay saved.</p>}
      <div className="next-ask-row">
        {!nodeTask && (!savedSetup || skillTask?.pet) && (timedBoss || killChance || mode === "goal" || mode === "item" || ((mode === "note" || mode === "sell") && !manualOnly) || mode === "skilltask" || (skilling && !free && (fight || activityGoal)) || mode === "slayer" || hasDrops) && (
          <label className="field field--inline" data-help="next.luck">
            <span className="field-label">{luckLabel}</span>
            <Select value={luck} onChange={(v) => setLuck(v as typeof luck)} aria-label={luckLabel}>
              {LUCK_LEVELS.map((l) => (
                <option key={l.value} value={l.value}>
                  {l.label}<span className="chance-note"> · {l.hint}</span>
                </option>
              ))}
            </Select>
          </label>
        )}
      </div>

        <div className="next-ask-row">
          {tab === "task" && (
            <div className="segmented" role="radiogroup" aria-label="Guild task type" data-help="next.guildType">
              {([["task", "Fights"], ["skilltask", "Skilling"], ["levels", "Levels, Slayer & loot"], ["equipment", "Equipment"], ["pets", "Pets"]] as const).map(([v, label]) => (
                <button key={v} type="button" role="radio" aria-checked={guildGroup === v}
                  data-help={v === "equipment" ? "next.equipment" : v === "pets" ? "next.pet" : undefined}
                  className={guildGroup === v ? "segmented-btn segmented-btn--active" : "segmented-btn"}
                  onClick={() => {
                    if (v === guildGroup) return;
                    setMode(v === "task" ? v : "skilltask");
                    if (v !== "task") setGuildFilter(v);
                    setSkillTaskId(undefined);
                    pairWith();
                  }}>
                  {label}
                </button>
              ))}
            </div>
          )}
          {mode === "note" ? (
            <ChecklistInput text={note} onChange={setNote} />
          ) : mode === "goal" ? (
            <>
              <div className="field field--inline" data-help="next.skill">
                <span className="field-label">Skill</span>
                <SkillPicker skills={skills.value ?? []}
                  value={skill}
                  onChange={(v) => {
                    setTrainingChoice({});
                    if (v === "slayer" && !then.length) {
                      setMode("slayer");
                      setSlayerMeasure("level");
                      setSlayerCount(undefined);
                      return;
                    }
                    setSkill(v);
                    setTarget(undefined);
                  }}
                />
              </div>
              <label className="field field--inline" data-help="next.target">
                <span className="field-label">{goalLevel > SKILL_CAP ? "to virtual level" : "to level"}</span>
                <input
                  className="input next-num"
                  type="number"
                  min={Math.min(VIRTUAL_CAP, level + 1)}
                  max={VIRTUAL_CAP}
                  value={goalLevel}
                  onChange={(e) => setTarget(Math.max(1, Math.min(VIRTUAL_CAP, Math.floor(Number(e.target.value) || level + 1))))}
                />
              </label>
              {skills.value && <TrainingInputs skill={skill} skills={skills.value} saveReadAt={saveReadAt} value={trainingChoice} onChange={setTrainingChoice} spot={initialTraining} />}
            </>
          ) : mode === "item" || mode === "sell" ? (
            <ItemInputs value={product} onChange={setProduct} scratch={scratch} sale={mode === "sell"} />
          ) : mode === "technique" ? (
            <TechniqueInputs value={technique} onChange={setTechnique} saveReadAt={saveReadAt} />
          ) : mode === "actions" ? (
            <ActionInputs value={activity} onChange={setActivity} skills={skills.value ?? []} saveReadAt={saveReadAt} />
          ) : mode === "slayer" ? (
            <SlayerInputs data={slayer.value} assignment={assignment} measure={slayerMeasure} count={slayerCount ?? ""}
              onMaster={setMasterId} onMeasure={(m) => { setSlayerMeasure(m); setSlayerCount(undefined); }} onCount={setSlayerCount} error={slayer.error} />
          ) : mode === "skilltask" ? (
            <>
              <SkillTaskPicker key={guildGroup} group={skillGroup} tasks={guildChoices} loading={skillTasks.loading}
                value={skillTaskId} onChange={(id) => { setGuildFilter(skillGroup); setSkillTaskId(id); }} />
              {chooseMaster && <MasterPicker data={slayer.value} assignment={assignment} onMaster={setMasterId} />}
            </>
          ) : mode === "kills" || mode === "task" ? (
            <>
              {mode === "kills" ? (
                <EnemyPicker {...picker} value={primary} onChange={setPrimary} position={extra ? 1 : undefined} />
              ) : (
                <GuildPicker tasks={tasks.value} loading={tasks.loading} value={taskId} paired={!!extra} onChange={(id) => {
                  setTaskId(id);
                  setSecondTaskId(undefined);
                }} />
              )}
              {extra === "kills" && <EnemyPicker {...picker} value={secondary} onChange={setSecondary} position={2} />}
              {extra === "task" && (mode === "kills" || (task && !task.unavailable)) && (
                <GuildPicker key={withTaskId ?? "guild"} tasks={tasks.value} loading={tasks.loading} value={secondTaskId}
                  onChange={setSecondTaskId} first={withTaskId} second />
              )}
              {extra ? (
                <button type="button" className="btn btn--ghost btn--small" data-help="next.combatPair" onClick={() => pairWith()}>
                  {extra === "task" && mode === "task" ? "Remove second task" : "Remove second goal"}
                </button>
              ) : (mode === "kills" ? !then.length && validFight(primary) : task && !task.unavailable) && (
                <>
                  <button type="button" className="btn btn--ghost btn--small" data-help="next.combatPair" onClick={() => pairWith("kills")}>
                    {mode === "kills" ? "Pair with another enemy goal" : "Add an enemy goal"}
                  </button>
                  <button type="button" className="btn btn--ghost btn--small" data-help="next.guildPair" onClick={() => pairWith("task")}>
                    {mode === "kills" ? "Pair with a Guild task" : "Add a second task"}
                  </button>
                </>
              )}
            </>
          ) : mode === "drops" ? (
            <DropInputs drops={drops.value ?? []} item={item} onItem={setItem} quantity={quantity} onQuantity={setQuantity} />
          ) : (
            <label className="field field--inline" data-help="next.hours">
              <span className="field-label">Hours</span>
              <input
                className="input next-num"
                type="number"
                min={0.5}
                step={0.5}
                value={hours}
                onChange={(e) => setHours(Math.max(0.5, Number(e.target.value) || 1))}
              />
            </label>
          )}
          {(mode === "item" || (activityGoal && !free)) && (
            <label className="toggle" data-help="next.scratch">
              <input type="checkbox" checked={scratch} onChange={(e) => setScratch(e.target.checked)} />
              Start from scratch
            </label>
          )}
          {chooseSources && (
            <label className="toggle" data-help="next.free">
              <input type="checkbox" checked={free} onChange={(e) => setFree(e.target.checked)} />
              Inputs are free
            </label>
          )}
          {chooseBank && !manualOnly && (
            <label className="toggle" data-help="next.protectLocked">
              <input type="checkbox" checked={protectLocked} onChange={(e) => setProtectLocked(e.target.checked)} />
              Protect locked bank stock
            </label>
          )}
          {skilling && (!free || findItem) && (
            <label className="toggle" data-help="next.combatSuppliers">
              <input type="checkbox" checked={fight} onChange={(e) => setFight(e.target.checked)} />
              {findItem ? "Include combat" : "Fight for supplies"}
            </label>
          )}
          {fundPrayers && (
            <label className="toggle" data-help="next.prayerSuppliers">
              <input type="checkbox" checked={prayerFights} onChange={(e) => setPrayerFights(e.target.checked)} />
              Fight for Prayer supplies
            </label>
          )}
          {showSupplies && (
            <label className="toggle" data-help="next.fightSupplies">
              <input type="checkbox" checked={fightSupplies} onChange={(e) => setFightSupplies(e.target.checked)} />
              Plan fight supplies as steps
            </label>
          )}
          {offerLoot && (
            <label className="toggle" data-help="next.bestLoadout">
              <input type="checkbox" checked={bestLoot} onChange={(e) => setBestLoot(e.target.checked)} />
              Compare gear for top 4 loot sources
            </label>
          )}
          <button type="button" className="btn btn--primary" data-help="next.go"
            disabled={atLimit || invalidReserve || manual.some((f) => !validFight(f)) || invalidTask || invalidSlayer || invalidAction || invalidTraining || invalidProduct || (mode === "technique" && !selectedTechnique) || (mode === "drops" && (!item || !validCount(quantity)))
              || (mode === "advance" && goals?.length === 0) || (mode === "note" && !note.trim())}
            onClick={ask}>
            {initial ? "Apply changes" : standalone ? "Start separate plan" : "Preview"}
          </button>
        </div>
        <ForecastNotice range={outlook} preview />
        {offerLoot && bestLoot && <p className="next-forecast" role="status">
          Comparing gear for loot sources can add several minutes to planning.
        </p>}
        {showSupplies && !fightSupplies && <p className="planner-hint" data-help="next.fightSupplies">
          Fights spend bank stock first. Missing consumables go on the shopping list. Their acquisition time is excluded.
        </p>}
        {showSupplies && then.length > 0 && usesSupplies(mode, skill) && (
          <FightSupplyChoice number={1} plan={fightSupplies} value={overrideFirst} onChange={setFirstSupplies} />
        )}
        {chooseBank && <ItemLists lists={lists} onChange={setLists} free={free && !savedSetup} keep={keep} onKeep={setKeep} />}
        {invalidReserve && <p className="sim-error" role="alert">In Item lists, enter a whole number from 1 to 2,147,483,647 for each amount to keep.</p>}
        {plots && (free ? <p className="planner-hint" data-help="next.gatherPlanting">Free action inputs leave planting supplies limited to your bank.</p> :
          <label className="toggle" data-help="next.gatherPlanting">
            <input type="checkbox" checked={gatherPlanting} onChange={(e) => setGatherPlanting(e.target.checked)} />
            Gather missing planting supplies
          </label>
        )}
        {pastures && chooseSources && (free ?
          <p className="planner-hint" data-help="next.gatherUpkeep">Free action inputs leave pasture supplies limited to your bank and running Grain Mill.</p> :
          <label className="toggle" data-help="next.gatherUpkeep">
            <input type="checkbox" checked={gatherUpkeep} onChange={(e) => setGatherUpkeep(e.target.checked)} />
            Gather missing feed{repairPastures && " and repair materials"}
          </label>
        )}
        {pastures && <label className="toggle" data-help="next.repairPastures">
          <input type="checkbox" checked={repairPastures} onChange={(e) => setRepairPastures(e.target.checked)} />
          Plan enclosure repairs below 75% maintenance
        </label>}
        {offerLoot && <LootEnemies enemies={picker.enemies} selected={lootEnemies} onChange={setLootEnemies} automatic={bestLoot}
          item={mode === "drops" ? item : laterDrops[0] ?? (mode === "item" ? product.item : skillTask?.combatItem?.id)} saveReadAt={saveReadAt} />}
        {searchGear && (
          <details className="next-loadout">
            <summary data-help="next.loadout">Combat loadout · {loadoutSummary(loadout)}{!customLoadout && " (recommended)"}</summary>
            <div>
              <LoadoutOptions value={loadout} onChange={(patch) => setCustomLoadout({ ...preferred, ...patch })}
                requiresPrayers={requiresPrayers} />
              <button type="button" className="btn btn--ghost btn--small" data-help="next.resetLoadout"
                disabled={!customLoadout} onClick={() => setCustomLoadout(undefined)}>Reset to recommended</button>
            </div>
          </details>
        )}
        {mode === "advance" ? (
          <GoalsEditor goals={goals} onChange={setGoals} skills={skills.value ?? []} />
        ) : canList ? (
          <details className="next-loadout" open={queue.length > 0}>
            <summary data-help="next.then">Additional goals{queue.length > 0 && " · " + queue.length}</summary>
            <SequenceEditor spot={initialTraining} goals={queue} onChange={setQueue} skills={skills.value ?? []}
            supplies={showSupplies ? { plan: fightSupplies, applies: overrideLater } : undefined}
            enemies={picker.enemies} initialStances={wantsFight ? picker.stances : undefined} drops={drops.value ?? []} free={free} saveReadAt={saveReadAt} />
          </details>
        ) : null}
        {!!then.length && !free && !manualOnly && (
          <label className="toggle" data-help="next.mergeShared">
            <input type="checkbox" checked={mergeShared} onChange={(e) => setMergeShared(e.target.checked)} />
            Make shared supplies first when it’s as fast or faster
          </label>
        )}
        {atLimit && <p className="planner-hint" data-help="next.target">
          You’ve reached virtual level {VIRTUAL_CAP}. Choose another skill or plan a different goal.
        </p>}
        {training && (
          <p className="planner-hint" data-help="next.training">
            {searchTraining
              ? "Combat training compares enemies and gear you own for goals without a chosen setup."
              : "The simulator rechecks your chosen setup as you gain levels. If it can’t finish, the plan stops."}
            {levels.includes("slayer") && " Level lists use current assignments only. Use Slayer for future draws."}
          </p>
        )}
        {mode === "item" && (
          <p className="planner-hint">
            {scratch ? "Count new gains, even if you spend them. Starting stock is set aside."
              : "Count what you already have, including toolbelt consumables and worn ammunition."}
            {" "}Compare skilling, upgrades, containers and purchases{fight ? " with combat" : ""}.
          </p>
        )}
        {hasDrops && (
          <p className="planner-hint">{drops.error ?? `Each combat drop goal counts new loot from its starting save, even if you spend it. Luck sets the time estimate for random drops${searchLoot ? "" : " with your current setup"}.`}</p>
        )}
        {mode === "skilltask" && (
          <>
            <SkillTaskHint task={skillTask} chosen={skillTaskId} error={skillTasks.error} loading={skillTasks.loading} count={guildChoices?.length} />
            {chooseMaster && (
              <p className="planner-hint">{slayer.error ?? (assignment?.locked ? "This enemy is locked. Choose another assignment."
                : assignment && skillTask?.pet ? "Earn Slayer XP on this master’s assignments. Check the new enemy after each draw."
                : assignment ? "Continue with this master’s future assignments until you reach the required Slayer level." : null)}</p>
            )}
          </>
        )}
        {mode === "task" && (
          <p className="planner-hint" aria-live="polite">
            {tasks.error ?? task?.unavailable ?? second?.unavailable ?? (!task
              ? tasks.loading ? "Reading Guild progress…" : taskId ? "This task is no longer unfinished. Choose another task."
              : tasks.value?.length ? "Search by skill or requirement. Select a grey task to see why it is unavailable."
              : "No unfinished combat tasks."
              : extra !== "task" ? `${formatNumber(task.max - task.progress)} ${guildUnits(task, task.max - task.progress)} left. ${guildSearch(task)} Following uses the Guild's saved progress.`
              : tasks.loading ? "Checking for shared fights…"
              : !second ? secondTaskId ? "The second task is no longer unfinished. Choose another or remove it."
              : "Choose another task. Possible shared fights appear first."
              : second.commonEnemies ? `${commonFights(second.commonEnemies)}. The search checks your gear and damage against both tasks.`
              : "These tasks need separate fights. The plan compares both orders using the same supplies.")}
          </p>
        )}
        {(task?.requiresSlayer || second?.requiresSlayer) && (
          <p className="planner-hint">Only the current assignments count for this estimate. Following checks the next save for new assignments.</p>
        )}
        {[...new Set([guildEvent(task), guildEvent(second)])].map(tip => tip &&
          <p key={tip} className="planner-hint" data-help="next.guildEvent">{tip}</p>)}
        {((task?.minPrayerCost ?? 0) > 0 || (second?.minPrayerCost ?? 0) > 0) && (
          <p className="planner-hint" data-help="next.prayers">
            {task?.measure === "prayerPoints" || second?.measure === "prayerPoints"
              ? "Each prayer counts at its base cost on the attack turns it uses, even when you preserve the points."
              : "Only active prayers count. The task checks their combined cost before discounts."}
            {" "}Fight supplies show the expected wallet cost after discounts and preservation.
            {fundPrayers && prayerFights && ` Supply fights use ${searchLoot ? "owned" : "your current"} gear with prayers off and estimate drops at their average rate.`}
          </p>
        )}
        {mode === "kills" && extra === "task" && (
          <p className="planner-hint" aria-live="polite">
            {tasks.error ?? second?.unavailable ?? (second
              ? `${formatNumber(second.max - second.progress)} ${units[second.measure]} left on the Guild task. ${guildSearch(second)}`
              : tasks.loading ? "Reading Guild progress…" : secondTaskId ? "Choose another unfinished task or remove the second goal."
              : "Pick a Guild task. A compatible fight can advance both goals.")}
          </p>
        )}
        {then.some(g => g.mode === "kills" && estimateOnly(g)) && <p className="planner-hint" data-help="next.then">
          This list includes an estimate-only fight. Following will stay on the previous plan.
        </p>}
        {!!manual.length && (
          <p className="planner-hint">
            {enemies.error ?? setup.error ?? (estimate
              ? "Estimate only. A hit threshold, style or stance prevents automatic tracking from saves."
              : extra ? "Enemy goals count from this save. A shared fight uses supplies once."
              : `Counts ${units[primary.measure]} ${primary.enemies?.length ? "across the selected enemies" : "against this enemy"} from the starting save.${then.length ? "" : " Pair goals to share fights, or use Then to start a new count."}`)}
            {manual.some((f) => f.measure === "damage" || f.measure === "hits") && " Only HP removed counts. Wards and overkill are excluded."}
            {manual.some((f) => f.measure === "evades") && " Each enemy attack that misses you counts once."}
          </p>
        )}
    </section>
  );
}

export function DropAdvice({ responses }: { responses: WorldResponse[] }) {
  return (
    <ul className="journey-branches" data-help="next.trackedDrops">
      {responses.map((r, i) => (
        <li key={i}>
          <div className="planner-hint">{r.activity} · {r.onReturn ? "On return" : "By " + hrs(r.byHours)} · {chance(r.chance)}</div>
          <strong>If {r.item} {r.dropped ? "drops" : "hasn’t dropped"}{r.onReturn && " by " + hrs(r.byHours)}</strong> → {r.what}
        </li>
      ))}
    </ul>
  );
}

function planTitle(result: WorldPlanResult): string {
  if (result.combatPair) return result.combatPair.goals.map((g) => g.name).join(" + ");
  switch (result.mode) {
    case "slayer": return result.slayer ? slayerTitle(result.slayer.status) : "Slayer";
    case "item": return result.production ? productTitle(result.production) : "Item";
    case "technique": return result.production ? productTitle(result.production) : "Agility technique";
    case "actions": return result.production ? `${result.skillName} · ${productTitle(result.production)}` : "Activities";
    case "kills": return combatTitle(result);
    case "task": return `Guild · ${result.skillName}`;
    case "skilltask": return result.production ? productTitle(result.production) : `${result.skillName} · Guild task`;
    case "drops": return `Collect ${formatNumber(result.quantity ?? 0)} × ${result.skillName} in combat`;
    case "advance": return `The next ${hrs(result.horizonHours)}`;
    case "sequence": return result.parts?.filter(p => !p.sharedFor).map((p) => p.note ? `Checklist · ${p.note}`
      : p.combat ? combatTitle(p) : p.quantity != null ? `Collect ${formatNumber(p.quantity)} × ${p.skillName} in combat`
      : p.production ? productTitle(p.production) : `${p.skillName} ${formatLevel(p.targetLevel)}${levelSuffix(p.levelChoice)}`).join(", then ") ?? "Goal list";
    case "goal": return result.parts && result.parts.length > 1
      ? result.parts.map((p) => `${p.skillName} ${formatLevel(p.targetLevel)}${levelSuffix(p.levelChoice)}`).join(", then ")
      : groupTitle(result.levelChoice, result.targetLevel) ?? `${result.skillName} ${formatLevelRange(result.fromLevel, result.targetLevel)}${levelSuffix(result.levelChoice)}`;
  }
}

const guildGoal = (t: WorldGuildTask): WorldPairGoal => ({
  id: t.id, name: t.label, progress: t.progress, max: t.max, measure: t.measure, guild: t,
});

function EnemySearchHint({ combat }: { combat?: WorldCombatGoal | null }) {
  const count = combat?.enemies?.length;
  const limit = combat?.searchLimit;
  if (!count || !limit || limit >= count) return null;
  return (
    <div className="planner-hint">
      Each gear search compares up to {limit} of {count} selected enemies.
      {!combat.trackingNote && " Following counts progress on all of them."}
    </div>
  );
}

function PairProgress({ goals }: { goals: WorldPairGoal[] }) {
  const guildOnly = goals.every((g) => g.guild);
  return (
    <ol className="next-guild-progress" data-help="next.guildProgress">
      {goals.map((g, i) => {
        const ref = g.guild?.skill ?? g.enemy;
        const c = g.combat;
        return (
          <li key={g.id}>
            <div className="next-guild-label">
              {ref?.icon && <img className="planner-step-icon" src={iconUrl(ref.icon)} alt="" />}
              <strong>{guildOnly ? "Task" : "Goal"} {i + 1} · {ref?.name ?? c?.enemies?.map(e => e.name).join(" or ")}</strong>
              <span>{g.progress >= g.max ? "Complete" : `${formatNumber(g.progress)} / ${formatNumber(g.max)} ${units[g.measure]}`}</span>
            </div>
            {g.guild ? (
              <>
                <div>{g.guild.label}</div>
                <div className="planner-hint">{g.guild.category} · {g.guild.points} Guild {g.guild.points === 1 ? "point" : "points"}</div>
              </>
            ) : c && (
              <>
                <div>{[c.minHit && `At least ${formatNumber(c.minHit)} HP per hit`, c.style, c.stance].filter(Boolean).join(" · ") || "Any style or stance"}</div>
                <div className="planner-hint">{c.trackingNote ?? "Counts from the starting save"}</div>
                <EnemySearchHint combat={c} />
              </>
            )}
          </li>
        );
      })}
    </ol>
  );
}

const fightAmount = (n: number) => n > 0 && n < 0.01 ? "<0.01" : n.toLocaleString(undefined, { maximumFractionDigits: 2 });

function EquipmentRisk({ penalty, details }: { penalty: WorldFightRisk["deathPenalty"]; details?: boolean }) {
  if (!penalty) return null;
  if (penalty.protected) return <>This setup protects your gear on death.</>;
  const { items, slots } = penalty;
  if (!items.length) return <>No equipped items are at risk.</>;
  return (
    <>
      <strong>{chance(items.length / slots)}</strong> chance of equipment loss per death ({items.length} of {slots} slots).
      {details && <>
        {" "}Each listed item has a 1 in {slots} chance of being selected.
        <div><strong>At risk</strong> {items.map(x => x.item.name + (x.stack ? " (stack)" : "")).join(", ")}</div>
        {items.some(x => x.stack) && <div>A stack loses 10% of the quantity equipped at death, rounded down, with a minimum loss of one.</div>}
      </>}
    </>
  );
}

function FightRisk({ fight, name }: { fight?: WorldFightRisk; name?: string }) {
  const deaths = fight?.deathsPerHour;
  if (!fight || (!deaths && !fight.deathPenalty)) return null;
  return (
    <p className="next-out" data-help="next.fightRisk">
      {name && `${name} · `}{!!deaths && `${fightAmount(deaths)} simulated deaths per hour. `}
      <EquipmentRisk penalty={fight.deathPenalty} />
      {" "}Death stops combat. The estimate assumes immediate restarts with gear intact.
    </p>
  );
}

export function HealthReplay({ risk, following }: { risk: WorldCombatRisk; following?: boolean }) {
  const end = risk.kills != null
    ? `before completing ${risk.kills.toLocaleString()} ${risk.kills === 1 ? "kill" : "kills"}`
    : following ? "during this step" : "over the fighting time shown";
  return (
    <p className={risk.deaths ? "next-out" : "planner-hint"} data-help="next.healthReplay">
      {following ? "This step" : "Combat"} from {risk.startHp}/{risk.maxHp} HP{risk.savedHp > risk.startHp && ` (capped from ${risk.savedHp} saved)`} ·{" "}
      {risk.deaths
        ? <><strong>{risk.deaths} of {risk.samples} replays</strong> ended in death {end}.</>
        : <>No deaths {end} in {risk.samples} replays. A death is still possible.</>}
      {risk.steps > 1 && ` HP carried across ${risk.steps} combat steps.`}
      {risk.deaths > 0 && risk.lossChance != null && risk.lossChance > 0 &&
        ` Across all replays, the estimated chance of a first death with gear loss was ${chance(risk.lossChance)}.`}
    </p>
  );
}

function FightTime({ time }: { time: WorldCombatTiming }) {
  const duration = (hours: number) => hours < 1 / 60 ? `${Number((hours * 3600).toFixed(1))} s` : elapsedClock(hours);
  const target = chance(time.chance);
  const paid = time.suppliedByLuck != null;
  const finish = time.uninterrupted;
  const kills = `${time.kills.toLocaleString()} ${time.kills === 1 ? "kill" : "kills"}`;
  const drop = time.drop;
  const rows = [
    { label: "Plan estimate", hours: time.estimateHours, done: time.byEstimate, supplied: time.suppliedByEstimate, uninterrupted: finish?.byEstimate },
    { label: `${target} target`, hours: time.atLuckHours, done: time.byLuck, supplied: time.suppliedByLuck, uninterrupted: finish?.byLuck },
  ];
  return (
    <details className="next-reference" data-help="next.combatTiming">
      <summary>
        {drop ? "Loot time" : "Fight time"} · {time.enemy} · {drop ? `${drop.quantity.toLocaleString()} × ${drop.name}` : kills}
        <span>Median {duration(time.medianHours)} · {!finish
          ? `${target} target ${duration(time.atLuckHours)}`
          : finish.atLuckHours != null
            ? `${target} target without stops in ${duration(finish.atLuckHours)}`
            : <strong className="next-out">{chance(finish.completed / time.samples)} without stops · No time estimate for {target}</strong>}</span>
      </summary>
      {drop && <p className="planner-hint">
        The plan shows {kills}. <strong>{drop.byKills} of {time.samples}</strong> replays got enough loot by then.
        {" "}Each replay ends on the kill that delivered the last item.
      </p>}
      <ExploreTable label={drop ? "Loot time replays" : "Kill time replays"}>
        <thead><tr>
          <th scope="col">Fight only</th><th scope="col" className="num">Time</th>
          <th scope="col" className="num">Finished</th>
          {paid && <th scope="col" className="num">With supplies</th>}
          {finish && <th scope="col" className="num">No stops</th>}
        </tr></thead>
        <tbody>
          {rows.map(r => <tr key={r.label}>
            <th scope="row">{r.label}</th><td className="num">{duration(r.hours)}</td>
            <td className="num">{r.done} of {time.samples}</td>
            {paid && <td className="num">{r.supplied} of {time.samples}</td>}
            {finish && <td className="num">{r.uninterrupted} of {time.samples}</td>}
          </tr>)}
        </tbody>
      </ExploreTable>
      {finish && <p className="planner-hint">
        <strong>{finish.completed} of {time.samples}</strong> finished without dying{paid && " or running short of supplies"}.
        {finish.atLuckHours != null && finish.byFinish != null
          ? ` Of those, ${finish.byFinish} did so within ${duration(finish.atLuckHours)}.`
          : ` Too few finished without a stop to estimate a time for the ${target} target.`}
      </p>}
      <p className="planner-hint">
        <strong>Finished</strong> includes immediate restarts with gear intact.
        {paid && <> <strong>With supplies</strong> also checks starting stock and rules out manual reloads.</>}
        {finish && <> <strong>No stops</strong> excludes every death, even with Protect Item.</>}
      </p>
    </details>
  );
}

function HuntingSupplies({ stock, from, shortages = 0, onItems }: {
  stock: WorldHuntingStock; from?: number; shortages?: number; onItems?: (targets: PlanQuantity[]) => void;
}) {
  const short = stock.covered < stock.chance;
  const count = `${stock.catches.toLocaleString()} ${stock.catches === 1 ? "catch" : "catches"}`;
  return (
    <details className={onItems ? "next-loot next-combat-stock" : "next-loot"} data-help="next.huntStock" open={!!onItems && short}>
      <summary>
        <span className={short ? "next-out" : undefined}>{short ? "Check hunting supplies" : "Hunting supplies"}</span>
        {onItems && ` · ${stock.animal}`}{from != null && from > 0 && ` at ${hrs(from)}`} · {chance(stock.covered)} chance stock lasts for {count}
      </summary>
      {shortages > 1 && <div>{shortages} hunts fall below your target. This is the first. Check each hunt in the steps below.</div>}
      <div>With the amounts below, supplies last in {chance(stock.prepared)} of hunts. Your target is {chance(stock.chance)}.</div>
      {stock.items.map(x => (
        <div key={x.item.id}>
          <strong>Have {x.ready.toLocaleString()} × {x.item.name}</strong>
          {" "}{x.available.toLocaleString()} usable at the start · {fightAmount(x.expectedUse)} expected use
          {x.ready > x.available && <span className="next-out"> · {(x.ready - x.available).toLocaleString()} short</span>}
        </div>
      ))}
      {short && <div>Time to get the missing supplies is outside this estimate.</div>}
      {onItems && stock.targets.length > 0 && stock.targets.every(t => validCount(t.quantity)) &&
        <button type="button" className="btn btn--ghost btn--small" data-help="next.huntTopUp"
          onClick={() => onItems(stock.targets)}>Plan starting stock</button>}
    </details>
  );
}

function CombatSupplies({ stock, onItems }: { stock: WorldCombatStock; onItems: (targets: PlanQuantity[]) => void }) {
  const short = stock.covered < stock.chance * stock.samples;
  const count = stock.drop ? `until ${stock.drop.quantity.toLocaleString()} × ${stock.drop.item.name} dropped`
    : stock.kills == null ? "planned duration" : `${stock.kills.toLocaleString()} ${stock.kills === 1 ? "kill" : "kills"}`;
  return (
    <details className="next-loot next-combat-stock" data-help="next.combatStock" open={short}>
      <summary>
        <span className={short ? "next-out" : undefined}>{short ? "Check supplies" : "Starting supplies"}</span>
        {" · "}{stock.enemy} · {count} · stock covered costs and bonuses in {stock.covered} of {stock.samples} replays
      </summary>
      <div>For the {chance(stock.chance)} target, these starting quantities covered {stock.prepared} of {stock.samples} replays together.</div>
      {stock.items.map(x => (
        <div key={x.item.id}>
          <strong>{x.equip ? "Equip" : "Have"} {x.ready.toLocaleString()} × {x.item.name}</strong>
          {x.planStart != null
            ? ` · ${x.planStart.toLocaleString()} usable before the plan, ${x.available.toLocaleString()} expected at fight start`
            : ` · ${x.available.toLocaleString()} available at fight start`}
          {short && x.ready > x.available && <span className="next-out"> · {(x.ready - x.available).toLocaleString()} short</span>}
          {x.reserve > 0 && ` · includes ${x.reserve.toLocaleString()} to keep bonuses active`}
          {x.withRefills != null && <div>Or equip {x.withRefills.toLocaleString()} and reload from drops during the fight.</div>}
        </div>
      ))}
      {stock.coveredWithRefills > stock.covered &&
        <div>With manual refills, available stock covered {stock.coveredWithRefills} of {stock.samples} replays.</div>}
      {short && <div>Extra supplies and time to refill are outside the estimate.</div>}
      {stock.targets.length > 0 &&
        <button type="button" className="btn btn--ghost btn--small" data-help="next.combatTopUp"
          onClick={() => onItems(stock.targets)}>Plan extra supplies</button>}
    </details>
  );
}

function SkillFood({ stretches }: Pick<WorldPlanResult, "stretches">) {
  const meals = stretches.flatMap((s) => s.meal ? [s.meal] : []);
  if (!meals.length) return null;
  const supplies = new Map<string, number>();
  for (const { food, quantity, keepOne } of meals) {
    if (food && (quantity > 0 || keepOne)) supplies.set(food.name, (supplies.get(food.name) ?? 0) + quantity);
  }
  const atRisk = [...new Set(meals.filter((m) => m.risk).map((m) => m.skill === "agility" ? "Agility" : "Thieving"))];
  const hits = atRisk.length > 0;
  const deadly = meals.some((m) => m.risk === "deadly");
  return (
    <p className={deadly ? "next-out" : "planner-hint"} data-help="next.skillFood">
      {supplies.size > 0 && <strong>{[...supplies].map(([name, n]) =>
        n > 0 ? `Expect to use about ${formatNumber(Math.ceil(n))} × ${name}. ` : `Keep one ${name} in the bank for its bonus. `)}</strong>}
      {meals.some((m) => !m.food) && "No food is selected for a step that can deal damage. "}
      {meals.some((m) => m.food && m.risk === "deadly") && "A single hit can kill you before auto-eat. "}
      {hits && supplies.size > 0 && "Bring extra food for unlucky hits. "}
      {hits && `Death stops ${atRisk.join(" or ")} and can cost a toolbelt item. Timing assumes you survive.`}
    </p>
  );
}

function BossChances({ result }: { result: WorldPlanResult }) {
  const targets = new Map<string, { boss: string; seconds: number; attempts: number; miss: number; few: boolean }>();
  for (const { fight } of result.stretches) {
    if (!fight?.dungeon) continue;
    const { boss, samples, deadlines } = fight.dungeon;
    for (const d of deadlines) {
      const t = targets.get(d.goalId) ?? { boss: boss.name, seconds: d.timeMs / 1000, attempts: 0, miss: 1, few: false };
      t.attempts += fight.kills;
      t.miss *= (1 - d.inTime / samples) ** fight.kills;
      t.few ||= d.inTime < 5;
      targets.set(d.goalId, t);
    }
  }
  if (!targets.size) return null;
  return <div data-help="next.dungeon">
    {Array.from(targets, ([id, t]) => <p key={id} className="planner-hint">
      <strong>{fightAmount(t.attempts)} {t.attempts === 1 ? "clear" : "clears"}</strong>
      {" · "}{t.miss === 0 ? "The limit was met in every simulated clear for at least one setup" : `About ${chance(1 - t.miss)} chance of a qualifying kill`}
      {" · "}{t.boss} within {t.seconds} s including spawn time.
      {t.few && " Few simulated kills met this limit. The estimate is uncertain."}
    </p>)}
    <p className="planner-hint">Stop when the Guild task completes. Each estimate assumes independent attempts.</p>
  </div>;
}

export function FightDetails({ fight, measure, goals, changes, expanded }: {
  expanded?: boolean;
  fight: WorldLoot | WorldFight; measure?: WorldCombatMeasure; goals?: WorldPairGoal[]; changes?: string[];
}) {
  const amount = fightAmount;
  const item = (p: PlanQuantity) => `${amount(p.quantity)} × ${p.item.name}`;
  const loadout = fight.loadout;
  const drops = "target" in fight ? fight.otherDrops : fight.drops;
  const perKill = "target" in fight ? fight.chancePerKill : undefined;
  const progress = "target" in fight ? item(fight.target)
    : measure && measure !== "kills" && fight.progress != null ? `${amount(fight.progress)} ${units[measure]}` : undefined;
  const advances = "target" in fight ? undefined : fight.combatAdvances ?? fight.guildAdvances;
  const dungeon = "target" in fight ? undefined : fight.dungeon;
  const odds = (wins: number, runs: number) => chance(1 - (1 - wins / runs) ** fight.kills);
  const label = goals?.every((g) => g.guild) ? "Task" : "Goal";
  const credits = goals?.flatMap((t, i) => {
    if (!advances?.[t.id]) return [];
    const timer = dungeon?.deadlines.find(d => d.goalId === t.id);
    const gain = dungeon && timer ? `${odds(timer.inTime, dungeon.samples)} chance this step`
      : `+${amount(advances[t.id])} ${units[t.measure]}`;
    return [`${label} ${i + 1} ${gain}`];
  });
  const beforeKill = fight.kills === 0 && !dungeon && !("target" in fight)
    ? fight.xp.find(x => x.xp > 0) : undefined;
  const kills = beforeKill ? `+${amount(beforeKill.xp)} ${beforeKill.skill.name} XP before the next kill`
    : `${amount(fight.kills)} ${dungeon ? "boss " : ""}${fight.kills === 1 ? "kill" : "kills"}`;
  return (
    <details className="next-loot" data-help="next.loot" open={expanded}>
      <summary>
        {!!changes?.length && <strong data-help="next.setupChange">Change setup</strong>}
        {perKill != null ? "This route" : "Expected"} {credits?.length ? credits.join(" · ") : <>{progress && `${progress} · `}{kills}</>}
        {fight.slayer && ` · +${amount(fight.slayer.coins)} Slayer coins`}
        {!!fight.directGp && ` · +${amount(fight.directGp)} GP`}
        {loadout && ` · ${fightSetup(loadout)}`}
      </summary>
      {!!changes?.length && <div><strong>Changes</strong> {changes.join(", ")}</div>}
      {!!credits?.length && !dungeon && <div><strong>Expected kills</strong> {amount(fight.kills)}</div>}
      {dungeon && <div data-help="next.dungeon">
        <strong>{dungeon.area.name}</strong> · {dungeon.boss.name} · {kills}. Time and supplies include all waves.
        {dungeon.deadlines.map(d => <div key={d.goalId}>
          <strong>Within {d.timeMs / 1000} s</strong> including spawn time · {d.inTime} of {dungeon.samples} simulated boss kills
          {" "}({chance(d.inTime / dungeon.samples)} per clear) · {odds(d.inTime, dungeon.samples)} chance of at least one this step
          {d.targetChance != null && ` · ${chance(d.targetChance)} target for this task`}
        </div>)}
      </div>}
      {"target" in fight && perKill != null && <div>
        <strong>{fight.target.item.name}</strong> {perKillChance(perKill)}
        {fight.minStack != null && ` · ${fight.minStack}${fight.minStack === fight.maxStack ? "" : `–${fight.maxStack}`} per drop`}
      </div>}
      {fight.slayer && <div>
        <strong>Assignment progress</strong> {fight.slayer.credits.map((x) => `${x.master.name} +${amount(x.progress)}`).join(", ")}
        {Math.abs(fight.slayer.paidKills - fight.kills) > 1e-8 &&
          ` · ${amount(fight.slayer.paidKills)} completed ${fight.slayer.paidKills === 1 ? "kill" : "kills"} including progress carried between steps`}
      </div>}
      {loadout && <CandidateGear c={loadout} />}
      {!!fight.prayerBaseCost && (
        <div data-help="next.prayers">
          <strong>Active prayers</strong> {loadout?.prayers.map((p) => p.name).join(" + ")}
          {" · "}Combined base cost {fight.prayerBaseCost}
          {!!fight.prayerActivation && ` · Have ${fight.prayerActivation} points ready to start`}
        </div>
      )}
      {(!!fight.deathsPerHour || !!fight.deathPenalty) && <div data-help="next.fightRisk">
        <strong>Risk</strong> {fight.deathsPerHour ? `${amount(fight.deathsPerHour)} simulated deaths per hour.` : "A replay from saved HP ended in a death."}
        {" "}<EquipmentRisk penalty={fight.deathPenalty} details />
      </div>}
      {!!fight.firstAttack?.length && <div data-help="next.firstAttack">
        <strong>Have ready for the first attack</strong> {fight.firstAttack.map(item).join(", ")}
      </div>}
      {fight.supplies.length > 0 && <div>
        <strong>{fight.firstAttack?.length ? "Expected use" : "Uses"}</strong> {fight.supplies.map(item).join(", ")}
      </div>}
      {fight.xp.length > 0 && <div><strong>XP</strong> {fight.xp.map((x) => `${amount(x.xp)} ${x.skill.name}`).join(", ")}</div>}
      {drops.length > 0 && <div><strong>{"target" in fight ? "Other loot" : "Loot"}</strong> {drops.map(item).join(", ")}</div>}
    </details>
  );
}

export function BatchNote({ batch }: { batch?: WorldPlanResult["batching"] }) {
  if (!batch) return null;
  const { originalHours, groupedHours, originalSwitches, groupedSwitches } = batch;
  const diff = groupedHours - originalHours;
  const time = Math.abs(diff) * 3600 < 0.5 ? "Same estimated time"
    : `${hrs(Math.abs(diff))} ${diff > 0 ? "longer" : "faster"} (${chance(Math.abs(diff) / originalHours)})`;
  return (
    <div className="planner-hint" data-help="next.batching">
      <strong>Grouped supplies</strong> · {originalSwitches} → {groupedSwitches} activity switches · {time}
    </div>
  );
}

export function CombatStopNotice({ name, reason, dismiss }: { name?: string; reason?: string; dismiss?: () => void }) {
  return (
    <section className={`planner-card ${dismiss ? "next-track" : "next-answer"}`} data-help="next.combatStop">
      <div className="planner-card-head">
        <h3>{dismiss ? "Following stopped" : "Combat plan stopped"}{name && ` · ${name}`}</h3>
        {dismiss && <button type="button" className="btn btn--ghost btn--small" data-help="next.stop" onClick={dismiss}>Dismiss</button>}
      </div>
      <p className="next-out" role="alert">{reason}</p>
      {!dismiss && <p className="planner-hint">Any plan already in Following stays active.</p>}
    </section>
  );
}

export function ForecastNotice({ range, preview }: { range?: LevelRange; preview?: boolean }) {
  if (!range) return null;
  const { name, from, to } = range;
  return (
    <p className="next-forecast" data-help="next.longRange" role="status">
      <strong>Long-range estimate · {name} {formatLevelRange(from, to)}</strong>
      {preview
        ? ` Planning more than ${NEAR_TERM_LEVELS} levels ahead can take longer. Later steps are less certain.`
        : <> Gear and supplies can change the route and timing. Check again after {NEAR_TERM_LEVELS} levels.</>}
    </p>
  );
}

/** The answer: next step, time and confidence, why, the plan's stretches, the other ways and upgrades, saving it. */
export function PlanView({ request, result, since, onItems, enemies }: {
  request: WorldPlanRequest; result: WorldPlanResult; since?: NamedPlan;
  onItems: (costs: PlanQuantity[]) => void;
  enemies: EnemySummary[];
}) {
  const { preview } = usePlan();
  const { lookup } = useGameData();
  const goal = result.mode !== "advance";
  const onlyNotes = result.parts?.every(p => p.note);
  const manualOnly = result.parts?.every(p => p.note || p.production?.sale);
  const sales = result.parts?.filter(p => p.production?.sale) ?? [];
  const shared = result.parts?.filter(p => p.sharedFor).length ?? 0;
  const skillTask = result.production?.guild;
  const hunts = result.stretches.flatMap(s => s.huntingStock ? [{ stock: s.huntingStock, from: s.from }] : []);
  const shortHunts = hunts.filter(h => h.stock.covered < h.stock.chance);
  const hunt = shortHunts[0] ?? hunts[0];
  const suppliedEarly = request.gatherPlanting && request.mode === "item" && request.item && result.reached &&
    result.sources?.[request.item]?.kind === "farm" && result.stretches.some(s => s.production?.products.some(p => p.item.id === request.item)) &&
    !result.passive?.some(line => line.products.some(p => p.item.id === request.item));
  const study = skillTask?.nodeTask || skillTask?.observationTask;
  const journal = skillTask?.journalTask;
  const pet = result.production?.pet;
  const passiveXp = result.production?.passiveXp;
  const firstChance = result.stretches.find((s) => s.production?.observationChance)?.production?.observationChance;
  const studyTarget = skillTask?.observationTask && result.confidence?.chances[0];
  const elapsed = study ? elapsedClock : hrs;
  const withOutputs = result.stretches.some(s => outputs(s).length > 0);
  const directLoot = result.mode === "drops" || !!skillTask?.combatItem;
  const loot = directLoot || result.stretches.some((s) => s.loot);
  const outlook = result.lootForecast;
  const theft = result.stretches.some((s) => s.production?.rolledItem);
  const lootSpent = directLoot ? result.stretches.reduce((total, { loot: fight }) =>
    total + (fight?.supplies.find((s) => s.item.id === fight.target.item.id)?.quantity ?? 0), 0) : 0;
  const unavailable = outlook?.samples === 0;
  const slayer = result.slayer;
  const combat = result.mode === "kills" || result.mode === "task" || !!slayer;
  const training = (result.mode === "sequence" || result.mode === "goal" || (!slayer && !directLoot && skillTask?.combat) || !goal) && result.stretches.some((s) => s.fight?.loadout);

  const searchedLoot = !!request.alwaysBestLoadout || !!request.bestLoadout?.length;
  const gearChanges = useMemo(() => {
    let previous: WorldFight["loadout"];
    return result.stretches.map((s) => {
      if (!training && !searchedLoot) return [];
      const next = s.fight?.loadout ?? s.loot?.loadout;
      if (!next && !s.loot) return [];
      const changes = previous && !next ? ["return to your saved gear"] : setupChanges(previous, next);
      previous = next;
      return changes;
    });
  }, [training, searchedLoot, result.stretches]);
  const guild = result.guildTask;
  const pair = result.combatPair ?? result.guildPair;
  const pairGoals = result.combatPair?.goals ?? result.guildPair?.tasks.map(guildGoal);
  const completeCount = pairGoals?.filter((g) => g.progress >= g.max).length ?? 0;
  const alreadyDone = pairGoals ? completeCount === pairGoals.length : slayer ? result.bestHours === 0
    : skillTask ? skillTask.progress >= skillTask.max : guild && guild.progress >= guild.max;
  const pairLabel = result.guildPair ? "tasks" : "goals";
  const grouped = result.batching || result.parts?.some(p => !!p.batching);
  const vsDefault = result.baselineHours != null && result.bestHours != null ? result.baselineHours - result.bestHours : 0;
  const risk = result.stretches.find((s) => ((s.fight ?? s.loot)?.deathsPerHour ?? 0) > 0)
    ?? result.stretches.find((s) => (s.fight ?? s.loot)?.deathPenalty);
  const evades = result.combat?.measure === "evades" || pairGoals?.some((g) => g.measure === "evades") || result.parts?.some(p => p.combat?.measure === "evades");
  const responses = result.confidence?.responses ?? [];
  const byLuck = result.confidence?.forked && result.confidence.responses !== undefined;
  const changes = useMemo(
    () => (since ? planDifferences(since, { name: "now", savedAt: new Date().toISOString(), request, result }) : []),
    [since, request, result],
  );
  if (result.combatStopped) return <CombatStopNotice name={planTitle(result)} reason={result.outOfReach} />;
  return (
    <>
      {since ? (
        <section className="planner-card" data-help="next.since">
          <div className="planner-card-head">
            <h3>“{since.name}” again, from your save now</h3>
          </div>
          <ul className="next-list">
            {changes.map((d, i) => (
              <li key={i}>{d}</li>
            ))}
          </ul>
          <p className="planner-hint">Save it under the same name to replace the old answer.</p>
        </section>
      ) : null}
      <section className="planner-card next-answer" data-help="next.next">
        <div className="planner-card-head">
          <h3>
            {result.skillIcon ? <img className="planner-step-icon" src={iconUrl(result.skillIcon)} alt="" /> : null}
            {result.guildPair ? "Two Guild tasks" : result.combatPair ? "Two combat goals" : planTitle(result)}
          </h3>
        </div>
        <ForecastNotice range={planOutlook(result)} />
        {skillTask && <SkillTaskSummary task={skillTask} />}
        <AppliedLists request={request} />
        <AppliedSources sources={result.sources} defaults={result.parts?.some(p => !!p.sources)} />
        {result.parts?.length === 1 && <AppliedSources sources={result.parts[0].sources} />}
        {request.gatherUpkeep && <p className="planner-hint" data-help="next.gatherUpkeep">
          Gather missing feed{request.repairPastures && " and repair materials"} as needed. The plan counts mill deliveries due by feeding time.
        </p>}
        {request.repairPastures && <p className="planner-hint" data-help="next.repairPastures">
          Repair affected enclosures by hand when shown.{!request.gatherUpkeep && " Materials come from available stock."}
        </p>}
        {suppliedEarly && <p className="planner-hint" data-help="next.gatherPlanting">
          You’ll reach the item target while gathering planting supplies, before a harvest is needed.
        </p>}
        <ReservedStock stock={result.reservedBank} request={request} />
        {request.alwaysBestLoadout && <p className="planner-hint" data-help="next.bestLoadout">Loot fights compare owned gear for the top four accessible enemies per item.</p>}
        {!!request.bestLoadout?.length && <p className="planner-hint" data-help="next.lootEnemies">
          Gear search requested for {request.bestLoadout.map(id => enemies.find(e => e.id === id)?.name ?? id).join(", ")} when eligible.
        </p>}
        {request.loadout && <p className="planner-hint" data-help="next.loadout">Combat loadout · {loadoutSummary(request.loadout)}</p>}
        {((result.targetLevel ?? 0) > SKILL_CAP || result.parts?.some((p) => p.targetLevel > SKILL_CAP)) && (
          <p className="planner-hint" data-help="next.target">
            Virtual levels track XP beyond 99. The timeline shows the in-game levels used for rates and unlocks.
          </p>
        )}
        {skillTask?.nodeTask && !alreadyDone && result.reached && (
          <p className="planner-hint" data-help="next.astrologyNodes">
            Study without consumables. At each unlock, choose any eligible node of that type in the named constellation.
            Following updates from the nodes you actually unlock.
          </p>
        )}
        {skillTask?.observationTask && !alreadyDone && result.reached && (
          <p className="planner-hint" data-help="next.astrologyEvents">
            {result.stretches.some((s) => s.production?.supplies.length)
              ? "Use the equipped potion for the studies shown, then continue without it. "
              : "Study without consumables. "}
            Stop as soon as the Guild records {formatNumber(skillTask.max)} {skillTask.max === 1 ? "sighting" : "sightings"}.
            Following updates the wait from each save.
          </p>
        )}
        {journal && !alreadyDone && result.reached && (
          <p className="planner-hint" data-help="next.journal">
            Hunt without bait using the method shown. {request.freeInputs ? "Inputs are free. " : "Gather supplies as needed. "}
            Following checks your journal and saved discoveries after each save.
          </p>
        )}
        {pet && skillTask?.pet && (
          <p className="planner-hint" data-help="next.pet">
            {request.freeInputs && "Inputs are free. "}
            {!request.loadout && pet.loadout?.nonConsumableToolbelt && "Use reusable combat tools only. "}
            {!request.loadout && pet.loadout?.prayers === "none" && "Leave prayers off. "}
            Stop when {skillTask.pet.name} unlocks. The game rolls once per XP gain, with a chance of
            {" "}XP gained ÷ {formatNumber(pet.scaleFactor)}. Following checks each save for the unlock.
          </p>
        )}
        {passiveXp && <p className="planner-hint" data-help="next.passiveXp">
          {skillTask?.key === "farming" ? "Uses planted crops, the selections on unlocked plots and the running Grain Mill."
            : "Uses the saved herd, automatic replacements and individual petting requests."}
          {" "}Other activities can run during these waits.
          {!result.reached && ` Another ${formatNumber(Math.ceil(passiveXp.target - passiveXp.to))} XP would still be needed${pet ? " for the selected chance" : ""}.`}
        </p>}
        {result.mode === "technique" && result.production?.technique && <p className="planner-hint" data-help="next.techniqueLevel">
          {productTitle(result.production, true)}. {!alreadyDone && "Technique XP is awarded at the end of each run."}
        </p>}
        {result.mode !== "sequence" && result.production && !passiveXp && !pet && !study && !journal && !alreadyDone && !slayer && <p className="planner-hint" data-help="next.materials">
          {result.mode === "item" && !result.production.fromScratch ? `${formatNumber(result.production.done)} already owned. `
            : result.production.fromScratch ? "Starting stock is set aside. " : ""}
          {request.freeInputs && !skillTask?.passiveItem && "Inputs are free. "}
          {skillTask?.herdSize ? result.reached && "Complete the purchases in order. The estimate assumes you can make them now."
            : skillTask?.ranchTask ? "Enclosure timers and automatic replacements come from your save."
            : skillTask?.passiveItem ? "The estimate includes complete batches. Following checks the Guild counter on every save."
            : skillTask?.equipItem && result.reached ? "The estimate covers getting the item. Equip it in the game to finish the task."
            : directLoot && result.quantity ? `Collect ${formatNumber(result.quantity)} × ${result.skillName} in combat.`
            : result.stretches.length > 0 && (skillTask?.unit === "levels" ? "The estimate includes XP as your levels change." : outlook
            ? "The timeline counts whole actions and the actual target stacks in this example."
            : "The timeline counts whole actions. Material quantities are averages.")}
        </p>}
        {pairGoals && <PairProgress goals={pairGoals} />}
        {(!!guild?.timeLimitMs || pairGoals?.some(g => g.guild?.timeLimitMs)) && <BossChances result={result} />}
        {slayer && <AssignmentProgress {...slayer.status} />}
        {guild && (
          <p className="planner-hint">
            {guildDetails(guild)} · {guildProgress(guild)} at the start
            {!alreadyDone && <strong> · {formatNumber(guild.max - guild.progress)} left</strong>}
            {!alreadyDone && guild.combatFood && ` · Auto Eat with ${guild.combatFood.name}`}
            {!alreadyDone && guild.searchLimit < guild.openEnemies && `. ${guildSearch(guild)}`}
          </p>
        )}
        {!request.freeInputs && request.fightSupplies === false && <p className="planner-hint" data-help="next.fightSupplies">
          This plan puts missing fight supplies on the shopping list by default. Allow extra time to get them.
        </p>}
        {result.merge && (
          <p className="planner-hint" data-help="next.mergeShared">
            {result.merge.applied
              ? <><strong>{shared} shared {shared === 1 ? "step" : "steps"} first.</strong> {hrs(result.merge.groupedHours)} total · {hrs(result.merge.originalHours)} making supplies as needed.</>
              : <>Kept the original order. {result.merge.reason}
                {result.merge.groupedHours != null && ` Grouping would take ${hrs(result.merge.groupedHours)}.`}</>}
          </p>
        )}
        {result.parts && result.parts.length > 1 ? (
          <ol className="next-list next-parts" data-help="next.parts">
            {result.parts.map((p, i) => (
              <li key={i} className={p.sharedFor ? "next-shared" : undefined} value={p.sharedFor ? undefined : i + 1 - shared}>
                {p.sharedFor && <strong>Shared step {i + 1} for goals {p.sharedFor.join(", ")} · </strong>}
                {p.skillIcon ? <img className="planner-step-icon" src={iconUrl(p.skillIcon)} alt="" /> : null}
                {p.note ? p.note : p.combat ? combatTitle(p) : p.quantity != null ? `Collect ${formatNumber(p.quantity)} × ${p.skillName} in combat`
                  : p.production ? productTitle(p.production, !!p.production.technique) :
                  groupTitle(p.levelChoice, p.targetLevel) ?? <>{p.skillName} {p.fromLevel >= p.targetLevel ? formatLevel(p.targetLevel) : formatLevelRange(p.fromLevel, p.targetLevel)}{levelSuffix(p.levelChoice)}</>}
                {p.production?.fromScratch && !p.production.item && " · from scratch"} ·{" "}
                {p.reached
                  ? p.note ? "manual checklist line"
                    : p.production?.sale && p.gold ? `${formatNumber(p.production.sale.unitGp)} GP each · ${formatNumber(p.gold.earned)} GP total`
                    : p.hours === 0
                    ? p.shopping?.length ? "get separately" : result.stretches.some(s => s.goalNumber === i + 1) ? "ready now" : "already there"
                    : `${hrs(p.hours ?? undefined)} from ${hrs(p.startHours)}`
                  : `out of reach (${p.outOfReach ?? "nothing gets there"})`}
                {!p.sharedFor && !request.freeInputs && request.sequence?.[i - shared]?.fightSupplies != null &&
                  <span className="planner-hint"> · fight supplies as {request.sequence[i - shared].fightSupplies ? "steps" : "shopping"}</span>}
                {!p.sharedFor && <AppliedSources sources={p.sources} />}
                <EnemySearchHint combat={p.combat} />
                <BatchNote batch={p.batching} />
                {p.combat?.trackingNote && <div className="planner-hint">{p.combat.trackingNote} Following stays on your previous plan.</div>}
                {p.reached && p.hours && p.baselineHours !== undefined && p.baselineHours !== null && p.baselineHours - p.hours > 1 / 120
                  ? <span className="planner-hint"> · {hrs(p.baselineHours - p.hours)} less than the default route</span>
                  : null}
              </li>
            ))}
          </ol>
        ) : null}
        {result.outOfReach ? (
          <p className={result.reached ? "planner-hint" : "next-out"} data-help="next.outOfReach">
            {passiveXp ? "Current limit · " : goal && !result.reached && slayer?.samples !== 0 && outlook?.samples !== 0 && "Out of reach: "}{result.outOfReach}
          </p>
        ) : null}
        {result.stockTargets?.length ? (
          <button type="button" className="btn btn--ghost btn--small" data-help="next.stockTargets"
            onClick={() => onItems(result.stockTargets!)}>
            {skillTask?.herdSize ? "Plan building materials" : "Plan missing supplies"}
          </button>
        ) : null}
        <GoldReport gold={result.gold} parts={result.parts} duration={hrs} />
        <ShoppingList lines={result.shopping} parts={result.parts} duration={hrs} />
        <PassiveReport lines={result.passive} shared={shared} duration={hrs} unit={skillTask?.unit} />
        <SkillFood stretches={result.stretches} />
        {slayer?.risk ? <FightRisk name={slayer.risk.enemy} fight={slayer.risk} />
          : risk && <FightRisk fight={risk.fight ?? risk.loot} name={risk.name} />}
        {result.combatRisk ? <HealthReplay risk={result.combatRisk} /> : outlook?.deathChance != null && (
          <p className="next-out" data-help="next.fightRisk">
            {deathRisk(outlook.deathChance)} chance of dying at least once over the fighting time shown, starting at full health.
            {!risk && !slayer?.risk && " Death stops combat. The estimate assumes immediate restarts with gear intact."}
          </p>
        )}
        {result.combatTiming && <FightTime time={result.combatTiming} />}
        {result.combatStock && <CombatSupplies stock={result.combatStock} onItems={onItems} />}
        {hunt && <HuntingSupplies {...hunt} shortages={shortHunts.length} onItems={onItems} />}
        {lootSpent > 0 && (
          <p data-help="next.quantity">
            These fights also use about <strong>{fightAmount(lootSpent)} × {result.skillName}</strong>.
            {" "}The goal counts all drops before spending.{request.freeInputs && " This plan treats supplies as free."}
          </p>
        )}
        {result.next ? (
          <div className="next-do">
            <div className="next-do-k">{result.next.kind === "done" ? "Result"
              : passiveXp && !result.reached ? "First step with current supplies"
              : slayer && !result.reached ? "First step in the example" : "Do this next"}</div>
            <div className="next-do-v">
              {result.next.kind !== "manual" && result.stretches[0]?.kind === "equip" ? result.stretches[0].name
                : actionLabel[result.next.kind] + result.next.what}
              {!goal && result.skillName ? ` (${result.skillName})` : ""}
            </div>
            {result.next.until && !(preview && result.parts?.[0]?.note) ? (
              <div className="next-do-sub">
                {result.next.kind === "wait" ? `About ${hrs(result.next.untilHours)}. ${result.next.until}`
                  : result.next.kind !== "run"
                  ? result.next.until
                  : studyTarget && result.next.untilHours === result.bestHours
                  ? `Until ${result.next.until} · ${chance(studyTarget.chance)} chance by ${hrs(studyTarget.hours)}`
                  : study && result.stretches[0]?.production
                  ? `${formatNumber(result.stretches[0].production.actions)} ${result.stretches[0].production.actions === 1 ? "study" : "studies"} · ${elapsedClock(result.next.untilHours)}, until ${result.next.until}`
                  : journal ? `Until ${result.next.until} · ${hrs(result.next.untilHours)} in this example`
                  : `${responses.length ? "up to" : combat || loot || training ? "about" : "for"} ${hrs(result.next.untilHours)}, until ${result.next.until}`}
              </div>
            ) : null}
            {result.next.neededItems?.length ? (
              <div className="next-needed">
                {result.next.neededItems.map((cost) => (
                  <button type="button" className="btn btn--ghost btn--small" key={cost.item.id}
                    data-help="next.neededItem" onClick={() => onItems([cost])}>
                    Plan how to get {cost.quantity > 1 ? `${formatNumber(cost.quantity)} × ` : ""}{cost.item.name}
                  </button>
                ))}
              </div>
            ) : null}
          </div>
        ) : null}
        {responses.length > 0 ? (
          <div data-help="next.responses">
            <div className="planner-hint">Watched drops from the start of this plan</div>
            <DropAdvice responses={responses} />
          </div>
        ) : null}
        <BatchNote batch={result.batching ?? (result.parts?.length === 1 ? result.parts[0].batching : undefined)} />
        <div className="planner-kpis" data-help="next.kpis">
          {onlyNotes ? (
            <Kpi k="Checklist" v={String(result.parts!.length)} sub={preview ? "Manual steps" : "Mark each line done in Following"} />
          ) : manualOnly ? (
            <>
              <Kpi k="Bank sales" v={formatNumber(sales.length)}
                sub={result.reached ? "Sell by hand in the game" : "Check the blocked step"} />
              <Kpi k="Sale proceeds" v={result.reached && result.gold ? `${formatNumber(result.gold.earned)} GP` : "—"}
                sub={sales.length === 1 && sales[0].production?.sale
                  ? `${formatNumber(sales[0].production.sale.available)} available to sell` : "Across the list"} />
            </>
          ) : passiveXp ? (
            <>
              <Kpi k={result.reached ? pet ? "Time for XP" : "Time to goal" : "Time covered"} v={hrs(passiveXp.hours)}
                sub={result.reached ? "with saved timers" : "partial forecast"} />
              <Kpi k="Estimated XP gain" v={formatNumber(passiveXp.to - passiveXp.from)}
                sub={`${skillTask?.skill.name} level ${passiveXp.level} at the end`} />
              {pet && <Kpi k="Pet chance" v={chance(passiveXp.petChance ?? 0)}
                sub={`${chance(pet.chance)} needs ${formatNumber(pet.additionalXp)} extra XP`} />}
            </>
          ) : pet ? (
            <>
              <Kpi k="Time for XP" v={hrs(result.bestHours)}
                sub={slayer?.samples === 0 || unavailable ? "forecast limit" : !result.reached ? "out of reach"
                  : byLuck || (slayer && slayer.samples > 1) ? `at ${request.luck ?? "Practical"} luck` : "at estimated rates"} />
              <Kpi k="Extra XP" v={formatNumber(pet.additionalXp)} sub={`${skillTask?.skill.name} XP from now`} />
              <Kpi k="Pet chance" v={chance(pet.chance)} sub="at this much extra XP" />
            </>
          ) : slayer ? (
            <>
              <Kpi k="Time to goal" v={hrs(result.bestHours)} sub={slayer.samples > 1 ? `at ${request.luck ?? "Practical"} luck` : "at average combat rates"} />
              <Kpi k="Median time" v={hrs(slayer.medianHours)} sub={slayer.samples > 1 ? "half of sampled routes" : "known assignment"} />
              <Kpi k="Reached" v={slayer.reachedChance == null ? "—" : chance(slayer.reachedChance)}
                sub={slayer.samples === 0 ? "forecast incomplete" : slayer.samples > 1 ? `${slayer.samples} sampled routes` : "with current access"} />
            </>
          ) : journal ? (
            <>
              <Kpi k="Time to goal" v={hrs(result.bestHours)}
                sub={alreadyDone ? "already reached" : !result.reached ? "out of reach" : `at ${result.confidence?.luck} luck`} />
              <Kpi k="Median time" v={hrs(result.confidence?.medianHours)} sub="half of sampled routes" />
              <Kpi k="Reached" v={outlook?.reachedChance == null ? "—" : chance(outlook.reachedChance)}
                sub={outlook?.samples ? `${outlook.samples} sampled routes` : alreadyDone ? "already reached" : "forecast incomplete"} />
            </>
          ) : study ? (
            <>
              <Kpi k="Study time" v={result.bestHours === 0 ? "None needed" : hrs(result.bestHours)}
                sub={alreadyDone ? "already reached" : !result.reached ? "out of reach" : studyTarget ? `for a ${chance(studyTarget.chance)} chance` : "including level requirements"} />
              <Kpi k="Studies" v={result.reached ? formatNumber(result.stretches.reduce((n, s) => n + (s.production?.actions ?? 0), 0)) : "—"}
                sub={studyTarget && !result.stretches[0]?.production?.observationChance ? "including training" : "whole actions"} />
              {skillTask?.observationTask
                ? <Kpi k={firstChance && result.stretches.some((s) => s.production?.observationChance && s.production.observationChance !== firstChance) ? "Initial chance per study" : "Chance per study"} v={firstChance ? studyChance(firstChance) : "—"}
                  sub={firstChance ? `about 1 in ${formatNumber(Math.round(1 / firstChance))}` : "no remaining rolls"} />
                : <Kpi k="Points to spend" v={result.reached ? formatNumber(result.stretches.filter((s) => s.kind === "get").length) : "—"}
                  sub="including prerequisite nodes" />}
            </>
          ) : skillTask?.ranchTask ? (
            <>
              <Kpi k={skillTask.herdSize ? "Setup" : "Time left"}
                v={alreadyDone ? "Complete" : !result.reached ? "Blocked" : result.bestHours === 0 ? "Ready now" : hrs(result.bestHours)}
                sub={alreadyDone ? "Guild credit saved" : result.reached ? "with your saved pastures" : "check the requirements"} />
              <Kpi k="Manual steps" v={result.reached ? String(result.stretches.filter(s => s.kind === "manual").length) : "—"}
                sub={skillTask.herdSize ? "in one enclosure" : skillTask.animal ? "Auto Buy runs on its own" : "pet only when requested"} />
            </>
          ) : goal ? (
            <>
              <Kpi k="This plan" v={result.bestHours === 0 && result.shopping?.length ? "No training needed" : result.bestHours === 0 && result.production ? "No time needed" : hrs(result.bestHours)}
                sub={result.bestHours === 0 && result.production ? result.tracking ? "complete the listed steps" : "already reached" : unavailable ? "forecast limit" : !result.reached ? "out of reach" : byLuck ? `at ${result.confidence?.luck} luck` : theft ? "at average Thieving speed" : outlook || training ? "at average combat speed" : "to the goal, as expected"} />
              <Kpi k={pair ? "Separate fights" : "Default route"} v={hrs(result.baselineHours)}
                sub={unavailable ? "forecast limit" : result.baselineHours == null ? "out of reach"
                  : Math.abs(vsDefault) > (grouped ? 0.5 / 3600 : 1 / 120) ? `${hrs(Math.abs(vsDefault))} ${vsDefault > 0 ? "slower" : "faster"}` : "the same"} />
            </>
          ) : (
            <>
              <Kpi k="Saves" v={hrs(result.bestHours)} sub={outlook && outlook.samples > 1 ? `at ${request.luck ?? "Practical"} luck` : "on the reference goals"} />
              <Kpi k="Default route" v={hrs(result.baselineHours)} sub={result.savedHours > 1 / 120 ? `${hrs(result.savedHours)} less` : "the same"} />
            </>
          )}
          {!manualOnly && !pet && !slayer && !study && !journal && !skillTask?.ranchTask && !skillTask?.passiveTraining && <Kpi k="Search" v={`${(result.searchMs / 1000).toFixed(1)} s`} sub={`${formatNumber(result.rollouts)} ${result.rollouts === 1 ? "plan" : "plans"} tried`} />}
        </div>
        {pet && slayer && slayer.samples > 1 && slayer.reachedChance != null && (
          <div className="next-confidence">
            {chance(slayer.reachedChance)} of {slayer.samples} sampled routes earned the XP. Median time for the XP was {hrs(slayer.medianHours)}.
          </div>
        )}
        {slayer && !alreadyDone && <SlayerOutlook plan={slayer} duration={hrs} />}
        {pair && result.reached && !alreadyDone && (
          <div className="next-confidence" data-help="next.guildSharing">
            {completeCount ? "One Guild task is already complete. The estimate covers the remaining goal."
              : pair.sharedHours > 0 ? `${hrs(pair.sharedHours)} of fighting counts toward both ${pairLabel}. Supplies, XP and loot count once.`
              : pair.canShare ? "The search found a shared fight, but separate fights were at least as fast."
              : `No loadout checked could advance both ${pairLabel} at once. The plan uses separate fights.`}
          </div>
        )}
        {journal ? (result.reached && !alreadyDone && (
          <div className="next-confidence" data-help="next.journal">
            The timeline shows one sampled route. Your catches, discoveries and trap use can change the next hunt.
            Expand a hunt for journal XP, attempts and items.
          </div>
        )) : outlook && outlook.samples > 0 ? (
          <div className="next-confidence" data-help="next.lootForecast">
            {outlook.samples > 1 || outlook.approximate ? <>
              {outlook.reachedChance != null && (outlook.reachedChance >= 1 - 1e-12
                ? pet ? "All sampled routes earned the XP with these supplies. " : "All sampled routes finished with these supplies. "
                : `${chance(outlook.reachedChance)} estimated chance of ${pet ? "earning the XP" : "finishing"} with these supplies. `)}
              The timeline shows one example from up to {outlook.samples} loot samples{result.parts ? " per goal" : ""}.
            </> : "The target drops in fixed stacks."}
            {theft
              ? " Thieving counts whole stacks for item goals and supplies. Speed, costs and other rewards use average rates."
              : " Fight speed, costs and other loot use average rates."}
            {outlook.approximate && (theft
              ? " Gear marked “if found” uses a separate roll. Only equip it if you have it."
              : " Long or low-probability branches include approximations.")}
          </div>
        ) : loot && result.reached && (
          <div className="next-confidence">Combat estimates use average drop rates. Actual kills, supplies and time may vary.</div>
        )}
        {training && (
          <div className="next-confidence" data-help="next.training">
            Combat times use average rates. Expand each fight for its gear, supplies, XP and loot.
            {!grouped && result.bestWays.some((a) => (a.vsPlanHours ?? 0) < -1e-8) && " An extra setup change would save less than a minute."}
          </div>
        )}
        {combat && !slayer && result.reached && !alreadyDone && (
          <div className="next-confidence">
            Combat estimates use average rates. Expand a fight to see the loadout, supplies, XP and loot.
            {evades && " Slower kills can give the enemy more chances to miss you between spawns."}
          </div>
        )}
        <EnemySearchHint combat={result.combat} />
        {result.reached && result.combat?.trackingNote && <p className="planner-hint">{result.combat.trackingNote}</p>}
        {!manualOnly && result.confidence && !combat && ((!loot && !training) || result.confidence.forked) ? (
          <div className="next-confidence" data-help="next.confidence">
            {result.confidence.forked ? (
              <>
                {pet && "For earning XP · "}{result.confidence.luckLabel} by <strong>{hrs(result.confidence.atLuckHours)}</strong>
                {result.confidence.luck !== "Optimistic" ? ` · median ${hrs(result.confidence.medianHours)}` : ""}
                {result.confidence.chances.filter((c) => c.hours !== result.confidence?.atLuckHours)
                  .map((c) => ` · ${outlook && c.chance >= 1 - 1e-12 ? "all samples" : chance(c.chance)} by ${hrs(c.hours)}`)}
              </>
            ) : (
              <>Time is estimated from the listed rates. Actual results can vary.</>
            )}
          </div>
        ) : null}
        {!goal && result.referenceGoals && <ReferenceSavings goals={result.referenceGoals} duration={hrs} />}
        {!goal && result.reached && result.referenceGoals?.some((g) => g.skill === "slayer") && (
          <p className="planner-hint">Only current assignments count toward Slayer. New assignments can change the route.</p>
        )}
        {result.parts?.some(p => p.note) && !onlyNotes && <p className="planner-hint" data-help="next.checklist">
          Times exclude checklist lines.{!preview && " Following waits for you to mark each one done."}
        </p>}
        {!preview && result.tracking ? <p className="planner-hint">Check “Following” for progress from each save.</p> : null}
      </section>

      {result.why.length > 0 ? (
        <section className="planner-card" data-help="next.why">
          <div className="planner-card-head">
            <h3>What saves time</h3>
          </div>
          <ul className="next-list">
            {result.why.map((c, i) => (
              <li key={i}>
                {c.atHours < 1 / 120 ? "at the start" : `at ${hrs(c.atHours)}`}: {c.what} — saves <strong>{hrs(c.savesHours)}</strong>
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {result.stretches.length > 0 ? (
        <section className="planner-card" data-help="next.stretches">
          <div className="planner-card-head">
            <h3>{skillTask?.observationTask ? "Study timeline" : byLuck || (outlook && outlook.samples > 1) || (slayer && slayer.samples !== 1) ? "One possible timeline" : "The plan"}</h3>
          </div>
          {skillTask?.nodeTask && <p className="planner-hint" data-help="next.astrologyNodes">
            Elapsed time in hours, minutes and seconds. Spend each point before continuing.
          </p>}
          {slayer && slayer.samples > 1 && <p className="planner-hint">This example spans {hrs(slayer.exampleHours)}. Check the actual enemy and loadout after each draw.</p>}
          {(slayer?.moreSteps || passiveXp?.truncated) && <p className="planner-hint">Showing the first {result.stretches.length} steps. Totals include all simulated steps.</p>}
          {skillTask?.observationTask && <p className="planner-hint" data-help="next.astrologyEvents">
            Elapsed time in hours, minutes and seconds. The number of studies gives the chosen chance of finishing.
            You may finish sooner or need more time.
          </p>}
          {byLuck && !outlook && !skillTask?.observationTask ? <p className="planner-hint">The estimate above includes all modeled outcomes. This table shows one route through them.</p> : null}
          <ExploreTable label="Plan steps">
            <thead>
              <tr>
                <th>Activity</th>
                <th className="num">From</th>
                <th className="num">To</th>
                {slayer ? <>
                  <th className="num">Slayer XP / h</th>
                  <th className="num">Coins / h</th>
                </> : <>
                  <th>Levels</th>
                  <th className="num">XP / h</th>
                </>}
                {withOutputs && <th className="explore-outputs">Step output</th>}
              </tr>
            </thead>
            <tbody>
              {result.stretches.map((s, i) => {
                const icon = stepIcon(s, id => lookup(id, "Item")?.icon) ?? result.parts?.[(s.goalNumber ?? 1) - 1]?.skillIcon ?? result.skillIcon;
                const duration = s.to - s.from;
                const products = outputs(s);
                const simple = !s.production && !s.loot && !s.fight;
                const hasDetail = duration > 0 || !simple || s.meal || s.huntingStock || s.outside ||
                  s.payment?.length || s.equipItems?.length || s.work?.inputs?.length || s.work?.outputs?.length;
                const details = hasDetail ? <>
                  {duration > 0 && <div className="wm-tools">
                    <strong>Duration · {elapsed(duration)}</strong>
                    {simple && stepUnits(s)}
                    {s.groupRates?.length ? s.groupRates.map(g => <span key={g.skill}>
                      +{formatNumber(Math.round(g.xpPerHour * duration))} {g.skill} XP
                    </span>) : !s.fight && !s.loot && s.xpPerHour > 0 && <span>+{formatNumber(Math.round(s.xpPerHour * duration))} XP</span>}
                  </div>}
                  {(simple || s.outside) && <>
                    {s.payment ? <div data-help="next.shopPayment"><Bill label="Pay" lines={s.payment} /></div>
                      : <Bill label={s.equipItems ? "Equip" : "Have ready"} lines={readyInputs(s)} />}
                    <Bill label={s.outside ? "Get separately" : "Yields"} lines={products} />
                  </>}
                  {s.meal?.food && (!s.production || s.meal.keepOne) && <div className="planner-hint" data-help="next.skillFood">
                    {s.meal.keepOne ? "Keep one" : `About ${fightAmount(s.meal.quantity)} ×`} {s.meal.food.name}
                  </div>}
                  {s.production && !s.outside && <ProductionDetails step={s.production} hunting={!!s.huntingStock} unit={skillTask?.unit}
                    technique={(s.goalNumber ? result.parts?.[s.goalNumber - 1]?.production : result.production)?.technique?.id} />}
                  {s.huntingStock && <HuntingSupplies stock={s.huntingStock} />}
                  {s.loot && <FightDetails expanded key={s.rowId} fight={s.loot} changes={gearChanges[i]} />}
                  {s.fight && <FightDetails expanded key={s.rowId} fight={s.fight} measure={(s.goalNumber ? result.parts?.[s.goalNumber - 1]?.combat : result.combat)?.measure} goals={pairGoals} changes={gearChanges[i]} />}
                </> : undefined;
                const name = <>
                  <ItemIcon icon={icon} name={activity(s)} size={22} />
                  <span>
                    {s.goalNumber != null && result.stretches[i - 1]?.goalNumber !== s.goalNumber && (
                      <span className="calc-group" data-help="next.parts">{orderLabel(s.goalNumber, shared)}</span>
                    )}
                    {s.kind === "equip" ? <strong data-help="next.equipment">{s.name}</strong>
                      : s.kind === "manual" && s.goalNumber && result.parts?.[s.goalNumber - 1]?.production?.sale
                        ? <strong data-help="next.sale">{s.name} · in the bank</strong>
                      : s.kind === "manual" ? <strong data-help="next.passive">{s.name} · by hand</strong>
                      : s.kind === "wait" ? <span data-help="next.passive">{s.name}</span>
                      : skillTask?.nodeTask && s.kind === "get" ? <strong data-help="next.astrologyNodes">{s.name?.replace(/^unlock /, "Unlock ")}</strong>
                      : s.kind === "idle" ? "nothing (stalled)" : activity(s)}
                    {s.online ? "" : " · away"}
                  </span>
                </>;
                return <ExploreRow key={i} name={name} columns={withOutputs ? 6 : 5}
                  label={`Step ${i + 1} · ${activity(s)}`} details={details}
                  className={s.online ? undefined : "next-away"}>
                  <td className="num">{elapsed(s.from)}</td>
                  <td className="num">{s.kind === "get" || s.kind === "equip" || s.kind === "manual" ? "" : elapsed(s.to)}</td>
                  {slayer ? <SlayerRates step={s} /> : s.groupRates?.length ? <>
                    <td className="next-step-level">{s.groupRates.map(g => <div key={g.skill}>
                      {g.skill} {g.fromLevel === g.toLevel ? formatLevel(g.fromLevel) : formatLevelRange(g.fromLevel, g.toLevel)}
                    </div>)}</td>
                    <td className="num">{s.groupRates.map(g => <div key={g.skill}>
                      {formatNumber(Math.round(g.xpPerHour))}
                    </div>)}</td>
                  </> : <>
                    <td className="next-step-level">{s.production?.techniqueCredit?.length ? "Agility " : s.rowId?.startsWith("enemy:") && "HP "}{s.kind === "get" || s.kind === "equip" || s.kind === "manual" || s.kind === "wait" ? "" : s.fromLevel === s.toLevel ? s.fromLevel : `${s.fromLevel} → ${s.toLevel}`}</td>
                    <td className="num">{s.kind === "run" ? formatNumber(Math.round(s.xpPerHour)) : ""}</td>
                  </>}
                  {withOutputs && <td className="explore-outputs">
                    {products.slice(0, 3).map(({ item, quantity }, index) =>
                      <span key={index} className="calc-extra" title={item.name}>
                        <ItemIcon icon={item.icon} name={item.name} size={16} />{materialCount(quantity)}
                      </span>)}
                    {products.length > 3 && <span className="calc-more">+{products.length - 3}</span>}
                  </td>}
                </ExploreRow>;
              })}
            </tbody>
          </ExploreTable>
        </section>
      ) : null}

      {result.parts && result.parts.length > 1 && <p className="planner-hint">
        Open a goal in Plan to compare activities for that goal.{request.quickPlan && " Upgrade search was skipped. Enable Compare skilling upgrades in Plan options to include it."}
      </p>}
      {goal && !(result.parts && result.parts.length > 1) && !slayer && !study && !journal && !passiveXp && !alreadyDone ? (
        <div className="next-columns">
          <div data-help="next.bestWays">
            <AltTable title="Best ways" pet={!!pet} alts={result.bestWays} empty="No other activity moves this goal." />
          </div>
          <div data-help="next.upgrades">
            <AltTable title="Next upgrades" pet={!!pet} alts={result.upgrades} empty={request.quickPlan && request.mode === "sequence" ? "Upgrade search skipped in Plan options." : "No upgrades to compare for this goal."} />
          </div>
        </div>
      ) : null}

      {result.skills ? (
        <section className="planner-card" data-help="next.skills">
          <div className="planner-card-head">
            <h3>Skills for the next {hrs(result.horizonHours)}</h3>
          </div>
          <ExploreTable label="Time saved by skill">
            <thead>
              <tr>
                <th>Skill</th>
                <th className="num">Saves</th>
                <th className="num">Default route</th>
                <th>First step</th>
              </tr>
            </thead>
            <tbody>
              {result.skills.map((s) => (
                <ExploreRow key={s.skill} columns={4} label={s.skillName}
                  name={<><ItemIcon icon={s.skillIcon} name={s.skillName} size={22} />{s.skillName}</>}
                  details={s.why?.length ? s.why.map((choice, i) => <div key={i}>
                    {elapsed(choice.atHours)} · {choice.what} · Saves {hrs(choice.savesHours)}
                  </div>) : undefined}>
                  <td className="num">{hrs(s.savedHours)}</td>
                  <td className="num">{hrs(s.defaultSavedHours)}</td>
                  <td className="explore-text">{s.next ?? "—"}</td>
                </ExploreRow>
              ))}
            </tbody>
          </ExploreTable>
        </section>
      ) : null}

    </>
  );
}

function Kpi({ k, v, sub }: { k: string; v: string; sub: string }) {
  return (
    <div className="planner-kpi">
      <span className="planner-kpi-k">{k}</span>
      <span className="planner-kpi-v">{v}</span>
      <span className="planner-kpi-sub">{sub}</span>
    </div>
  );
}

export function AltTable({ title, alts, empty, pet, link, choose, firstSkill }: {
  title: string; alts: WorldAlt[]; empty: string; pet?: boolean; firstSkill?: string;
  link?: (a: WorldAlt) => ReactNode; choose?: (a: WorldAlt) => (() => void) | undefined;
}) {
  const [all, setAll] = useState(false);
  // Keep the selected route visible even when its opening is below the first few rows.
  const entries = alts.map(a => {
    const single = a.requirements?.length === 1 && a.requirements[0].quantity === 1 &&
      (a.id.startsWith("gear:") || a.id.startsWith("toolbelt:")) && a.name.startsWith(a.requirements[0].item.name)
      ? a.requirements[0].item : undefined;
    const guild = a.id.startsWith("guild:") ? a.name.split(" · ") : [];
    return { a, jump: link?.(a), select: choose?.(a), single, guild };
  });
  const activities = title === "Best ways";
  const [unavailable, setUnavailable] = useState(false);
  const blocked = activities ? [] : entries.filter(e => e.a.hours == null && !e.jump);
  const ready = blocked.length ? entries.filter(e => e.a.hours != null || e.jump) : entries;
  const short = ready.filter(({ jump }, i) => i < 6 || jump);
  const clipped = ready.length > short.length;
  const canChoose = entries.some(entry => entry.select);
  const action = firstSkill ? "Use first" : "Set source";
  const heading = firstSkill ? `First ${firstSkill} step`
    : !activities ? "Upgrade options" : pet ? "Time to earn the XP" : "Time to reach the goal";
  return (
    <section className="planner-card">
      <div className="planner-card-head">
        <h3>{heading}</h3>
        {clipped && <button className="planner-link" type="button" aria-expanded={all} data-help="planner.allOptions"
          onClick={() => setAll(!all)}>{all ? "Show fewer" : "Show all " + ready.length}</button>}
      </div>
      {activities && (canChoose || alts.length > 1) && <div className="planner-hint">
        {firstSkill ? "Supplies come first if needed. Later steps follow your training settings."
          : canChoose ? "Set a source for this item and recalculate to see the updated plan."
          : "The planner may switch activities later if your settings allow it."}
      </div>}
      {blocked.length > 0 && <button className="planner-link" type="button" aria-expanded={unavailable}
        data-help="planner.unpriced" onClick={() => setUnavailable(!unavailable)}>
        {unavailable ? "Hide" : "Show"} options without an estimate ({blocked.length})
      </button>}
      {alts.length === 0 ? (
        <p className="empty-inline">{empty}</p>
      ) : !ready.length && !unavailable ? null : (
        <ExploreTable label={heading}>
          <thead>
            <tr>
              <th>{activities ? "Activity" : "Upgrade"}</th>
              <th className="num">{firstSkill ? "Goal time" : activities ? "If used first" : pet ? "Time for XP" : "To the goal"}</th>
              <th className="num">vs this goal</th>
              {canChoose && <th className="wm-method" aria-label={action} />}
            </tr>
          </thead>
          <tbody>
            {(clipped && !all ? short : ready).concat(unavailable ? blocked : []).map(({ a, jump, select, single, guild }, i) => {
              const hasDetail = guild.length > 1 || (!single && a.requirements?.length) || a.detourHours ||
                (a.equipChance != null && a.hours != null) || (a.savesHours ?? 0) * 3600 >= .5;
              const info = hasDetail ? <>
                {guild.length > 1 && <div data-help="planner.guildWork">{guild.slice(1).join(" · ")}</div>}
                {a.savesHours != null && a.savesHours * 3600 >= .5 &&
                  <div className="planner-pos">Saves {hrs(a.savesHours)} in this plan</div>}
                {!single && !!a.requirements?.length && <div data-help="planner.requirements">
                  <Bill label="Requirements" lines={a.requirements} />
                </div>}
                {!!a.detourHours && <span>{hrs(a.detourHours)} detour</span>}
                {a.equipChance != null && a.hours != null && <span>{a.equipChance >= 1 - 1e-12
                  ? "Includes gathering gear"
                  : a.equipChance <= 0 ? `Reached the ${pet ? "XP target" : "level"} before equipping`
                  : `${chance(a.equipChance)} chance to equip before reaching the ${pet ? "XP target" : "level"}`}</span>}
              </> : undefined;
              return <ExploreRow key={a.id + "-" + i} label={a.name} className={jump ? "wm-picked" : ""}
                columns={canChoose ? 4 : 3} details={single ? undefined : info}
                name={single ? <><ObjectRefChip objectRef={single} />{a.name.slice(single.name.length)}</> : guild[0] ??
                  (a.id.startsWith("gear:") && (a.requirements?.length ?? 0) > 1 && a.requirements!.every(q => a.name.includes(q.item.name))
                    ? a.requirements![0].item.name + " + " + (a.requirements!.length - 1) + " more" : a.name)}
                suffix={<>
                  {single && info}
                  {jump}
                  {a.effect && <span className="planner-hint"> · {a.effect}</span>}
                  {a.reason && <span className="planner-hint"> · {a.reason}</span>}
                </>}>
                <td className="num">{hrs(a.hours)}</td>
                <td className="num">{signed(a.vsPlanHours)}</td>
                {canChoose && <td className="wm-method">
                  {select && (firstSkill
                    ? <button className="btn btn--small" type="button" data-help="planner.chooseOpening"
                        aria-label={`Use first · ${a.name}`} onClick={select}>Use first</button>
                    : <button className="btn btn--small" type="button" data-help="planner.chooseMethod"
                        aria-label={`Set source · ${a.name}`} onClick={select}>Set source</button>)}
                </td>}
              </ExploreRow>;
            })}
          </tbody>
        </ExploreTable>
      )}
    </section>
  );
}

/** The active plan always shows its next instruction. Expand for save details. */
export function TrackCard({ track, planName, onItems, onRefresh, instruction, onCurrent, part, parts, activeAction }: {
  planName?: string;
  part?: RoutePart;
  parts?: RoutePart[];
  activeAction?: string;
  track: WorldTrack; onItems: (targets: PlanQuantity[]) => void; onRefresh: () => void;
  onCurrent?: () => void;
  instruction?: WorldPlanResult["next"];
}) {
  const { dawnline, progressOpen: expanded } = usePlannerLayout();
  const summary = !expanded && dawnline !== "plan";
  const scene = useMemo(() => followingFrame(track, part, activeAction, parts), [track, part, activeAction, parts]);
  const measured = !!part && (part.fraction != null || (parts?.length ?? 0) > 1 || (track.planHours != null && !!part.quote.hours));
  const compact = !expanded;
  const [marking, setMarking] = useState(false);
  const [failure, setFailure] = useState<{ id: string; message: string }>();
  const markDone = async (id: string) => {
    setMarking(true);
    setFailure(undefined);
    try {
      await api.worldNoteDone(id);
      onRefresh();
    } catch (error) {
      setFailure({ id, message: error instanceof Error ? error.message : "Could not mark this line done." });
    } finally {
      setMarking(false);
    }
  };
  const dismiss = () => void api.worldTrackStop().then(onRefresh);
  if (track?.status === "stopped") return <CombatStopNotice name={track.skillName} reason={track.why} dismiss={dismiss} />;
  if (!track?.tracking) return null;
  const complete = track.status === "complete";
  const list = track.sequence ?? track.levelList;
  const shared = list?.goals.filter(g => g.sharedFor).length ?? 0;
  const goalCount = (list?.goals.length ?? 0) - shared;
  const goals = track.combatGoals ?? track.guildTasks?.map(guildGoal);
  const step = track.combatStep ?? track.guildStep;
  const guide = step ?? track.remaining?.next ?? instruction;
  const fight = track.combatFight ?? track.guildFight;
  const work = track.production;
  const goal = track.noteId ? "Checklist" : work ? productTitle(work, true)
    : track.slayer ? slayerTitle(track.slayer) : track.guildTasks ? "Two Guild tasks" : track.combatGoals ? "Two combat goals" : track.combat
    ? `${track.skillName} · ${formatNumber(track.combat.done)} / ${formatNumber(track.combat.target)} ${units[track.combat.measure]}`
    : track.targetKills != null
      ? `${track.skillName} · ${formatNumber(track.killsDone ?? 0)} / ${formatNumber(track.targetKills)} kills`
      : track.targetDrops != null
        ? `${track.skillName} · ${formatNumber(track.dropsDone ?? 0)} / ${formatNumber(track.targetDrops)} collected in combat`
        : groupTitle(track.levelChoice, track.targetLevel) ?? `${track.skillName} to ${formatLevel(track.referenceLevel ?? track.targetLevel)}${levelSuffix(track.levelChoice)}`;
  const waiting = track.status === "needs assignments";
  const needsSource = track.status === "waiting for source" || track.status === "waiting for sale";
  const status = track.noteId ? "Waiting for you to mark this line done"
    : track.status === "ready to sell" ? "Waiting for the game to record this sale"
    : track.status === "waiting for sale" ? "Checking bank stock and locks on each save"
    : track.status === "ready to equip" ? "Waiting for the Guild to record the equip action"
    : track.status === "ready to set up" ? "Ready for the next purchase"
    : track.status === "check the herd" ? "Check the herd and supplies"
    : track.status === "ready to unlock" ? "Spend an available point in Astrology"
    : track.status === "waiting for pet" ? "Waiting for pet"
    : track.status === "waiting for sightings" ? "Waiting for sightings"
    : track.status === "following journal" ? "Following saved journal progress"
    : needsSource ? "Waiting for a source · checking each save"
    : waiting ? "More Slayer assignments needed for a finish time"
    : track.status === "ahead"
      ? `Ahead by ${hrs(track.aheadHours)}`
      : track.status === "behind"
        ? `Behind by ${hrs(-(track.aheadHours ?? 0))}`
        : track.status === "off track"
          ? track.reachedChance
            ? `Off track · ${chance(track.reachedChance)} chance of ${work?.pet ? "earning the XP" : "reaching the goal"}`
            : "Off track · the plan no longer reaches the goal"
          : "On plan";
  const next = step?.what ?? track.next ?? (waiting ? "Get a Slayer assignment" : needsSource ? track.why : guide?.what);
  const title = complete && list ? goalCount === 1 ? "Goal" : `All ${goalCount} goals` : goal;
  const alert = track.noteId ? "Checklist" : track.status === "off track" ? "Off track"
    : track.switched ? "Route changed" : track.combatRisk?.deaths ? "Check risk" : undefined;
  return (
    <section className={"planner-card next-track" + (compact ? " is-compact" : "") + (summary ? " is-summary" : "")} data-help="next.track">
      <div className="planner-card-head">
        <h3>
          <span className="follow-title" title={summary && planName ? planName + " · " + title : title}>
            {complete ? "Completed" : "Following"} · {summary && planName ? planName : title}
          </span>
          {!complete && measured && <span className="dawnline-pct">{Math.floor(scene.progress * 100)}%{!summary && " of plan"}</span>}
          {summary && !complete && <span className="follow-next" title={next ?? title}>{next ?? title}</span>}
        </h3>
        <div className="planner-header-actions">
          <button type="button" className="btn btn--small" data-help="planner.live" aria-expanded={expanded}
            onClick={() => setPlannerLayout({ progressOpen: !expanded })}>{expanded ? "Less" : summary && alert ? alert + " · Progress" : "Progress"}</button>
          {onCurrent && <button type="button" className="btn btn--small" data-help="planner.current" onClick={onCurrent}>
            View current goal
          </button>}
          <button type="button" className="btn btn--ghost btn--small" data-help="next.stop" onClick={dismiss}>
            {complete ? "Dismiss" : "Stop following"}
          </button>
        </div>
      </div>
      {!summary && <div className="next-do">
        <div className="next-do-k">{complete ? "Result" : "Do this next"}</div>
        <div className="next-do-v">{complete ? list ? "All goals reached" : work?.trackingNote ? "Estimated target reached" : "Goal reached" : next ?? "—"}</div>
        {track.noteId && <>
          <button type="button" className="btn btn--primary btn--small" data-help="next.noteDone"
            disabled={marking} onClick={() => void markDone(track.noteId!)}>
            {marking ? "Continuing…" : "Mark done"}
          </button>
          {failure?.id === track.noteId && <p className="sim-error" role="alert">{failure.message}</p>}
        </>}
        {!complete && track.waitHours != null && <div className="next-do-sub" data-help="next.passive">
          About {hrs(track.waitHours)} until the next step
        </div>}
        {!complete && !track.noteId && !waiting && !needsSource && guide?.kind === "run" && (
          <div className="next-do-sub">About {hrs(guide.untilHours)}, until {guide.until}</div>
        )}
        {!complete && track.combatRisk && <HealthReplay risk={track.combatRisk} following />}
        <div className="next-do-sub">
          {!complete && <>{status} · {track.status !== "ready to equip" && track.status !== "ready to set up" && track.planHours != null &&
            (work?.pet ? `${hrs(track.planHours)} for ${formatNumber(work.pet.additionalXp)} more XP (${chance(work.pet.chance)} pet chance) · `
              : `${hrs(track.planHours)} ${list ? "left for this goal" : track.status === "waiting for sightings" ? "estimated" : track.referenceLevel != null ? "to the reference level" : "left"} · `)}</>}
          {track.saves} {track.saves === 1 ? "save" : "saves"} checked
          {track.driftEntries > 0 ? ` · ${track.driftEntries} drift lines logged` : ""}
        </div>
      </div>}
      {dawnline !== "off" && <Dawnline frame={scene} expanded={expanded} backdrop={dawnline === "topbar"}
        label={complete ? "Plan complete" : "Plan progress · " + goal} measured={complete || measured} />}
      {!compact && !complete && track.saves > 0 && track.responses?.length ? (
        <div data-help="next.trackedDrops">
          <div className="planner-hint">Watched drops from the latest save</div>
          <DropAdvice responses={track.responses} />
        </div>
      ) : null}
      {!compact && track.interrupts.length > 0 ? (
        <ul className="next-list">
          {track.interrupts.map((i, k) => (
            <li key={k} className={`next-int next-int--${i.kind.toLowerCase()}`}>
              <strong>{KIND[i.kind] ?? i.kind}</strong> {i.what}
              {i.predicted !== undefined && i.observed !== undefined ? ` (expected ${formatNumber(Math.round(i.predicted))}, got ${formatNumber(Math.round(i.observed))})` : ""}
            </li>
          ))}
        </ul>
      ) : !compact && track.saves > 0 && !track.noteId && !needsSource && !work?.sale && !track.switched ? (
        <p className="planner-hint">The last save matched the plan.</p>
      ) : null}
      {track.why && !needsSource && !compact && <p className="planner-hint"><strong>{track.switched ? "Changed course" : "Kept the plan"}</strong> · {track.why}</p>}
      {!compact && (list || work || goals || track.reservedBank || track.gold || track.shopping?.length || track.passive?.length ||
        track.slayer || track.combatTiming || track.combatStock || track.huntingStock || track.combatLoot || fight) ?
        <details className="wm-follow-details" open>
          <summary data-help="planner.followDetails">
            {list && !complete && <>{orderLabel(list.position, shared)} of {list.position <= shared ? shared : goalCount} · </>}
            Progress &amp; supplies
          </summary>
          <div className="wm-stack">
            <ReservedStock stock={track.reservedBank} />
            <GoldReport gold={track.gold} duration={hrs} following />
            <ShoppingList lines={track.shopping} duration={hrs} following />
            <PassiveReport lines={track.passive} shared={shared} duration={hrs} unit={track.production?.guild?.unit} following />
            {list && (
              <details className="next-level-list" data-help="next.levelList">
                <summary>{complete ? "Completed goals" : `${orderLabel(list.position, shared)} of ${list.position <= shared ? shared : goalCount}`} · {track.sequence ? "saved progress" : "saved levels"}</summary>
                <ol className="next-list">
                  {list.goals.map((g, i) => {
                    const active = !complete && i + 1 === list.position;
                    return <li key={i} aria-current={active ? "step" : undefined} className={g.sharedFor ? "next-shared" : undefined} value={g.sharedFor ? undefined : i + 1 - shared}>
                      {g.sharedFor && <strong>Shared step {i + 1} for goals {g.sharedFor.join(", ")} · </strong>}
                      {g.combat || g.targetDrops != null ? <>
                        {g.skillName} · {formatNumber(g.combat?.done ?? g.dropsDone ?? 0)} / {formatNumber(g.combat?.target ?? g.targetDrops!)}{" "}
                        {g.combat ? units[g.combat.measure] : "collected in combat"}
                        {complete || i + 1 < list.position ? " · reached" : active ? " · now" : ""}
                      </> : g.note ? <>{g.note}{complete || i + 1 < list.position ? " · done" : active ? " · now" : ""}</> : g.production ? <>
                        {productTitle(g.production, active || !!g.production.technique || (!!g.production.sale && g.production.done > 0))}
                        {g.skipped ? " · no longer needed" : complete || i + 1 < list.position ? " · reached" : active ? " · now" : ""}
                      </> : g.levelChoice?.group ? <>
                        {groupTitle(g.levelChoice, g.targetLevel)}{g.level >= g.targetLevel ? " · reached" : active ? " · now" : ""}
                      </> : <>{g.skillName} {g.level >= g.targetLevel
                        ? <>{formatLevel(g.targetLevel)} · reached{g.level > g.targetLevel && ` (now ${formatLevel(g.level)})`}</>
                        : <>{formatLevelRange(g.level, g.targetLevel)}{active && " · now"}</>}{levelSuffix(g.levelChoice)}</>}
                      {active && <AppliedSources sources={list.sourceOverrides} />}
                    </li>;
                  })}
                </ol>
              </details>
            )}
            {work && !(complete && list) && <ProductionNote goal={work} />}
            {goals && <PairProgress goals={goals} />}
            {track.slayer && <AssignmentProgress {...track.slayer} />}
            {track.slayer && !complete && (!track.slayer.assignment.enemy || track.slayer.assignment.locked) &&
              <p className="next-out">{track.slayer.assignment.locked ? "The assigned enemy is locked." : "This master has no active assignment."} Following will check again on the next save.</p>}
              {!complete && track.combatTiming && <FightTime time={track.combatTiming} />}
              {!complete && track.combatStock && <CombatSupplies stock={track.combatStock} onItems={onItems} />}
              {!complete && track.huntingStock && <HuntingSupplies stock={track.huntingStock} onItems={onItems} />}
              {!complete && track.combatLoot && (
                <>
                  <FightRisk fight={track.combatLoot} />
                  <FightDetails fight={track.combatLoot} />
                </>
              )}
              {!complete && fight && (
                <>
                  <FightRisk fight={fight} />
                  <FightDetails fight={fight} goals={goals} measure={track.combat?.measure} />
                </>
              )}
          </div>
        </details> : null}
    </section>
  );
}

const KIND: Record<string, string> = {
  Gap: "Away:",
  Resolution: "Luck:",
  Milestone: "Done:",
  Deviation: "Off plan:",
  Drift: "Off the numbers:",
};

function SavedDetails({ plan, skills }: { plan: SavedPlan; skills: CalcSkill[] }) {
  const { lookup } = useGameData();
  const { request, editor, result } = plan;
  const parts = result?.parts?.filter(p => !p.sharedFor?.length);
  let index = 0;
  return <div className="wm-stack">
    {editor ? <ol className="saved-goals">
      {planTabs(editor.goals, editor.meta).map(tab => {
        const part = !tab.meta.done && parts?.[index++];
        return <li key={tab.id}>{tabName(tab, skills, lookup)}
          {tab.meta.done ? " · Set aside" : part && part.hours != null ? " · " + hrs(part.hours) : null}</li>;
      })}
    </ol> : result && <strong>{planTitle(result)}</strong>}
    {editor && <span>Best loadout {editor.alwaysBestLoadout ? "on" : "off"} · Skilling upgrades {editor.rules.quickPlan ? "off" : "on"}</span>}
    {result ? <>
      {result.next && <span>First step · {result.next.what}</span>}
      {result.outOfReach && <span>{result.outOfReach}</span>}
      <span className="planner-hint">{result.stretches.length} steps · Estimate from {new Date(result.snapshotTime).toLocaleString()}</span>
    </> : <span className="planner-hint">Goals and settings saved. Load this plan to calculate an estimate.</span>}
    {request.combatSuppliers && <span className="planner-hint">Fights can supply missing materials.</span>}
  </div>;
}

export function NamedPlans({ onOpen, skills }: { onOpen: (p: SavedPlan) => void; skills: CalcSkill[] }) {
  const plans = useNamedPlans();
  const [deleting, setDeleting] = useState<SavedPlan>();
  const [a, setA] = useState<string>();
  const [b, setB] = useState<string>();
  const [error, setError] = useState(false);
  const estimated = plans.filter((p): p is NamedPlan => !!p.result);
  const pa = estimated.find(p => p.name === a);
  const pb = estimated.find(p => p.name === b);
  const diff = useMemo(() => (pa && pb ? planDifferences(pa, pb) : []), [pa, pb]);
  if (!plans.length) return <p className="planner-hint">No saved plans yet. Add a goal and choose Save plan above.</p>;
  return (
    <section className="planner-card saved-plans" data-help="next.plans">
      {deleting && <PlannerDeleteDialog action="Delete plan" cancel={() => setDeleting(undefined)}
        confirm={() => {
          setDeleting(undefined);
          if (!deletePlan(deleting.name)) return setError(true);
          setError(false);
          if (a === deleting.name) setA(undefined);
          if (b === deleting.name) setB(undefined);
        }}>
        Delete the saved copy of <strong>{deleting.name}</strong>? Your open goals and drafts stay in the Planner.
      </PlannerDeleteDialog>}
      {error && <p role="alert">Couldn’t delete this plan. Check local storage.</p>}
      <ExploreTable label="Saved plans">
        <thead><tr><th>Plan</th><th className="num">Goals</th><th className="num">Estimate</th>
          <th className="saved-date">Saved</th><th aria-label="Actions" /></tr></thead>
        <tbody>
          {plans.slice().reverse().map(p => (
            <ExploreRow key={p.name} name={p.name} label={p.name} columns={5} details={<SavedDetails plan={p} skills={skills} />}>
              <td className="num">{p.editor?.goals.length ?? p.request.sequence?.length ?? 1}</td>
              <td className="num">{!p.result ? "Not calculated" : p.result.mode === "advance" ? "Saves " + hrs(p.result.bestHours)
                : !p.result.reached ? "Blocked" : hrs(p.result.bestHours)}</td>
              <td className="saved-date">{new Date(p.savedAt).toLocaleString()}</td>
              <td className="saved-actions">
                <button type="button" className="btn btn--small" data-help="planner.openPlan" onClick={() => onOpen(p)}>Load</button>
                <button type="button" className="btn btn--ghost btn--small" data-help="planner.deletePlan" onClick={() => setDeleting(p)}>Delete</button>
              </td>
            </ExploreRow>
          ))}
        </tbody>
      </ExploreTable>
      {estimated.length >= 2 ? (
        <div className="next-compare" data-help="next.compare">
          <div className="next-ask-row">
            <span className="field-label">Compare</span>
            <Select value={a ?? ""} onChange={(v) => setA(String(v))} aria-label="First plan">
              <option value="">—</option>
              {estimated.map((p) => (
                <option key={p.name} value={p.name}>
                  {p.name}
                </option>
              ))}
            </Select>
            <span className="field-label">with</span>
            <Select value={b ?? ""} onChange={(v) => setB(String(v))} aria-label="Second plan">
              <option value="">—</option>
              {estimated.map((p) => (
                <option key={p.name} value={p.name}>
                  {p.name}
                </option>
              ))}
            </Select>
          </div>
          {pa && pb && pa !== pb ? (
            <>
              <div className="next-columns">
                {[pa, pb].map((p) => (
                  <div key={p.name} className="planner-card">
                    <div className="planner-card-head">
                      <h3>{p.name}</h3>
                    </div>
                    <p>
                      {p.result.next ? `First: ${actionLabel[p.result.next.kind]}${p.result.next.what}` : "—"} ·{" "}
                      {p.result.mode === "advance" ? `saves ${hrs(p.result.bestHours)}`
                        : p.result.reached ? `${hrs(p.result.bestHours)} to the goal` : "out of reach"}
                    </p>
                    <ol className="next-list">
                      {p.result.stretches.map((s, i) => (
                        <li key={i}>
                          {hrs(s.from)}{s.kind !== "get" && `–${hrs(s.to)}`} · {s.kind === "idle" ? "nothing (stalled)" : s.name}
                          {s.fight?.loadout && ` · ${fightSetup(s.fight.loadout)}`}
                        </li>
                      ))}
                    </ol>
                  </div>
                ))}
              </div>
              <ul className="next-list">
                {diff.map((d, i) => (
                  <li key={i}>{d}</li>
                ))}
              </ul>
            </>
          ) : null}
        </div>
      ) : null}
    </section>
  );
}
