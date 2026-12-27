import { api } from "../api/client";
import { iconUrl } from "../api/icons";
import type { PlanQuantity, WorldGoalSkill, WorldProduction, WorldProductionStep } from "../api/types";
import type { TrainingLink } from "../data/Navigation";
import { CandidateGear } from "../components/combat/CandidateGear";
import { IconPicker } from "../components/IconPicker";
import { ItemPicker } from "../components/PlannerItemPicker";
import { Select } from "../components/Select";
import { useFetch } from "../data/useFetch";
import { formatLevel, formatNumber } from "../lib/format";
import { fightSetup, taskProgress, taskUnit as goalUnit, techniqueGoal, type TechniqueChoice } from "../data/worldPlans";

export function TechniqueInputs({ value, onChange, saveReadAt, next }: {
  value?: TechniqueChoice;
  onChange: (choice: TechniqueChoice) => void;
  saveReadAt?: string;
  next?: boolean;
}) {
  const table = useFetch(() => api.calc("agility", {}), `next-techniques-${saveReadAt}`);
  const techniques = new Map<string, { id: string; name: string; level: number; cap: number }>();
  for (const row of table.value?.rows ?? []) for (const p of row.progress ?? []) {
    if (p.target.type === "AgilityTechnique") techniques.set(p.target.id, { id: p.target.id, name: p.target.name, level: p.level, cap: p.cap });
  }
  const selected = value && techniques.get(value.id);
  return (
    <div className="next-production">
      <label className="field field--inline" data-help="next.technique">
        <span className="field-label">Technique</span>
        <Select aria-label={next ? "Next Agility technique" : "Agility technique"} value={value?.id ?? ""} onChange={(v) => {
          const t = techniques.get(String(v));
          if (t) onChange({ id: t.id, name: t.name, cap: t.cap, target: Math.min(t.cap, t.level + 1) });
        }}>
          {!value && <option value="">{table.loading ? "Loading…" : "Choose a technique"}</option>}
          {value && !selected && <option value={value.id}>{value.name}</option>}
          {[...techniques.values()].sort((a, b) => a.name.localeCompare(b.name)).map((t) =>
            <option key={t.id} value={t.id}>{t.name} ({t.level} / {t.cap})</option>)}
        </Select>
      </label>
      {value && <label className="field field--inline" data-help="next.techniqueLevel">
        <span className="field-label">to level</span>
        <input aria-label={next ? "Next technique level" : "Technique level"} className="input next-num" type="number"
          min={1} max={value.cap} step={1} value={value.target}
          onChange={(e) => onChange({ ...value, target: e.target.value === "" ? "" : Number(e.target.value) })} />
      </label>}
      {table.error && <p className="next-out">{table.error}</p>}
      {value && !techniqueGoal(value, false) && <span className="next-out">Enter a whole level from 1 to {value.cap}.</span>}
      {selected && value && value.target !== "" && value.target <= selected.level && value.target >= 1 &&
        <span className="planner-hint">Already at level {selected.level}.</span>}
    </div>
  );
}

export interface ActionChoice {
  skill: string;
  rows: string[];
  count: number | "";
}

export interface TrainingChoice {
  fastestXp?: boolean;
  trainWith?: string[];
  trainAt?: TrainingLink["trainAt"];
  rows?: string[];
  names?: string[];
  fromScratch?: boolean;
}

