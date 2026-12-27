import { useState } from "react";
import type { ObjectRef, PlanGoal, PlanQuantity, WorldFarmChoice, WorldGoalSources, WorldStretch } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { runQuestion, setBestLoadout, updateGoal, usePlan } from "../data/planStore";
import { formatLevelRange } from "../lib/format";
import { HuntingInputs } from "./NextStepsHunting";
import { SourceChoices, SourceRow } from "./NextStepsSources";
import { FightDetails } from "./NextStepsScreen";
import type { RouteTools } from "./PlannerMaterials";
import { count, planHours as duration, units } from "./plannerLogic";
import { activity, inputs, outputs, stepIcon, type PlannerRoute, type RoutePart } from "./plannerRoute";

export function PlannerSprite({ part, step, item }: { part: RoutePart; step?: WorldStretch; item?: ObjectRef }) {
  const { lookup } = useGameData();
  const icon = (step && stepIcon(step, id => lookup(id, "Item")?.icon)) ??
    item?.icon ?? (item?.type === "Item" ? lookup(item.id, "Item")?.icon : undefined) ?? part.quote.skillIcon;
  return icon ? <span className="planner-step-icon" aria-hidden="true">
    <ItemIcon icon={icon} name={step ? activity(step) : item?.name ?? part.title} size={26} />
  </span> : null;
}

/** Keep overrides reachable while a search runs or a source is blocked. */
export function GoalSources({ goal, resolved, saveReadAt }: { goal: PlanGoal; resolved?: WorldGoalSources; saveReadAt?: string }) {
  const { rules } = usePlan();
  if (goal.kind === "note") return null;
  return <div className="wm-sources">
    <SourceChoices choices={resolved?.sources ?? goal.sources ?? {}} farming={resolved?.farming ?? goal.farming ?? {}}
      target={goal.item} fight={rules.combatSuppliers} saveReadAt={saveReadAt}
      gatherPlanting={rules.gatherPlanting} gatherUpkeep={rules.gatherUpkeep} repairPastures={rules.repairPastures}
      onChange={(_, sources, farming) => updateGoal(goal.id, { sources, farming })} />
    {(goal.kind === "item" || goal.kind === "level" || goal.kind === "action" || goal.kind === "technique") &&
      <HuntingInputs value={goal.options?.hunting} saveReadAt={saveReadAt} free={false} onChange={hunting =>
        updateGoal(goal.id, { options: { ...goal.options, hunting: hunting ?? {} } })} />}
  </div>;
}

export function ItemSource({ route, part, item, saveReadAt }: {
  route: PlannerRoute; part: RoutePart; item: string; saveReadAt?: string;
}) {
  const { saved, since } = usePlan();
  const req = route.request;
  const settings = part.question ?? req;
  const [sources, setSources] = useState(settings.sources ?? {});
  const [farming, setFarming] = useState<Record<string, WorldFarmChoice>>(settings.farming ?? {});
  const value = sources[item];
  const apply = (next: typeof sources, plots: typeof farming) => {
    if (part.goal) updateGoal(part.goal.id, { sources: next, farming: plots });
    else if (part.question && req.sequence) {
      runQuestion({ ...req, sequence: req.sequence.map(g => g === part.question ? { ...g, sources: next, farming: plots } : g) }, since);
    } else runQuestion({ ...req, sources: next, farming: plots }, since);
  };
  if (saved || !part.number || settings.mode === "note" || settings.mode === "advance" || settings.mode === "slayer") return null;
  const change = (key: string) => {
    const next = { ...sources };
    if (key) next[item] = key;
    else delete next[item];
    const plots = { ...farming };
    if (key !== "farm:choose") delete plots[item];
    setSources(next);
    setFarming(plots);
    if (key !== "farm:choose") apply(next, plots);
  };
  return <div className="wm-source-edit">
    <SourceRow item={item} value={value} onChange={change}
      defaults={part.question ? req.sources : undefined} inheritedPlots={part.question ? req.farming : undefined}
      fight={!!req.combatSuppliers} dropsOnly={settings.mode === "drops" && settings.item === item}
      repairPastures={!!req.repairPastures} canClear={!!value} saveReadAt={saveReadAt}
      farming={farming} onFarming={setFarming} />
    {value === "farm:choose" && <button className="btn btn--small" data-help="planner.applyPlots" type="button"
      disabled={!farming[item]?.plots.length} onClick={() => apply(sources, farming)}>Apply plots</button>}
  </div>;
}

export function Bill({ label, lines }: { label: string; lines: PlanQuantity[] }) {
  if (!lines.length) return null;
  return <div className="wm-bill"><span className="planner-hint">{label}</span>
    {lines.map(({ item, quantity }, i) => <span key={i}>
      <ObjectRefChip objectRef={item} /> × {count(quantity)}
    </span>)}
  </div>;
}

export function WorkDetails({ step, part, onOpenCalc }: {
  step: WorldStretch; part: RoutePart; onOpenCalc: RouteTools["onOpenCalc"];
}) {
  const plan = usePlan();
  const fight = step.fight ?? step.loot;
  const skill = step.work?.skill;
  const enemy = step.work?.enemy;
  const best = enemy && plan.goals.some(g => g.bestLoadout?.includes(enemy.id));
  const hunt = step.production?.hunt;
  return <div className="wm-stack wm-work">
    <div className="wm-tools">
      <span>{units(step)} {step.to > step.from && <>· {duration(step.to - step.from)} {step.online ? "" : "offline"}</>}</span>
      {skill && step.rowId && !fight && step.kind === "run" &&
        <button type="button" className="planner-link" data-help="planner.openCalc"
          onClick={() => onOpenCalc(skill, step.rowId!)}>Open calculator</button>}
    </div>
    {!!step.xpPerHour && <div>{count(step.xpPerHour)} XP/h · {formatLevelRange(step.fromLevel, step.toLevel)}</div>}
    {step.meal && <div>Auto-eat · {step.meal.food?.name ?? "No food"} {step.meal.risk && " · " + step.meal.risk}</div>}
    {hunt && <div>{hunt.tracks} tracks · {count(hunt.attempts)} attempts
      {hunt.trap && <> · Have {count(hunt.requiredTraps)} × {hunt.trap.name}</>}</div>}
    {step.production?.guildRank && <div>Working towards {step.production.guildRank}</div>}
    {step.work?.forUpgrade && <div>For {part.quote.upgrades?.find(u => u.id === step.work?.forUpgrade)?.name ??
      activity(part.rows.find(s => s.rowId === step.work?.forUpgrade) ?? step)}</div>}
    <Bill label="Have ready" lines={step.production?.requiredIngredients ?? []} />
    {!fight && <>
      <Bill label={step.equipItems ? "Equip" : step.payment ? "Pay" : "Uses"} lines={inputs(step)} />
      <Bill label={step.outside ? "Get separately" : "Yields"} lines={outputs(step)} />
    </>}
    {fight && <FightDetails fight={fight} measure={part.quote.combat?.measure} />}
    {step.loot && enemy && part.goal && plan.rules.combatSuppliers &&
      <label className="toggle" data-help="planner.bestLoot">
        <input type="checkbox" checked={!!best} onChange={e => setBestLoadout(part.goal!.id, enemy.id, e.target.checked)} />
        Compare owned gear at {enemy.name} across this plan
      </label>}
  </div>;
}
