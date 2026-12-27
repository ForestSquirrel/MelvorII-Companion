// SPDX-License-Identifier: MIT
import { useState } from "react";
import type { ObjectRef, OptimizeCandidate } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { Select } from "../components/Select";
import { setupChanges } from "../data/worldPlans";
import { activity, type PlannerRoute, type RoutePart } from "./plannerRoute";

interface Setup {
  gear: OptimizeCandidate;
  label: string;
  steps: string[];
  changes: string[];
}

function loadouts(route: PlannerRoute, parts: RoutePart[]) {
  const setups: Setup[] = [];
  for (const part of parts) {
    if (part.waiting) continue;
    const live = part.current && route.remaining ? route.track : undefined;
    const next = live?.combatFight ?? live?.guildFight ?? live?.combatLoot;
    const fights = part.rows.flatMap((step, index) => {
      const gear = (step.fight ?? step.loot)?.loadout;
      return gear ? [{ gear, name: step.work?.enemy?.name ?? activity(step), step: index + 1 }] : [];
    });
    // Some live tasks supply a current fight without a replayable route.
    if (!part.updated && next?.loadout) {
      fights.splice(0, fights.length, { gear: next.loadout, name: live?.next ?? part.title, step: 0 });
    }
    for (const { gear, step, name } of fights) {
      const previous = setups.at(-1);
      const changes = setupChanges(previous?.gear, gear);
      const label = (parts.length > 1 ? part.title + " · " : "") + name;
      const at = step ? String(step) : "Now";
      if (previous && !changes.length && previous.label === label) previous.steps.push(at);
      else setups.push({ gear, label, steps: [at], changes });
    }
  }
  return setups;
}

function steps(setup: Setup) {
  return setup.steps[0] === "Now" ? "Now" : (setup.steps.length === 1 ? "Step " : "Steps ") + setup.steps.join(", ");
}

function GearItem({ item, missing }: { item: ObjectRef; missing?: boolean }) {
  return <span className={"plan-gear-item" + (missing ? " is-missing" : "")}>
    <ItemIcon icon={item.icon} size={24} name={item.name} />
    <span>{item.name}{missing && " · to get"}</span>
  </span>;
}

/** Show the first fight even when the goal begins by gathering supplies. */
export function CombatLoadouts({ route, parts }: { route: PlannerRoute; parts: RoutePart[] }) {
  const [picked, setPicked] = useState<{ route: PlannerRoute; index: number }>();
  const setups = loadouts(route, parts);
  const index = picked?.route === route && setups[picked.index] ? picked.index : 0;
  const setup = setups[index];
  if (!setup) return null;
  const { gear } = setup;
  const items = (list: ObjectRef[]) => list.map((item, i) =>
    <GearItem key={item.id + i} item={item} missing={gear.notOwned.some(n => n.id === item.id)} />);
  return <section className="planner-card plan-gear" data-help="planner.combatGear">
    <div className="planner-card-head">
      <h3>Combat loadout <span>· {setup.label}</span></h3>
      {setups.length > 1 ? <Select aria-label="Fight loadout" value={String(index)} onChange={v => setPicked({ route, index: Number(v) })}
        data-help="planner.chooseFight">
        {setups.map((s, i) => <option key={i} value={String(i)}>{steps(s)} · {s.label}</option>)}
      </Select> : <span className="planner-hint">{steps(setup)}</span>}
    </div>
    <div className="plan-gear-row tactics">
      <strong>{gear.stance.name}</strong>
      {gear.spell && <GearItem item={gear.spell} />}
      {gear.prayers.length ? items(gear.prayers) : <span className="planner-hint">Prayers off</span>}
      {gear.imbuement && <GearItem item={gear.imbuement} />}
    </div>
    <div className="plan-gear-row">{gear.items.length ? items(gear.items) : "No equipment"}</div>
    {!!gear.toolbeltItems.length && <div className="plan-gear-row">
      <span className="planner-hint">Toolbelt</span>{items(gear.toolbeltItems)}
    </div>}
    {setup.changes.length > 0 && <div className="planner-hint">Change from previous fight · {setup.changes.join(", ")}</div>}
    {setups[index + 1]?.changes.length > 0 && <div className="planner-hint">
      {steps(setups[index + 1])} · Switch to {setups[index + 1].changes.join(", ")}
    </div>}
  </section>;
}
