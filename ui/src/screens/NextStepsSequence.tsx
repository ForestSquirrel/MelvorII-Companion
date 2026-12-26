import { useState } from "react";
import type { WorldGoalSkill, WorldSequenceGoal } from "../api/types";
import { Select } from "../components/Select";
import type { TrainingLink } from "../data/Navigation";
import { useGameData } from "../data/GameDataContext";
import { canHunt, huntingSummary, techniqueGoal, validCount, type TechniqueChoice } from "../data/worldPlans";
import { formatLevel, formatNumber, VIRTUAL_CAP } from "../lib/format";
import { HuntingInputs } from "./NextStepsHunting";
import { ActionInputs, ItemInputs, TechniqueInputs, TrainingInputs, type ActionChoice, type ItemChoice, type TrainingChoice } from "./NextStepsProduction";

export interface QueuedGoal {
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

/** Follow-up goals share the main form's settings. Only the goal itself and
 * the decision to start from scratch belong to each entry. */
export function SequenceEditor({ goals, onChange, skills, free, saveReadAt, spot }: {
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
      case "goal": return [step.skill, ...step.trainWith ?? []].map(skillName).join(" + ") + " " + formatLevel(step.targetLevel)
        + (names.length ? " · " + names.join(" / ") : "") + (step.fromScratch ? " · from scratch" : "");
      case "item": return (step.fromScratch ? "Gain " : "Have ") + formatNumber(step.quantity) + " × " + (lookup(step.item, "Item")?.name ?? step.item);
      case "technique": return `${names[0]} · level ${step.targetLevel}${step.fromScratch && !free ? " · from scratch" : ""}`;
      case "actions": return skillName(step.skill) + " · " + formatNumber(step.count) + " × " + names.join(" / ") + (step.fromScratch && !free ? " · from scratch" : "");
    }
  };
  const entry = (): WorldSequenceGoal | undefined => {
    if (kind === "note") return note.trim() ? { mode: "note", text: note.trim() } : undefined;
    if (kind === "goal") {
      if (target && validCount(target) && target > current && target <= VIRTUAL_CAP && training.rows?.length !== 0)
        return { mode: kind, skill, targetLevel: target, rows: training.rows, fromScratch: training.fromScratch,
          trainWith: training.trainWith, trainAt: training.trainAt };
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
          {goals.map((g, i) => <li key={i}>
            <div>
              <span>{describe(g)}
                {g.step.mode !== "note" && g.step.hunting &&
                  " · " + huntingSummary(g.step.hunting, id => lookup(id, "Item")?.name ?? id)}
              </span>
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
          <option value="actions">Do an action</option>
          <option value="technique">Agility technique</option>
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
        </> : kind === "item" ? <ItemInputs value={product} onChange={setProduct} scratch={scratch} next /> :
          kind === "technique" ? <TechniqueInputs value={technique} onChange={setTechnique} saveReadAt={saveReadAt} next /> :
          <ActionInputs value={activity} onChange={(v, n) => { setActivity(v); if (n) setNames(n); }} skills={skills} saveReadAt={saveReadAt} next />}
        {(kind === "item" || ((kind === "actions" || kind === "technique") && !free)) && (
          <label className="toggle" data-help="next.scratch">
            <input type="checkbox" checked={scratch} onChange={(e) => setScratch(e.target.checked)} />
            Start this goal from scratch
          </label>
        )}
        {showHunting && <HuntingInputs next value={hunting} onChange={setHunting} saveReadAt={saveReadAt} />}
        <button type="button" className="btn btn--ghost btn--small" data-help="next.addGoal" disabled={!add}
          onClick={() => {
            if (!add) return;
            const trainingNames = training.trainAt && spot ? [spot.enemyName, spot.gear.stance.name] : training.names ?? [];
            onChange([...goals, { step: add, names: kind === "goal" ? trainingNames
              : kind === "actions" ? names : kind === "technique" && technique ? [technique.name] : [] }]);
            if (kind === "note") setNote("");
            if (showHunting) setHunting(undefined);
          }}>
          Add goal
        </button>
      </div>
      {goals.length > 0 && <span className="planner-hint">Plan all {goals.length + 1} goals in order. New finds and action counts start when each goal begins.</span>}
    </div>
  );
}
