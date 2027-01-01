// SPDX-License-Identifier: MIT
import { useState } from "react";
import type { OptimizeCandidate, ClassicPlanGoal, TrainRequest, TrainSpot, TrainStatus } from "../api/types";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { useNavigation } from "../data/Navigation";
import { newGoalId } from "../data/planStore";
import { CandidateGear } from "../components/combat/CandidateGear";
import { JobProgress } from "../components/combat/JobProgress";
import { ItemIcon } from "../components/ItemIcon";
import { trainingFraction, type TrainingJob } from "../data/useTrainingJob";
import { formatNumber, formatLevel, VIRTUAL_CAP } from "../lib/format";

const TRAIN_SKILLS: [string, string][] = [
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Prayer", "Prayer"],
  ["MelvorBase:Slayer", "Slayer"],
];
const NAME = Object.fromEntries(TRAIN_SKILLS);
/** Skills an attack style must train (the others come with any style). */
const STANCE_SKILLS = new Set(["MelvorBase:Attack", "MelvorBase:Strength", "MelvorBase:Defence", "MelvorBase:Ranged", "MelvorBase:Magic"]);
/**
 * What each attack stance trains besides Hitpoints (game data AttackStance.ExperienceGain), for the "no style trains
 * these together" hint; the host checks it against the data too.
 */
const STANCE_GAINS: string[][] = [
  ["Attack"], ["Attack", "Strength"], ["Strength"], ["Defence"],
  ["Ranged"], ["Ranged", "Strength"], ["Ranged", "Defence"], ["Magic"], ["Magic", "Defence"],
].map((g) => g.map((x) => `MelvorBase:${x}`));

function k(v: number): string {
  return formatNumber(Math.round(v));
}

/**
 * Training tab: pick the skills to train (several: their XP/h summed, using only attack styles that train every
 * chosen combat skill; Slayer: only tasks a master you unlocked can give), then the best enemies, each with its
 * best loadout. Uses the Best loadout options for prayers, imbuement and pins.
 */