export function TrainingInputs({ skill, value, onChange, saveReadAt, next, skills, spot }: {
  spot?: TrainingLink;
  skill: string;
  skills: WorldGoalSkill[];
  value: TrainingChoice;
  onChange: (choice: TrainingChoice) => void;
  saveReadAt?: string;
  next?: boolean;
}) {
  if (skills.some(s => s.key === skill && s.combat)) {
    const more = value.trainWith ?? [];
    return <>
      {spot && <div className="next-spot" data-help="next.trainingSpot">
        <label className="toggle">
          <input type="checkbox" checked={!!value.trainAt} onChange={(e) =>
            onChange({ ...value, trainAt: e.target.checked ? spot.trainAt : undefined })} />
          {next ? "Use this setup for the next goal" : "Keep this setup"} · {spot.enemyName} · {fightSetup(spot.gear)}
        </label>
        {value.trainAt && <>
          <CandidateGear c={spot.gear} />
          {spot.gear.notOwned.length > 0 && <span className="next-out">
            Check ownership of {spot.gear.notOwned.map((i) => i.name).join(", ")}.
          </span>}
        </>}
      </div>}
      <div className="next-train-with" data-help="next.trainWith" role="group"
        aria-label={next ? "Additional combat skills for the next goal" : "Additional combat skills"}>
        <span className="field-label">Also train to this level</span>
        {skills.filter(s => s.combat && s.key !== skill).map(s =>
          <label className="toggle" key={s.key}>
            <input type="checkbox" checked={more.includes(s.key)} onChange={(e) => {
              const selected = e.target.checked ? [...more, s.key] : more.filter(k => k !== s.key);
              onChange({ ...value, trainWith: selected.length ? selected : undefined });
            }} />
            {s.name} ({formatLevel(s.level)})
          </label>)}
      </div>
    </>;
  }
  return <>
    <label className="toggle" data-help="next.fastestXp">
      <input type="checkbox" checked={!!value.fastestXp} onChange={(e) =>
        onChange({ ...value, fastestXp: e.target.checked || undefined })} />
      Rank by XP/h
    </label>
    <label className="toggle" data-help="next.trainingRows">
      <input type="checkbox" checked={!!value.rows} onChange={(e) =>
        onChange({ ...value, rows: e.target.checked ? [] : undefined, names: undefined })} />
      Choose training activities
    </label>
    <label className="toggle" data-help="next.scratch">
      <input type="checkbox" checked={!!value.fromScratch} onChange={(e) =>
        onChange({ ...value, fromScratch: e.target.checked || undefined })} />
      {next ? "Start this goal from scratch" : "Start from scratch"}
    </label>
    {value.rows && <div className="next-production">
      <ActivityRows skill={skill} rows={value.rows} saveReadAt={saveReadAt} training
        onChange={(rows, names) => onChange({ ...value, rows, names })} />
    </div>}
  </>;
}

export function ActionInputs({ value, onChange, skills, saveReadAt, next }: {
  value: ActionChoice;
  onChange: (choice: ActionChoice, names?: string[]) => void;
  next?: boolean;
  skills: WorldGoalSkill[];
  saveReadAt?: string;
}) {
  const { skill, rows, count } = value;
  return (
    <div className="next-production">
      <label className="field field--inline" data-help="next.actionSkill">
        <span className="field-label">Skill</span>
        <Select aria-label={next ? "Next action skill" : "Action skill"} value={skill} onChange={(v) => onChange({ ...value, skill: String(v), rows: [] }, [])}>
          {skills.filter((s) => !s.combat).map((s) => <option key={s.key} value={s.key}>{`${s.name} (${s.level})`}</option>)}
        </Select>
      </label>
      <ActivityRows skill={skill} rows={rows} saveReadAt={saveReadAt} onChange={(ids, names) => onChange({ ...value, rows: ids }, names)}>
        <label className="field field--inline" data-help="next.actionCount">
          <span className="field-label">Actions</span>
          <input aria-label={next ? "Next action count" : "Actions"} type="number" className="input next-target-count" min={1} max={2147483647} step={1} value={count}
            onChange={(e) => onChange({ ...value, count: e.target.value === "" ? "" : Number(e.target.value) })} />
        </label>
      </ActivityRows>
    </div>
  );
}

function ActivityRows({ skill, rows, onChange, saveReadAt, training, children }: {
  skill: string;
  rows: string[];
  onChange: (ids: string[], names: string[]) => void;
  saveReadAt?: string;
  training?: boolean;
  children?: React.ReactNode;
}) {
  const table = useFetch(() => api.calc(skill, {}), `next-actions-${skill}-${saveReadAt}`);
  const choices = table.value?.skill === skill ? table.value.rows : [];
  const change = (ids: string[]) => onChange(ids, ids.map(id => choices.find(r => r.id === id)?.name ?? id));
  const selected = rows.map((id) => choices.find((r) => r.id === id));
  const options = choices.filter((r) => !rows.includes(r.id)).map((r) => ({
    id: r.id, name: r.name, icon: r.icon, dim: !r.unlocked,
    sub: [r.group, `Level ${r.levelRequired}`, r.unlocked ? undefined : "Locked"].filter(Boolean).join(" · "),
  }));
  return (
    <>
      <div className="field field--inline next-guild-task" data-help="next.actionRows">
        <span className="field-label">{training ? "Train with" : "Activity"}</span>
        <IconPicker key={skill} placeholder={table.loading ? "Loading…" : rows.length ? "Add another choice" : "Choose an activity"}
          disabled={!options.length} options={options} onChange={(id) => id && change([...rows, id])} />
      </div>
      {children}
      {table.error && <p className="next-out">{table.error}</p>}
      {rows.length > 0 && (
        <div className="next-chosen" data-help="next.actionRemove">
          <span className="planner-hint">{training ? "Train only with" : rows.length > 1 ? "Any of these count" : "Count only"}</span>
          {rows.map((id, i) => {
            const row = selected[i];
            return (
              <button key={id} type="button" className="btn btn--ghost btn--small" aria-label={`Remove ${row?.name ?? id}`}
                onClick={() => change(rows.filter((r) => r !== id))}>
                {row?.icon && <img className="planner-step-icon" alt="" src={iconUrl(row.icon)} />}
                {row?.name ?? id}{row && !row.unlocked ? " · locked" : ""} ×
              </button>
            );
          })}
        </div>
      )}
      {selected.map((r) => r && !r.unlocked && r.requirement &&
        <p key={r.id} className="planner-hint">{r.name} requires {r.requirement}.</p>)}
    </>
  );
}

