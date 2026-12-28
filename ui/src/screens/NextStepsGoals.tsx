// SPDX-License-Identifier: MIT
import { useState } from "react";
import { api } from "../api/client";
import { ExploreRow, ExploreTable } from "./ExploreTable";
import { ItemIcon } from "../components/ItemIcon";
import type { WorldGoalSkill, WorldRefGoal, WorldRefGoalResult } from "../api/types";
import { SkillPicker } from "./PlannerPickers";
import { useFetch } from "../data/useFetch";
import { formatNumber, formatLevel, SKILL_CAP, VIRTUAL_CAP } from "../lib/format";

/** The generated skilling set stays quick. Combat comparisons are opt-in per skill. */
export function GoalsEditor({ goals, onChange, skills }: {
  goals?: WorldRefGoal[];
  onChange: (goals?: WorldRefGoal[]) => void;
  skills: WorldGoalSkill[];
}) {
  const generated = useFetch(api.worldGoals, "world-goals");
  const [skill, setSkill] = useState("woodcutting");
  const [level, setLevel] = useState<number | "">();
  const list = goals ?? (generated.value ?? []).map((g) => ({ skill: g.skill, level: g.level }));
  const find = (key: string) => skills.find((s) => s.key === key);
  const selected = find(skill);
  const current = selected?.level ?? 1;
  const entry = list.find((g) => g.skill === skill);
  const target = level ?? entry?.level ?? Math.min(current < SKILL_CAP ? SKILL_CAP : VIRTUAL_CAP, current + 5);
  const add = () => {
    if (!target || target <= current) return;
    const goal = { skill, level: target };
    onChange(entry ? list.map((g) => g.skill === skill ? goal : g) : [...list, goal]);
  };
  const combat = list.some((g) => find(g.skill)?.combat);
  return (
    <div className="next-goals" data-help="next.goals">
      <div className="field-label">
        {list.length ? `Measured on ${list.length} reference ${list.length === 1 ? "goal" : "goals"}` : "Add a reference goal"}
        {!goals && " · skilling by default"}
      </div>
      {!!list.length && (
        <div className="next-goal-chips">
          {list.map((g) => (
            <span key={g.skill} className="planner-level-chip">
              {find(g.skill)?.name ?? g.skill} {formatLevel(g.level)}
              <button type="button" className="btn btn--ghost btn--small" aria-label={`Remove ${find(g.skill)?.name ?? g.skill}`}
                onClick={() => onChange(list.filter((other) => other.skill !== g.skill))}>×</button>
            </span>
          ))}
        </div>
      )}
      <div className="next-ask-row">
        <SkillPicker value={skill} label="Goal skill" onChange={key => { setSkill(key); setLevel(undefined); }}
          skills={skills.filter(s => !["farming", "ranching", "agility"].includes(s.key))} />
        <input
          className="input next-num" type="number" aria-label="Reference level"
          min={Math.min(VIRTUAL_CAP, current + 0.1)} step={0.1} max={VIRTUAL_CAP} value={target}
          onChange={(e) => setLevel(e.target.value === "" ? "" : Math.min(VIRTUAL_CAP, Math.round(Number(e.target.value) * 10) / 10))}
        />
        <button type="button" className="btn btn--ghost btn--small" onClick={add}
          disabled={!selected || !target || target <= current || target === entry?.level || (!goals && generated.loading)}>
          {entry ? "Update goal" : "Add goal"}
        </button>
        {!!list.length && <button type="button" className="btn btn--ghost btn--small" data-help="next.clearGoals"
          onClick={() => { onChange([]); setLevel(undefined); }}>Clear goals</button>}
        {goals && <button type="button" className="btn btn--ghost btn--small" onClick={() => { onChange(undefined); setLevel(undefined); }}>
          Back to the generated set
        </button>}
      </div>
      <p className="planner-hint">
        {generated.error && !goals ? generated.error : combat
          ? "Each combat skill adds a gear search. A fight can advance several goals at once."
          : "Add combat skills to compare training fights. Clear the list to focus on just your own goals."}
        {(Number(target) > SKILL_CAP || list.some((g) => g.level > SKILL_CAP)) && " Above 99, virtual levels measure XP only."}
        {list.some((g) => g.skill === "slayer") && " Slayer uses current assignments only."}
      </p>
    </div>
  );
}

export function ReferenceSavings({ goals, duration }: { goals: WorldRefGoalResult[]; duration: (h?: number) => string }) {
  // Older saved results contain only the original levels and hours.
  if (!goals.some((g) => g.savedHours != null)) return null;
  const combat = goals.some((g) => g.combatXpPerHour != null);
  const gains = goals.filter((g) => (g.savedHours ?? 0) > 0).sort((a, b) => b.savedHours! - a.savedHours!);
  const hours = (h?: number) => h != null && h < 0 ? `−${duration(-h)}` : duration(h);
  return (
    <details className="next-reference" data-help="next.credit">
      <summary>
        Time saved by goal
        {gains.slice(0, 3).map((g) => <span key={g.skill}>{g.skillName} {duration(g.savedHours)}</span>)}
        {gains.length > 3 && <span>+{gains.length - 3} more</span>}
      </summary>
      <p className="planner-hint">
        {combat && "Combat XP counts up to each target at the starting XP rate. A single fight can save time on several goals. "}
        {goals.some((g) => g.combatXpPerHour == null) && "Skilling also counts changes to your training speed."}
      </p>
      <ExploreTable label="Time saved by goal">
        <thead>
          <tr>
            <th>Reference</th>
            {combat && <><th className="num">Combat XP</th><th className="num">Starting XP / h</th></>}
            <th className="num">Saves</th>
          </tr>
        </thead>
        <tbody>
          {goals.map((g) => (
            <ExploreRow key={g.skill} columns={combat ? 4 : 2} label={g.skillName}
              name={<><ItemIcon icon={g.skillIcon} name={g.skillName} size={22} />{g.skillName} {formatLevel(g.level)}</>}
              details={g.hoursNow != null && g.hoursNow > 0 && <span>Time to target before this plan · {duration(g.hoursNow)}</span>}>
              {combat && <>
                <td className="num">{g.creditedXp != null ? formatNumber(Math.round(g.creditedXp)) : "—"}</td>
                <td className="num">{g.combatXpPerHour ? formatNumber(Math.round(g.combatXpPerHour)) : "—"}</td>
              </>}
              <td className="num">{g.hoursNow === 0 ? "Reached" : g.hoursNow == null ? "Unavailable" : hours(g.savedHours)}</td>
            </ExploreRow>
          ))}
        </tbody>
      </ExploreTable>
    </details>
  );
}