export function CombatTraining({
  job,
  levels,
  request,
  onUse,
}: {
  job: TrainingJob;
  levels?: Record<string, number>;
  /** The request's shared part (loadout, pins, toolbelt, prayer and imbuement modes) from the screen. */
  request: () => Omit<TrainRequest, "skills" | "scope" | "includeRare">;
  onUse: (spot: TrainSpot, c: OptimizeCandidate) => void;
}) {
  const { skills, setSkills, scope, setScope, includeRare, setIncludeRare, status, error, busy } = job;
  const toggle = (id: string) => setSkills((s) => (s.includes(id) ? s.filter((x) => x !== id) : [...s, id]));
  const styleSkills = skills.filter((s) => STANCE_SKILLS.has(s));
  const impossible = !STANCE_GAINS.some((g) => styleSkills.every((s) => g.includes(s)));

  const run = () => job.start({ ...request(), skills, scope, includeRare });

  return (
    <div className="csim-train">
      <section className="sim-section">
        <div className="csim-best-head">
          <h2 className="section-heading">Where to train</h2>
          <div className="csim-best-scope" data-help="train.scope">
            <label className="toggle">
              <input type="radio" checked={scope === "owned"} onChange={() => setScope("owned")} /> Items I have
            </label>
            <label className="toggle" title="Also items your levels let you get: a recipe you can make, a drop in an area or dungeon you can enter, the shop, a chest">
              <input type="radio" checked={scope === "reachable"} onChange={() => setScope("reachable")} /> If I farm a bit
            </label>
            {scope === "reachable" ? (
              <label className="toggle" title="Off: drops rarer than 1 in 1,000 only count when you own them">
                <input type="checkbox" checked={includeRare} onChange={(e) => setIncludeRare(e.target.checked)} /> include very rare items
              </label>
            ) : null}
          </div>
        </div>
        <div className="csim-train-skills" role="group" aria-label="Skills to train" data-help="train.skills">
          {TRAIN_SKILLS.map(([id, name]) => (
            <button
              key={id}
              type="button"
              aria-pressed={skills.includes(id)}
              className={skills.includes(id) ? "btn btn--small csim-train-skill csim-train-skill--on" : "btn btn--small btn--ghost csim-train-skill"}
              onClick={() => toggle(id)}
            >
              {name}
              {levels?.[id] !== undefined ? <span className="csim-train-level">{formatLevel(levels[id])}</span> : null}
            </button>
          ))}
        </div>
        <div className="csim-best-foot">
          <p className="sim-hint">
            {skills.length === 0
              ? "Pick one or more skills."
              : `Ranked by ${skills.map((s) => NAME[s]).join(" + ")} XP per hour${skills.length > 1 ? " (summed)" : ""}` +
                (styleSkills.length ? `, with attack styles that train ${styleSkills.map((s) => NAME[s]).join(" and ")}` : "") +
                (skills.includes("MelvorBase:Slayer") ? "; only enemies a Slayer master you unlocked can give, fought as that task (it never runs out)" : "") +
                (skills.includes("MelvorBase:Prayer") ? "; Prayer XP needs prayers on, so keep Prayers on “find the best”" : "") +
                ". Every unlocked enemy is valued by the formulas, the most promising ones simulated with their best loadout. " +
                "Prayers, imbuement, pins and the toolbelt follow the Best loadout options above."}
          </p>
          {busy ? (
            <button type="button" className="btn csim-find" onClick={job.cancel}>
              Cancel
            </button>
          ) : (
            <button type="button" className="btn btn--primary csim-find" data-help="train.find" disabled={skills.length === 0 || impossible} onClick={run}
              title={impossible ? "No attack style trains these together" : undefined}>
              Find training spots
            </button>
          )}
        </div>
        {impossible ? <p className="sim-hint sim-hint--warn">No attack style trains {styleSkills.map((s) => NAME[s]).join(" and ")} together.</p> : null}
        {status && !status.finished ? (
          <JobProgress fraction={trainingFraction(status)}>
            {status.phase === "screening"
              ? `Valuing enemies ${status.done}/${status.total}`
              : status.phase === "simulating"
                ? `Simulating the best ${status.done}/${status.total}`
                : "Starting…"}{" "}
            · {(status.elapsedMs / 1000).toFixed(0)} s
          </JobProgress>
        ) : null}
        {error ? <p className="sim-error">{error}</p> : null}
        {status?.error ? <p className={status.error === "Cancelled." ? "sim-hint" : "sim-error"}>{status.error}</p> : null}
      </section>

      <TrainingResults status={status} skills={skills} levels={levels} onUse={onUse} />
    </div>
  );
}

function TrainingResults({
  status,
  skills,
  levels,
  onUse,
}: {
  status?: TrainStatus;
  skills: string[];
  levels?: Record<string, number>;
  onUse: (spot: TrainSpot, c: OptimizeCandidate) => void;
}) {
  if (!status) return <p className="empty-inline">Pick the skills and press “Find training spots”.</p>;
  const shown = status.spots;
  return (
    <div className="csim-best-results">
      {status.finished ? (
        <p className="sim-hint">
          {status.considered} enemies considered ({status.skipped} skipped as too weak to beat the best), {formatNumber(status.screened)} loadouts
          screened, {status.simulated} simulated in {(status.elapsedMs / 1000).toFixed(1)} s. {status.notes.join(" ")}
        </p>
      ) : null}
      {status.finished && shown.length === 0 && !status.error ? <p className="empty-inline">Nothing found for these choices.</p> : null}
      <ol className="csim-candidates">
        {shown.map((s) => (
          <TrainingSpotRow key={s.enemy.id} spot={s} skills={status.skills ?? skills} levels={levels} onUse={onUse} />
        ))}
      </ol>
    </div>
  );
}

