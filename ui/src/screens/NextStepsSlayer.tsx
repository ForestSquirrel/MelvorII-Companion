// SPDX-License-Identifier: MIT
import { iconUrl } from "../api/icons";
import type { SlayerMeasure, WorldAssignment, WorldAssignments, WorldSlayerPlan, WorldSlayerStatus, WorldStretch } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import { Select } from "../components/Select";
import { formatNumber, formatLevel, SKILL_CAP, VIRTUAL_CAP } from "../lib/format";

type AssignmentProps = { assignment: WorldAssignment; level: number; coins: number };

export function AssignmentProgress({ assignment: a, level, coins }: AssignmentProps) {
  return (
    <div className="next-assignment">
      {a.enemy?.icon && <img src={iconUrl(a.enemy.icon)} alt="" />}
      <div>
        <div className="next-assignment-title">
          <strong>{a.enemy?.name ?? "No active assignment"}</strong>
          {a.enemy && <>
            <span>{a.progress} / {a.length}{a.extended && " · extended"}</span>
            <strong>{formatNumber(a.length - a.progress)} left</strong>
          </>}
        </div>
        {a.enemy && <progress aria-label="Assignment progress" value={a.progress} max={a.length} />}
        {!!a.shared.length && <div>Each kill also counts for {a.shared.map((m) => m.name).join(", ")}.</div>}
      </div>
      <div className="next-assignment-account">
        <strong>{formatNumber(coins)} Slayer coins</strong>
        <div>Slayer {formatLevel(level)} · Auto Slayer {a.autoSlayer ? "on" : "off"}</div>
      </div>
    </div>
  );
}

export function MasterPicker({ data, assignment, onMaster }: {
  data?: WorldAssignments; assignment?: WorldAssignment; onMaster: (master?: string) => void;
}) {
  const options = (data?.assignments ?? []).map((a) => ({
    ...a.master, icon: a.master.icon ?? a.enemy?.icon, dim: a.locked,
    sub: `${a.enemy?.name} · ${a.length - a.progress} left${a.locked ? " · Locked" : ""}`,
  }));
  return (
    <div className="field field--inline next-guild-task" data-help="next.slayerMaster">
      <span className="field-label">Master</span>
      <IconPicker value={assignment?.master.id} options={options} onChange={onMaster} disabled={!options.length}
        placeholder={data ? "Pick a Slayer master" : "Reading assignments…"} />
    </div>
  );
}

export function SlayerInputs({ data, assignment, measure, count, onMaster, onMeasure, onCount, error }: {
  data?: WorldAssignments;
  assignment?: WorldAssignment;
  measure: SlayerMeasure;
  count: number | "";
  onMaster: (master?: string) => void;
  onMeasure: (measure: SlayerMeasure) => void;
  onCount: (count: number | "") => void;
  error?: string;
}) {
  const label = measure === "tasks" ? "Assignments" : measure === "level" ? "Target level" : "Coin balance";
  return (
    <div className="next-slayer">
      <MasterPicker data={data} assignment={assignment} onMaster={onMaster} />
      <label className="field field--inline" data-help="next.slayerGoal">
        <span className="field-label">Goal</span>
        <Select aria-label="Slayer goal" value={measure} onChange={(v) => onMeasure(v as SlayerMeasure)}>
          <option value="tasks">Finish assignments</option>
          <option value="coins">Reach coin balance</option>
          <option value="level">Reach Slayer level</option>
        </Select>
      </label>
      <label className="field field--inline" data-help="next.slayerTarget">
        <span className="field-label">{label}</span>
        <input aria-label={label} className={measure === "coins" ? "input next-target-count" : "input next-num"} type="number" min={1}
          max={measure === "level" ? VIRTUAL_CAP : 2147483647} value={count} step={1}
          onChange={(e) => onCount(e.target.value === "" ? "" : Number(e.target.value))} />
      </label>
      {data && assignment && <AssignmentProgress assignment={assignment} level={data.level} coins={data.coins} />}
      <div className="planner-hint" aria-live="polite">
        {error ?? (!data ? "Reading the current save…" : !data.assignments.length ? "No active Slayer assignments on this save."
          : !assignment ? "Choose a master with an active assignment." : assignment.locked ? "This enemy is locked. Choose another assignment."
          : measure === "tasks" ? "The current assignment counts as the first. Later assignments come from this master’s draw list."
          : measure === "coins" ? "The target is the balance in your wallet. Spending coins increases what’s left to earn."
          : Number(count) > SKILL_CAP ? "This virtual Slayer level measures XP. Assignment access and stats stop changing at level 99."
          : "Keep completing this master’s assignments until you reach the target level.")}
      </div>
    </div>
  );
}

