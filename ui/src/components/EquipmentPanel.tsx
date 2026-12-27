// SPDX-License-Identifier: MIT
import { formatNumber } from "../lib/format";
import type { EquipmentInfo, FoodInfo, Stat, ToolbeltInfo } from "../api/types";
import { EffectText } from "./EffectText";

function groupStats(stats: Stat[]): [string, Stat[]][] {
  const byCat = new Map<string, Stat[]>();
  for (const s of stats) {
    const list = byCat.get(s.category);
    if (list) list.push(s);
    else byCat.set(s.category, [s]);
  }
  return [...byCat.entries()];
}

/** Gear: slot, requirement, stats by category, effects and special attacks. */
export function EquipmentPanel({ equipment, title = "Equipment" }: { equipment: EquipmentInfo; title?: string }) {
  return (
    <section className="panel equip-panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">{title}</h2>
          <p className="panel-subtitle">
            {equipment.slotName}
            {equipment.occupiesSlots.length > 0 ? ` · also occupies ${equipment.occupiesSlots.join(", ")}` : ""}
            {equipment.ammoType ? ` · ammo: ${equipment.ammoType}` : ""}
            {equipment.requirement ? ` · requires ${equipment.requirement}` : ""}
          </p>
        </div>
      </header>
      <div className="panel-body equip-body">
        {equipment.effects.length > 0 || equipment.attacks.length > 0 ? (
          <div className="equip-effects">
            <h3 className="role-title">Special effects</h3>
            <ul className="effect-list">
              {equipment.effects.map((e, i) => (
                <li key={i}>
                  <EffectText line={e} />
                </li>
              ))}
              {equipment.attacks.map((a) => (
                <li key={a.id}>
                  <AttackText attack={a} />
                </li>
              ))}
            </ul>
          </div>
        ) : null}
        {equipment.stats.length > 0 ? (
          <div className="stat-groups">
            {groupStats(equipment.stats).map(([cat, stats]) => (
              <div className="stat-group" key={cat}>
                <h4 className="skill-title">{cat}</h4>
                {stats.map((s) => (
                  <div className="stat-row" key={s.id}>
                    <span>{s.name}</span>
                    <span className={s.value < 0 ? "stat-value stat-value--neg" : "stat-value"}>{s.text}</span>
                  </div>
                ))}
              </div>
            ))}
          </div>
        ) : (
          <p className="empty-inline">No stats.</p>
        )}
      </div>
    </section>
  );
}

/** Toolbelt item: slot, requirement, bonuses while equipped and when it gets used up. */
export function ToolbeltPanel({ toolbelt }: { toolbelt: ToolbeltInfo }) {
  return (
    <section className="panel equip-panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">Toolbelt</h2>
          <p className="panel-subtitle">
            {toolbelt.slotName}
            {toolbelt.stackable ? " · stackable" : ""}
            {toolbelt.requirement ? ` · requires ${toolbelt.requirement}` : ""}
          </p>
        </div>
      </header>
      <div className="panel-body equip-body">
        <div className="equip-effects">
          <h3 className="role-title">Special effects</h3>
          {toolbelt.effects.length > 0 ? (
            <ul className="effect-list">
              {toolbelt.effects.map((e, i) => (
                <li key={i}>
                  <EffectText line={e} />
                </li>
              ))}
            </ul>
          ) : (
            <p className="empty-inline">No bonuses.</p>
          )}
        </div>
        {toolbelt.usedUp.length > 0 ? (
          <div className="equip-effects">
            <h3 className="role-title">Used up</h3>
            <ul className="effect-list">
              {toolbelt.usedUp.map((u, i) => (
                <li key={i}>{u}</li>
              ))}
            </ul>
          </div>
        ) : null}
      </div>
    </section>
  );
}

export function FoodPanel({ food }: { food: FoodInfo }) {
  const boosted = food.healing != null && food.healing !== food.baseHealing;
  return (
    <section className="panel equip-panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">Food</h2>
          <p className="panel-subtitle">
            Heals {formatNumber(food.baseHealing)} HP
            {boosted ? ` · ${formatNumber(food.healing!)} HP per food in combat with your bonuses` : ""}
          </p>
        </div>
      </header>
      <div className="panel-body equip-body">
        <div className="equip-effects">
          <h3 className="role-title">Special effects{food.effectsIn ? ` (selected as ${food.effectsIn} food)` : ""}</h3>
          {food.effects.length > 0 ? (
            <ul className="effect-list">
              {food.effects.map((e, i) => (
                <li key={i}>
                  <EffectText line={e} />
                </li>
              ))}
            </ul>
          ) : (
            <p className="empty-inline">No special effects.</p>
          )}
        </div>
      </div>
    </section>
  );
}

/** "Slicing Cuts (20% of attacks): 2 hits × 60% damage; On hit: 30% chance to inflict [Bleed]…" */
export function AttackText({ attack }: { attack: import("../api/types").Attack }) {
  return (
    <>
      <strong>{attack.name}</strong>
      {attack.chance !== undefined ? ` (${Math.round(attack.chance * 100)}% of attacks)` : ""}:{" "}
      {attack.lines.map((l, i) => (
        <span key={i}>
          {i > 0 ? "; " : ""}
          <EffectText line={l} />
        </span>
      ))}
    </>
  );
}
