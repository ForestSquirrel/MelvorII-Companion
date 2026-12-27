// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import type { WorldSkillTask } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import { Select } from "../components/Select";
import { taskProgress, taskUnit } from "../data/worldPlans";
import { formatNumber } from "../lib/format";

const rank = (t: WorldSkillTask) => t.unavailable ? 2 : t.setup ? t.equipItem ? -1 : 1 : 0;

export function SkillTaskPicker({ tasks, value, loading, onChange, group }: {
  group: "levels" | "skilltask" | "equipment" | "pets"; tasks?: WorldSkillTask[]; value?: string; loading: boolean; onChange: (id?: string) => void;
}) {
  const [filter, setFilter] = useState<string>();
  const guilds = useMemo(() => [...new Map(tasks?.map((t) => [t.key, t.skill.name]))]
    .sort((a, b) => a[1].localeCompare(b[1])), [tasks]);
  const picked = tasks?.find((t) => t.id === value);
  const key = picked?.key ?? (guilds.some(([k]) => k === filter) ? filter : "");
  const options = useMemo(() => (tasks ?? [])
    .filter((t) => !key || t.key === key)
    .sort((a, b) => rank(a) - rank(b) || a.skill.name.localeCompare(b.skill.name)
      || b.progress / b.max - a.progress / a.max || a.points - b.points)
    .map((t) => ({
      id: t.id, name: t.label, icon: t.pet?.icon ?? t.equipItem?.icon ?? t.combatItem?.icon ?? t.passiveItem?.icon ?? t.animal?.icon ?? t.skill.icon, dim: rank(t) > 0,
      group: rank(t) < 0 ? "Ready to equip" : [t.skill.name, `${t.skill.name} · Check setup`, `${t.skill.name} · Unavailable`][rank(t)],
      sub: `${t.skill.name} · ${t.category} · +${t.points} ${t.points === 1 ? "pt" : "pts"} · ${taskProgress(t)}`
        + (t.unavailable ? " · Unavailable" : rank(t) < 0 ? " · Ready to equip" : t.setup ? " · Check setup" : ""),
    })), [tasks, key]);
  return (
    <div className="next-guild">
      <label className="field field--inline" data-help="next.skillGuild">
        <span className="field-label">Guild</span>
        <Select aria-label={group === "pets" ? "Pet Guild" : group === "equipment" ? "Equipment Guild" : group === "levels" ? "Combat Guild" : "Skilling Guild"}
          value={key} onChange={(v) => { setFilter(String(v)); onChange(undefined); }}>
          <option value="">All skills</option>
          {guilds.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </Select>
      </label>
      <div className="field field--inline next-guild-task" data-help="next.skillTask">
        <span className="field-label">Task</span>
        <IconPicker value={value} options={options} onChange={onChange} disabled={!options.length}
          placeholder={loading && !tasks ? "Reading tasks…" : group === "equipment" ? "Pick equipment or a toolbelt item"
            : group === "pets" ? "Pick a missing pet" : group === "levels" ? "Pick a level, Slayer or loot task" : "Pick an unfinished skilling task"} />
      </div>
    </div>
  );
}

export function SkillTaskHint({ task, chosen, error, loading, count }: {
  task?: WorldSkillTask; chosen?: string; error?: string; loading: boolean; count?: number;
}) {
  const remaining = task ? task.max - task.progress : 0;
  const noun = task?.pet ? "unlock" : task?.unit === "levels" ? "level" : task?.unit === "assignments" ? "assignment" : task?.combatItem ? "item" : task?.equipItem ? "equip action"
    : task?.nodeTask ? task.unit.slice(0, -1) : "";
  const unit = task?.journalTask || task?.observationTask || task?.passiveItem || task?.ranchTask ? taskUnit(task, remaining) : noun && noun + (remaining === 1 ? "" : "s");
  return (
    <div aria-live="polite">
      <p className="planner-hint">
        {error ?? task?.unavailable ?? (task ? <>{!task.herdSize && <strong>{task.animal && remaining > 0 && remaining < 0.001 ? "<0.001" : formatNumber(remaining)}{unit && ` ${unit}`} left. </strong>}{task.rule}</>
          : loading ? "Reading Guild progress…" : chosen ? "This task is no longer unfinished. Choose another."
          : !count ? "No unfinished tasks in this group." : "Search by skill or requirement. Grey tasks explain what they need.")}
      </p>
      {task?.setup && <p className={task.equipItem ? "planner-hint" : "next-out"}>{task.equipItem && <strong>Ready now. </strong>}{task.setup}</p>}
    </div>
  );
}

export function SkillTaskSummary({ task }: { task: WorldSkillTask }) {
  return (
    <div className="next-task-summary" data-help="next.skillCredit">
      <div className="next-guild-label">
        {task.category} · +{task.points} Guild {task.points === 1 ? "point" : "points"}
        <span>{task.pet ? task.progress >= task.max ? "Unlocked" : "Missing at the start" : `${taskProgress(task)} at the start`}</span>
      </div>
      {!task.pet && <>
        {task.herdSize && !task.progress
          ? <progress value={task.largestHerd ?? 0} max={task.herdSize} aria-label="Largest herd at the start" />
          : <progress value={task.progress} max={task.max} aria-label="Guild progress at the start" />}
        <p className="planner-hint">{task.rule}</p>
      </>}
    </div>
  );
}