export function slayerTitle(s: WorldSlayerStatus) {
  if (s.measure === "xp") return `${s.assignment.master.name} · ${formatNumber(s.target)} more Slayer XP`;
  const current = s.measure === "level" ? s.level : s.measure === "coins" ? s.coins : s.assignment.completed;
  const unit = s.measure === "level" ? s.target > SKILL_CAP ? "Virtual Slayer level" : "Slayer level" : s.measure === "coins" ? "Slayer coins" : "completed assignments";
  return `${s.assignment.master.name} · ${unit} ${formatNumber(current)} / ${formatNumber(s.target)}`;
}

export function SlayerRates({ step }: { step: WorldStretch }) {
  const hours = step.to - step.from;
  const rate = (n: number) => step.fight && hours > 0 ? formatNumber(Math.round(n / hours)) : "—";
  const xp = step.fight?.xp.find((p) => p.skill.id === "MelvorBase:Slayer");
  return <>
    <td className="num">{rate(xp?.xp ?? 0)}</td>
    <td className="num">{rate(step.fight?.slayer?.coins ?? 0)}</td>
  </>;
}

export function SlayerOutlook({ plan, duration }: { plan: WorldSlayerPlan; duration: (hours?: number) => string }) {
  const { assignment: a } = plan.status;
  const possible = plan.samples > 1;
  const locked = a.draws.reduce((p, draw) => draw.locked ? p + draw.chance : p, 0);
  const total = plan.supplies.map((p) => `${p.quantity < 0.01 ? "<0.01" : p.quantity.toLocaleString(undefined, { maximumFractionDigits: 2 })} × ${p.item.name}`);
  return (
    <div className="next-slayer-outlook">
      {plan.kills > 0 && (
        <div className="next-slayer-gains">
          <strong>{plan.samples === 0 ? "Partial route" : possible ? "Example route" : "Expected rewards"}</strong>
          <span>{formatNumber(Math.round(plan.kills))} {Math.round(plan.kills) === 1 ? "kill" : "kills"}</span>
          <span>+{formatNumber(plan.coinsGained)} Slayer coins</span>
          <span>+{formatNumber(Math.round(plan.xpGained))} Slayer XP</span>
        </div>
      )}
      {!!total.length && <p className="planner-hint">Supplies used · {total.join(", ")}</p>}
      {possible && locked > 0 && (
        <p className="next-out" data-help="next.slayerDraws">
          {a.master.name} has a {Number((locked * 100).toFixed(2))}% chance to assign a locked enemy on the next draw.
          Check assignment odds below for the affected enemies.
        </p>
      )}
      {a.draws.length > 0 && (
        <details className="next-draws" data-help="next.slayerDraws">
          <summary>Next assignment odds · {a.draws.length} {a.draws.length === 1 ? "enemy" : "enemies"}
            {plan.minLength != null && ` · ${plan.minLength}–${plan.maxLength} required`}</summary>
          <ul>{a.draws.map(({ enemy, chance, locked }) => (
            <li key={enemy.id}>
              {enemy.icon && <img className="planner-step-icon" src={iconUrl(enemy.icon)} alt="" />}
              {enemy.name}{locked && <span className="next-out">Locked</span>}
              <strong>{Number((chance * 100).toFixed(2))}%</strong>
            </li>
          ))}</ul>
          {!!a.blocked.length && <p className="planner-hint">Blocked by you · {a.blocked.map((e) => e.name).join(", ")}</p>}
        </details>
      )}
      {plan.firstDrawHours != null && (
        <p>After about {duration(plan.firstDrawHours)}, {a.draws.length === 0 ? "this master has no enemies left to assign."
          : plan.autoSelected ? "Auto Slayer selects the new enemy. Check access and gear after the draw."
          : a.autoSlayer ? "check the new assignment. Auto Slayer needs the current fight to be in the master’s matching area."
          : "check the new assignment and select the next enemy manually."}</p>
      )}
      {possible && <p className="planner-hint">Each sample rolls the next enemy, task length and any double progress. Locked enemies and supply shortages can stop a route. Fights use average rates.</p>}
    </div>
  );
}
