import { useState } from "react";
import { api } from "../api/client";
import type { CombatChoice, EnemySummary, ObjectRef, WorldGoalSkill, WorldSequenceGoal } from "../api/types";
import { useFetch } from "../data/useFetch";
import { newGoalId } from "../data/planStore";
import { Select } from "../components/Select";
import type { TrainingLink } from "../data/Navigation";
import { useGameData } from "../data/GameDataContext";
import { canHunt, combatTitle, defaultFight, estimateOnly, fightIds, huntingSummary, requestFight, techniqueGoal, validCount, validFight, type TechniqueChoice } from "../data/worldPlans";
import { formatLevel, formatNumber, VIRTUAL_CAP } from "../lib/format";
import { DropInputs, EnemyPicker } from "./NextStepsCombat";
import { HuntingInputs } from "./NextStepsHunting";
import { ActionInputs, ItemInputs, TechniqueInputs, TrainingInputs, type ActionChoice, type ItemChoice, type TrainingChoice } from "./NextStepsProduction";

export interface QueuedGoal {
  id: string;
  step: WorldSequenceGoal;
  names: string[];
}

export function ChecklistInput({ text, onChange, next }: { text: string; onChange: (text: string) => void; next?: boolean }) {
  return <label className="field field--inline" data-help="next.checklist">
    <span className="field-label">Reminder</span>
    <input className="input planner-note-input" aria-label={next ? "Next checklist line" : "Checklist line"}
      placeholder="Something to do…" value={text} onChange={(e) => onChange(e.target.value)} />
  </label>;
}

/** Override a list's default without losing the choice when this goal moves. */
export function FightSupplyChoice({ number, plan, value, onChange }: {
  number: number; plan: boolean; value?: boolean; onChange: (choice?: boolean) => void;
}) {
  return (
    <label className="field field--inline" data-help="next.goalSupplies">
      <span className="field-label">{number === 1 ? "Goal 1 · " : ""}Fight supplies</span>
      <Select aria-label={`Fight supplies for goal ${number}`} value={value == null ? "plan" : value ? "steps" : "shop"}
        onChange={v => onChange(v === "plan" ? undefined : v === "steps")}>
        <option value="plan">Plan ({plan ? "steps" : "shopping"})</option>
        <option value="steps">Make as steps</option>
        <option value="shop">Shopping list</option>
      </Select>
    </label>
  );
}