export interface ItemChoice {
  item?: string;
  quantity: number | "";
}

export function ItemInputs({ value, onChange, scratch, next, sale }: {
  value: ItemChoice;
  onChange: (choice: ItemChoice) => void;
  scratch: boolean;
  next?: boolean;
  sale?: boolean;
}) {
  return (
    <div className="next-production">
      <div className="field field--inline" data-help="next.product">
        <span className="field-label">Item</span>
        <ItemPicker label={next ? "Next item" : undefined} value={value.item} onChange={(item) => onChange({ ...value, item })} />
      </div>
      <label className="field field--inline" data-help="next.productQuantity">
        <span className="field-label">{sale ? "Sell" : scratch ? "Gain" : "Have"}</span>
        <input aria-label={next ? "Next item quantity" : "Item quantity"} type="number" className="input next-target-count" min={1} max={2147483647}
          value={value.quantity} step={1} onChange={(e) => onChange({ ...value, quantity: e.target.value === "" ? "" : Number(e.target.value) })} />
      </label>
      {sale && <span className="planner-hint" data-help="next.sale">
        Sell unlocked bank copies for GP in the game. Add an earlier goal to collect them first.
      </span>}
    </div>
  );
}

export function productTitle(goal: WorldProduction, progress = false): string {
  const count = `${progress ? `${formatNumber(goal.done)} / ` : ""}${formatNumber(goal.target)}`;
  if (goal.sale) return `Sell ${count} × ${goal.name}`;
  if (goal.guild) {
    const { skill, label } = goal.guild;
    const name = label.startsWith(skill.name + " ") ? label : `${skill.name} · ${label}`;
    if (goal.guild.herdSize) return progress ? `${name} · ${taskProgress(goal.guild)}` : name;
    return progress ? `${name} · ${count} ${goalUnit(goal.guild)}` : name;
  }
  if (goal.technique) {
    const { level, targetLevel } = goal.technique;
    if (!progress) return `${goal.name} · level ${targetLevel}`;
    return level >= targetLevel ? `${goal.name} · level ${level} · ${formatNumber(goal.done)} XP`
      : `${goal.name} · level ${level} → ${targetLevel} · ${count} XP`;
  }
  if (goal.item) return `${goal.fromScratch ? "Gain" : "Have"} ${count} × ${goal.name}`;
  if (progress) return `${goal.name} · ${goal.trackingNote ? "about " : ""}${count} actions`;
  return `${count} × ${goal.name}`;
}

export function ProductionNote({ goal }: { goal: WorldProduction }) {
  return (
    <>
      {goal.trackingNote && <p className="planner-hint" data-help="next.actionTracking">{goal.trackingNote}</p>}
      {goal.uncertain && <p className="next-out">Some activity between saves could not be matched to the chosen rows. The count excludes it.</p>}
    </>
  );
}

function quantities(items: PlanQuantity[]) {
  return items.map(({ item, quantity }) => `${quantity < 0.01 ? "<0.01" : formatNumber(Number(quantity.toFixed(2)))} × ${item.name}`).join(", ");
}

// A Golden Starfall can be far below 0.1% per study.
export function studyChance(p: number) {
  return p.toLocaleString(undefined, { style: "percent", maximumSignificantDigits: 4 });
}