function TrainingSpotRow({
  spot,
  skills,
  levels,
  onUse,
}: {
  spot: TrainSpot;
  skills: string[];
  levels?: Record<string, number>;
  onUse: (spot: TrainSpot, c: OptimizeCandidate) => void;
}) {
  const lowest = Math.min(...skills.map((s) => levels?.[s] ?? 1));
  const { openTraining } = useNavigation();
  const target = Math.min(VIRTUAL_CAP, (Number.isFinite(lowest) ? lowest : 1) + 1);
  const planGoal = (): ClassicPlanGoal[] => [
    {
      id: newGoalId(),
      kind: "combat",
      skills,
      target,
      xpPerHour: spot.xpBySkill,
      spot: { ...spot, best: c },
      label: `${spot.enemy.name}${spot.area ? ` (${spot.area})` : ""}`,
    },
  ];
  const [alt, setAlt] = useState(false);
  const c = alt && spot.alternative ? spot.alternative : spot.best;
  const planHere = () => {
    const [skill, ...others] = skills.map((s) => s.split(":").pop()!.toLowerCase());
    openTraining({
      skill, trainWith: others.length ? others : undefined, targetLevel: target,
      trainAt: {
        enemy: spot.enemy.id, stance: c.stance.id, equipment: c.equipment, toolbelt: c.toolbelt,
        prayers: c.prayers.map((p) => p.id), spell: c.spell?.id, imbuement: c.imbuement?.id,
      },
      enemyName: spot.enemy.name, gear: c,
    });
  };
  const slayer = skills.includes("MelvorBase:Slayer");
  const others = Object.entries(spot.xpBySkill)
    .filter(([id, v]) => v > 0 && NAME[id])
    .sort((a, b) => Number(skills.includes(b[0])) - Number(skills.includes(a[0])) || b[1] - a[1]);
  return (
    <li className={c.deathsPerHour > 0 ? "csim-candidate csim-candidate--dies" : "csim-candidate"}>
      <div className="csim-candidate-head">
        <span className="csim-train-enemy">
          <ItemIcon icon={spot.enemy.icon} name={spot.enemy.name} size={28} />
          <strong>{spot.enemy.name}</strong>
          <span className="csim-stance">
            lvl {spot.combatLevel}
            {spot.area ? ` · ${spot.area}` : ""}
          </span>
        </span>
        {alt ? <span>{k(c.xpPerHour)} XP/h (all skills)</span> : <strong>{k(spot.xpPerHour)} XP/h</strong>}
        <span>{c.killsPerHour.toFixed(c.killsPerHour >= 100 ? 0 : 1)} kills/h</span>
        <span>{k(c.damageTakenPerHour)} HP lost/h</span>
        {c.deathsPerHour > 0 ? <span className="risk-text--deadly">dies {c.deathsPerHour.toFixed(2)}/h</span> : null}
        <span className="csim-stance">
          {c.stance.name}
          {c.spell ? ` · ${c.spell.name}` : ""}
        </span>
        {spot.alternative ? (
          <button type="button" className="btn btn--ghost btn--small" onClick={() => setAlt((a) => !a)} title="The runner-up loadout for this enemy">
            {alt ? "best loadout" : "runner-up"}
          </button>
        ) : null}
        <button type="button" className="btn btn--small" onClick={() => onUse(spot, c)} title="Wear this loadout and pick this enemy in the Simulation tab">
          Use this
        </button>
        {lowest < VIRTUAL_CAP && <button type="button" className="btn btn--small" data-help="train.nextSteps" onClick={planHere}>
          Plan this fight in v2
        </button>}
        {lowest < VIRTUAL_CAP && <AddToPlanButton title="A goal to train these skills here (change the target level in the Planner)" goals={planGoal} />}
      </div>
      <div className="csim-train-xp">
        {(alt ? [] : others).map(([id, v]) => (
          <span key={id} className={skills.includes(id) ? "chip chip--good" : "chip"}>
            {NAME[id]} {k(v)}/h
          </span>
        ))}
        {spot.masters.length ? (
          <span className={slayer ? "csim-train-masters" : "csim-train-masters csim-stance"} title="Slayer masters that can give this enemy as a task">
            {slayer ? "Task from" : "Slayer task from"}{" "}
            {spot.masters.map((m) => (
              <span key={m.id} className="csim-train-master">
                <ItemIcon icon={m.icon} name={m.name} size={18} /> {m.name}
              </span>
            ))}
          </span>
        ) : null}
      </div>
      <CandidateGear c={c} />
    </li>
  );
}