/** Goals share the bank and gear search settings. Each counter starts on its own turn. */
export function SequenceEditor({ goals, onChange, skills, enemies, drops, initialStances, free, saveReadAt, spot, supplies }: {
  enemies: EnemySummary[];
  initialStances?: CombatChoice[];
  supplies?: { plan: boolean; applies: (goal: WorldSequenceGoal) => boolean };
  drops: ObjectRef[];
  spot?: TrainingLink;
  goals: QueuedGoal[];
  onChange: (goals: QueuedGoal[]) => void;
  skills: WorldGoalSkill[];
  free: boolean;
  saveReadAt?: string;
}) {
  const { lookup } = useGameData();
  const [kind, setKind] = useState<WorldSequenceGoal["mode"]>("goal");
  const [note, setNote] = useState("");
  const [enemy, setEnemy] = useState(defaultFight);
  const [drop, setDrop] = useState<string>();
  const [quantity, setQuantity] = useState(100);
  const needSetup = kind === "kills" && !initialStances;
  const setup = useFetch(needSetup ? () => api.combatSetup({}) : null, needSetup ? "world-combat" : "");
  const stances = initialStances ?? setup.value?.allStances ?? [];
  const [skill, setSkill] = useState("mining");
  const [training, setTraining] = useState<TrainingChoice>({});
  const [hunting, setHunting] = useState<Record<string, string>>();
  const [level, setLevel] = useState<number | "">();
  const [product, setProduct] = useState<ItemChoice>({ quantity: 100 });
  const [activity, setActivity] = useState<ActionChoice>({ skill: "mining", rows: [], count: 100 });
  const [technique, setTechnique] = useState<TechniqueChoice>();
  const [names, setNames] = useState<string[]>([]);
  const [scratch, setScratch] = useState(false);
  const levels = [skill, ...training.trainWith ?? []].map(k => skills.find(s => s.key === k)?.level ?? 1);
  const current = Math.min(...levels);
  const target = level ?? Math.min(VIRTUAL_CAP, levels[0] + 1);
  const skillName = (key: string) => skills.find((s) => s.key === key)?.name ?? key;
  const describe = ({ step, names }: QueuedGoal) => {
    switch (step.mode) {
      case "note": return "Checklist · " + step.text;
      case "sell": return "Sell " + formatNumber(step.quantity) + " × " + (lookup(step.item, "Item")?.name ?? step.item);
      case "kills": return combatTitle({ skillName: names.join(" or "), combat: { ...step, enemies: undefined, style: step.style?.split(":").pop(),
        stance: stances.find(s => s.item.id === step.stance)?.item.name ?? step.stance?.split(":").pop() } })
        + (estimateOnly(step) ? " · estimate only" : "");
      case "drops": return "Collect " + formatNumber(step.quantity) + " × " + names[0] + " in combat";
      case "goal": return [step.skill, ...step.trainWith ?? []].map(skillName).join(" + ") + " " + formatLevel(step.targetLevel)
        + (names.length ? " · " + names.join(" / ") : "") + (step.fastestXp ? " · rank by XP/h" : "") + (step.fromScratch ? " · from scratch" : "");
      case "item": return (step.fromScratch ? "Gain " : "Have ") + formatNumber(step.quantity) + " × " + (lookup(step.item, "Item")?.name ?? step.item);
      case "technique": return `${names[0]} · level ${step.targetLevel}${step.fromScratch && !free ? " · from scratch" : ""}`;
      case "actions": return skillName(step.skill) + " · " + formatNumber(step.count) + " × " + names.join(" / ") + (step.fromScratch && !free ? " · from scratch" : "");
    }
  };
  const entry = (): WorldSequenceGoal | undefined => {
    if (kind === "note") return note.trim() ? { mode: "note", text: note.trim() } : undefined;
    if (kind === "sell") return product.item && product.quantity && validCount(product.quantity)
      ? { mode: kind, item: product.item, quantity: product.quantity } : undefined;
    if (kind === "kills") return validFight(enemy) ? { mode: kind, ...requestFight(enemy) } : undefined;
    if (kind === "drops") return drop && validCount(quantity) ? { mode: kind, item: drop, quantity } : undefined;
    if (kind === "goal") {
      if (target && validCount(target) && target > current && target <= VIRTUAL_CAP && training.rows?.length !== 0)
        return { mode: kind, skill, targetLevel: target, rows: training.rows, fromScratch: training.fromScratch,
          trainWith: training.trainWith, trainAt: training.trainAt, fastestXp: training.fastestXp };
    } else if (kind === "item") {
      if (product.item && product.quantity && validCount(product.quantity))
        return { mode: kind, item: product.item, quantity: product.quantity, fromScratch: scratch };
    } else if (kind === "technique") {
      return techniqueGoal(technique, scratch && !free);
    } else if (activity.rows.length && activity.count && validCount(activity.count)) {
      return { mode: kind, ...activity, count: activity.count, fromScratch: scratch && !free };
    }
  };
  const showHunting = canHunt(kind, kind === "actions" ? activity.skill : skill, free);
  const draft = entry();
  const add = draft && draft.mode !== "note" && showHunting && hunting ? { ...draft, hunting } : draft;
  const move = (i: number, step: number) => {
    const next = [...goals];
    next.splice(i + step, 0, ...next.splice(i, 1));
    onChange(next);
  };
  return (
    <div className="next-goals" data-help="next.then">
      {goals.length > 0 && (
        <ol className="next-queued" start={2} aria-label="Following goals">
          {goals.map((g, i) => <li key={g.id}>
            <div>
              <span>{describe(g)}
                {"hunting" in g.step && g.step.hunting &&
                  " · " + huntingSummary(g.step.hunting, id => lookup(id, "Item")?.name ?? id)}
              </span>
              {supplies?.applies(g.step) && (
                <FightSupplyChoice number={i + 2} plan={supplies.plan} value={g.step.fightSupplies} onChange={value =>
                  onChange(goals.map((other, j) => j === i ? { ...g, step: { ...g.step, fightSupplies: value } } : other))} />
              )}
              {goals.length > 1 && <>
                <button type="button" className="btn btn--ghost btn--small" disabled={!i} aria-label={`Move goal ${i + 2} earlier`}
                  data-help="next.reorder" onClick={() => move(i, -1)}>↑</button>
                <button type="button" className="btn btn--ghost btn--small" disabled={i === goals.length - 1} aria-label={`Move goal ${i + 2} later`}
                  data-help="next.reorder" onClick={() => move(i, 1)}>↓</button>
              </>}
              <button type="button" className="btn btn--ghost btn--small" aria-label={`Remove goal ${i + 2}`}
                data-help="next.removeGoal" onClick={() => onChange(goals.filter((_, j) => j !== i))}>Remove</button>
            </div>
          </li>)}
        </ol>
      )}
      <div className="next-ask-row">
        <span className="field-label">Then</span>
        <Select aria-label="Next goal type" data-help="next.then" value={kind} onChange={(v) => {
          setKind(String(v) as WorldSequenceGoal["mode"]);
          setScratch(false);
        }}>
          <option value="goal">Reach a level</option>
          <option value="item">Get an item</option>
          <option value="sell">Sell an item</option>
          <option value="actions">Do an action</option>
          <option value="technique">Agility technique</option>
          <option value="kills">Fight an enemy</option>
          <option value="drops">Combat drops</option>
          <option value="note">Checklist line</option>
        </Select>
        {kind === "note" ? <ChecklistInput text={note} onChange={setNote} next /> : kind === "goal" ? <>
          <Select value={skill} onChange={(v) => { setSkill(String(v)); setLevel(undefined); setTraining({}); }} aria-label="Next goal skill" data-help="next.skill">
            {skills.map((s) => <option key={s.key} value={s.key}>{s.name} ({formatLevel(s.level)})</option>)}
          </Select>
          <input className="input next-num" type="number" aria-label="Next target level" data-help="next.target"
            min={Math.min(VIRTUAL_CAP, current + 1)} max={VIRTUAL_CAP} value={target}
            onChange={(e) => setLevel(e.target.value === "" ? "" : Number(e.target.value))} />
          <TrainingInputs skill={skill} skills={skills} saveReadAt={saveReadAt} value={training} onChange={setTraining} spot={spot} next />
        </> : kind === "kills" ? <>
          <EnemyPicker value={enemy} onChange={setEnemy} enemies={enemies} stances={stances} position="next" />
          {needSetup && setup.error && <span className="sim-error" role="alert">{setup.error}</span>}
          {estimateOnly(enemy) && <span className="planner-hint">This restriction makes the entire list an estimate. Following will stay on the previous plan.</span>}
        </> : kind === "drops" ? <DropInputs drops={drops} item={drop} onItem={setDrop} quantity={quantity} onQuantity={setQuantity} next /> :
          kind === "item" || kind === "sell" ? <ItemInputs value={product} onChange={setProduct} scratch={scratch} sale={kind === "sell"} next /> :
          kind === "technique" ? <TechniqueInputs value={technique} onChange={setTechnique} saveReadAt={saveReadAt} next /> :
          <ActionInputs value={activity} onChange={(v, n) => { setActivity(v); if (n) setNames(n); }} skills={skills} saveReadAt={saveReadAt} next />}
        {(kind === "item" || ((kind === "actions" || kind === "technique") && !free)) && (
          <label className="toggle" data-help="next.scratch">
            <input type="checkbox" checked={scratch} onChange={(e) => setScratch(e.target.checked)} />
            Start this goal from scratch
          </label>
        )}
        {showHunting && <HuntingInputs next value={hunting} onChange={setHunting} free={free} saveReadAt={saveReadAt} />}
        <button type="button" className="btn btn--ghost btn--small" data-help="next.addGoal" disabled={!add}
          onClick={() => {
            if (!add) return;
            const trainingNames = training.trainAt && spot ? [spot.enemyName, spot.gear.stance.name] : training.names ?? [];
            const labels = add.mode === "kills" ? fightIds(add).map(id => enemies.find(e => e.id === id)?.name ?? id)
              : add.mode === "drops" ? [drops.find(d => d.id === add.item)?.name ?? add.item]
              : add.mode === "goal" ? trainingNames : add.mode === "actions" ? names
              : add.mode === "technique" && technique ? [technique.name] : [];
            onChange([...goals, { id: newGoalId(), step: add, names: labels }]);
            if (kind === "note") setNote("");
            if (showHunting) setHunting(undefined);
          }}>
          Add goal
        </button>
      </div>
      {goals.length > 0 && <span className="planner-hint">Plan all {goals.length + 1} goals in order. Each fight, drop or action count starts when its goal begins.</span>}
    </div>
  );
}