export function ProductionDetails({ step, unit: taskUnit, technique, hunting }: { step: WorldProductionStep; unit?: string; technique?: string; hunting?: boolean }) {
  if (step.hunt) {
    const h = step.hunt;
    return (
      <details className="next-loot" data-help="next.journal">
        <summary>
          {h.training ? "Training" : "Journal"} · {h.fromLevel === h.toLevel ? `level ${h.toLevel}` : `level ${h.fromLevel} → ${h.toLevel}`}
          {h.found && ` · ${h.found.name}`} · {formatNumber(step.actions)} {step.actions === 1 ? "catch" : "catches"}
        </summary>
        <div><strong>Journal XP</strong> {formatNumber(h.fromXp)} → {formatNumber(h.toXp)}</div>
        <div>{formatNumber(h.tracks)} tracking {h.tracks === 1 ? "step" : "steps"} · {formatNumber(h.attempts)} trap {h.attempts === 1 ? "attempt" : "attempts"}</div>
        {h.trap && <div><strong>Have ready</strong> {formatNumber(h.requiredTraps)} × {h.trap.name}</div>}
        {!!step.supplies.length && <div><strong>Uses</strong> {quantities(step.supplies)}</div>}
        {!!step.products.length && <div><strong>In this example</strong> {quantities(step.products)}</div>}
      </details>
    );
  }
  const unit = step.conversion ? "use" : hunting ? "catch" : "action";
  const amount = Math.abs(step.actions - Math.round(step.actions)) > 1e-8
    ? `≈${formatNumber(step.actions)}` : formatNumber(Math.round(step.actions));
  const xp = taskUnit === "levels" || taskUnit === "techniques" || taskUnit === "unlock";
  const techniques = step.techniqueCredit;
  const creditUnit = step.taskProgress === 1 && taskUnit === "harvests" ? "harvest"
    : step.taskProgress === 1 && taskUnit === "animals petted" ? "animal petted" : taskUnit ?? "credit";
  const focused = technique && techniques?.find((c) => c.item.id === technique);
  const credit = focused ? ` · +${formatNumber(Number(focused.quantity.toFixed(2)))} ${focused.item.name} XP`
    : step.taskProgress != null && step.taskProgress > 0
    ? ` · +${formatNumber(Number(step.taskProgress.toFixed(2)))} ${xp ? "XP" : creditUnit}` : "";
  const odds = step.observationChance ? ` · ${studyChance(step.observationChance)} per study` : "";
  const label = step.knowledge
    ? `${formatNumber(step.actions)} ${step.actions === 1 ? "study" : "studies"} · Knowledge ${formatNumber(Math.floor(step.knowledge.from))} → ${formatNumber(Math.floor(step.knowledge.to))}${odds}`
    : `${step.guildRank ?? (step.main ? "Goal" : "Supplies")} · ${amount} ${unit}${step.actions === 1 ? "" : hunting ? "es" : "s"}${credit}`;
  const rolled = step.rolledItem;
  const expected = rolled ? step.products.filter((q) => q.item.id !== rolled.id) : step.products;
  const ready = hunting ? undefined : step.requiredIngredients;
  if (!techniques?.length && !rolled && !step.products.length && !step.supplies.length && !ready?.length) return <div className="planner-hint">{label}</div>;
  return (
    <details className="next-loot" data-help="next.materials">
      <summary>{label} · {techniques?.length ? "Technique XP & materials" : "Materials"}</summary>
      {!!techniques?.length && <div><strong>{technique ? "Technique XP" : "Toward the task"}</strong> {techniques.map(({ item, quantity }) =>
        `${item.name} +${formatNumber(Number(quantity.toFixed(2)))} XP`).join(", ")}</div>}
      {ready?.length ? <>
        <div><strong>Have ready</strong> {quantities(ready)}</div>
        <div><strong>Expected use</strong> {step.supplies.length ? quantities(step.supplies) : "None"}</div>
      </> : !!step.supplies.length && <div><strong>{hunting ? "Expected use" : "Uses"}</strong> {quantities(step.supplies)}</div>}
      {rolled && <div><strong>In this example</strong> {formatNumber(step.products.find((q) => q.item.id === rolled.id)?.quantity ?? 0)} × {rolled.name}</div>}
      {!!expected.length && <div><strong>Expected output</strong> {quantities(expected)}</div>}
    </details>
  );
}
