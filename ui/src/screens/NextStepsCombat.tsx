// SPDX-License-Identifier: MIT
import { useMemo } from "react";
import type { CombatChoice, CombatMeasure, EnemySummary, ObjectRef } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import { Select } from "../components/Select";
import { fightIds, type FightChoice } from "../data/worldPlans";

export function EnemyPicker({ enemies, stances, value, onChange, position }: {
  enemies: EnemySummary[]; stances: CombatChoice[]; value: FightChoice; onChange: (choice: FightChoice) => void; position?: 1 | 2 | "next";
}) {
  const { measure, count, minHit, style, stance } = value;
  const styles = [...new Set(stances.flatMap((s) => s.sub ? [s.sub] : []))];
  const options = useMemo(() => enemies.map((e) => ({
    id: e.id, name: e.name, icon: e.icon, sub: `Combat level ${e.combatLevel}`, group: e.areas[0] ?? "Elsewhere",
  })), [enemies]);
  const change = (patch: Partial<FightChoice>) => onChange({ ...value, ...patch });
  const selected = fightIds(value);
  const available = options.filter(o => !selected.includes(o.id));
  const choose = ([first, ...others]: string[]) => change({ enemy: first, enemies: others.length ? others : undefined });
  const label = (name: string) => position === "next" ? `Next ${name.toLowerCase()}` : position === 2 ? `Second ${name.toLowerCase()}` : name;

  return (
    <div className="next-enemy">
      <div className="next-chosen">
        <span className="field-label">{position === "next" ? "Next enemy" : position ? `Enemy ${position}` : "Enemy"}</span>
        {selected.length < 2 ? (
          <div data-help="next.enemy">
            <IconPicker value={selected[0]} options={options} placeholder={position === "next" ? "Pick next enemy" : "Pick an enemy"} onChange={id => choose(id ? [id] : [])} />
          </div>
        ) : selected.map(id => {
          const name = options.find(o => o.id === id)?.name ?? id;
          return (
            <button type="button" className="btn btn--ghost btn--small" key={id} data-help="next.removeEnemy"
              aria-label={`Remove ${name} from ${position === "next" ? "next goal" : "goal " + (position ?? 1)}`}
              onClick={() => choose(selected.filter(e => e !== id))}>
              {name} ×
            </button>
          );
        })}
        {!!selected.length && (
          <div data-help="next.eligibleEnemies">
            <IconPicker options={available} disabled={!available.length} placeholder="Add another enemy"
              onChange={id => { if (id) choose([...selected, id]); }} portal />
          </div>
        )}
      </div>
      <label className="field field--inline" data-help="next.measure">
        <span className="field-label">Goal</span>
        <Select aria-label={label("Combat goal")} value={measure} onChange={(v) => change({ measure: v as CombatMeasure })}>
          <option value="kills">Kills</option>
          <option value="damage">HP damage</option>
          <option value="hits">Hits of at least…</option>
          <option value="evades">Evades</option>
        </Select>
      </label>
      {measure === "hits" && (
        <label className="field field--inline" data-help="next.minHit">
          <span className="field-label">Min HP per hit</span>
          <input className="input next-num" type="number" min={1} aria-label={label("Min HP per hit")} value={minHit || ""}
            onChange={(e) => change({ minHit: Number(e.target.value) })} />
        </label>
      )}
      <label className="field field--inline" data-help="next.kills">
        <span className="field-label">Target</span>
        <input className="input next-target-count" type="number" min={1} aria-label={label("Target")} value={count || ""}
          onChange={(e) => change({ count: Number(e.target.value) })} />
      </label>
      <label className="field field--inline" data-help="next.style">
        <span className="field-label">Style</span>
        <Select aria-label={label("Combat style")} value={style ?? ""} onChange={(v) =>
          change({ style: String(v) || undefined, stance: v && !stances.some((s) => s.item.id === stance && s.sub === v) ? undefined : stance })}>
          <option value="">Any style</option>
          {styles.map((id) => <option key={id} value={id}>{id.split(":").pop()}</option>)}
        </Select>
      </label>
      <label className="field field--inline" data-help="next.stance">
        <span className="field-label">Stance</span>
        <Select aria-label={label("Attack stance")} value={stance ?? ""} onChange={(v) => change({ stance: String(v) || undefined })}>
          <option value="">Any stance</option>
          {stances.filter((s) => !style || s.sub === style).map((s) => <option key={s.item.id} value={s.item.id}>{s.item.name}</option>)}
        </Select>
      </label>
    </div>
  );
}

export function DropInputs({ drops, item, onItem, quantity, onQuantity, next }: {
  drops: ObjectRef[]; item?: string; onItem: (id?: string) => void; quantity: number; onQuantity: (n: number) => void; next?: boolean;
}) {
  return (
    <>
      <div className="field field--inline" data-help="next.item">
        <span className="field-label">{next ? "Next drop" : "Drop"}</span>
        <IconPicker portal value={item} placeholder={next ? "Pick next drop" : "Pick a drop"} options={drops} onChange={onItem} />
      </div>
      <label className="field field--inline" data-help="next.quantity">
        <span className="field-label">Quantity</span>
        <input className="input next-target-count" type="number" min={1} max={2147483647}
          aria-label={next ? "Next drop quantity" : "Drop quantity"} value={quantity || ""}
          onChange={(e) => onQuantity(Number(e.target.value))} />
      </label>
    </>
  );
}
