// SPDX-License-Identifier: MIT
import type { CombatChoice, CombatSetup } from "../../api/types";
import { IconPicker } from "../IconPicker";
import type { IconOption } from "../IconPicker";
import { getCombatLoadout, setCombatLoadout, useCombatLoadout } from "../../data/combatLoadout";
import type { CombatLoadoutState } from "../../data/combatLoadout";
import { PinButton, pinnableClass } from "./PinButton";
import type { PinProps } from "./PinButton";
import { Select } from "../Select";

const choice = (c: CombatChoice): IconOption => ({ id: c.item.id, name: c.item.name, icon: c.item.icon, sub: c.sub });

/** Stance, spell, imbuement, prayers and food, kept in the shared combat loadout. */
export function FightSetup({ setup: s, hideFood = false, pins }: { setup: CombatSetup; hideFood?: boolean; pins?: PinProps }) {
  const label = (text: string, key: string) => (
    <span className="field-label">
      {text}
      {pins ? <PinButton pins={pins} pinKey={key} label={text} /> : null}
    </span>
  );
  const slayerTask = useCombatLoadout().setup.slayerTask === true;
  const set = (patch: Partial<CombatLoadoutState["setup"]>) => setCombatLoadout({ setup: { ...getCombatLoadout().setup, ...patch } });
  const prayers = [...s.prayers];
  const setPrayer = (i: number, id?: string) => {
    const next = [...prayers];
    if (id) next[i] = id;
    else next.splice(i, 1);
    set({ prayers: next.filter(Boolean) });
  };
  return (
    <section className="loadout-section combat-setup">
      <h2 className="section-heading" data-help="csim.setup">Fighting setup</h2>
      <div className="combat-setup-grid">
        <label className="field">
          <span className="field-label">Stance</span>
          <Select className="select" value={s.stance ?? ""} onChange={(v) => set({ stance: v })}>
            {s.stances.map((st) => (
              <option key={st.id} value={st.id}>
                {st.name}
              </option>
            ))}
          </Select>
        </label>
        <div className={["field", pinnableClass(pins, "spell")].filter(Boolean).join(" ")}>
          {label("Spell (magic weapons)", "spell")}
          <IconPicker value={s.spell} options={s.spells.map(choice)} noneLabel="No spell" onChange={(id) => set({ spell: id })} />
        </div>
        <div className={["field", pinnableClass(pins, "imb")].filter(Boolean).join(" ")}>
          {label("Imbuement (magic stances)", "imb")}
          <IconPicker value={s.imbuement} options={s.imbuements.map(choice)} noneLabel="No imbuement" onChange={(id) => set({ imbuement: id ?? "none" })} />
        </div>
        {Array.from({ length: s.prayerSlots }, (_, i) => (
          <div className={["field", pinnableClass(pins, `pr:${i}`)].filter(Boolean).join(" ")} key={i}>
            {label(`Prayer ${i + 1}`, `pr:${i}`)}
            <IconPicker value={prayers[i]} options={s.prayerChoices.map(choice)} noneLabel="No prayer" onChange={(id) => setPrayer(i, id)} />
          </div>
        ))}
        {hideFood ? null : (
          <div className="field">
            <span className="field-label">Food</span>
            <IconPicker value={s.food} options={s.foods.map(choice)} noneLabel="No food" onChange={(id) => set({ food: id ?? "none" })} />
          </div>
        )}
        <label
          className="toggle combat-slayer-toggle"
          title={'Count every enemy as a Slayer task, so "on a Slayer task" bonuses always apply. Off: they apply only to your current tasks in the save.'}
        >
          <input type="checkbox" checked={slayerTask} onChange={(e) => set({ slayerTask: e.target.checked || undefined })} />
          Slayer task
        </label>
      </div>
    </section>
  );
}
