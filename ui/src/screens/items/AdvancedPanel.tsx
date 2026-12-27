// SPDX-License-Identifier: MIT
import type { ReactNode } from "react";
import { IconPicker, type IconOption } from "../../components/IconPicker";
import { ItemIcon } from "../../components/ItemIcon";
import type { StatInfo } from "../../api/types";
import { ANY_SKILL, type AdvancedFilter, type FacetOption, type FacetOptions, type RangeRow, type Tri } from "./advancedFilter";

interface AdvancedPanelProps {
  filter: AdvancedFilter;
  onChange: (f: AdvancedFilter) => void;
  options: FacetOptions;
  statInfo: StatInfo[];
}

type ListKey = "slots" | "weaponTypes" | "damageTypes" | "elements" | "tbCategories" | "tbSkills" | "effects";

/** The Items tab's advanced search: one row per group (equipment, toolbelt, requirements, effects, stats, food). */
export function AdvancedPanel({ filter: f, onChange, options: o, statInfo }: AdvancedPanelProps) {
  const toggle = (key: ListKey, id: string) =>
    onChange({ ...f, [key]: f[key].includes(id) ? f[key].filter((x) => x !== id) : [...f[key], id] });

  const chips = (key: ListKey, opts: FacetOption[]) =>
    opts.map((opt) => {
      const on = f[key].includes(opt.id);
      return (
        <button
          key={opt.id}
          type="button"
          className={on ? "tag-chip tag-chip--on" : "tag-chip"}
          aria-pressed={on}
          onClick={() => toggle(key, opt.id)}
          title={`${opt.count} items`}
        >
          {opt.icon ? <ItemIcon icon={opt.icon} name={opt.name} size={16} /> : null}
          {opt.name}
          <span className="tab-count">{opt.count}</span>
        </button>
      );
    });

  const skillOptions: IconOption[] = [
    { id: ANY_SKILL, name: "Any skill", sub: "Equip: highest · Make: easiest recipe" },
    ...o.reqSkills.map((s) => ({ id: s.id, name: s.name, icon: s.icon, sub: `${s.count} items` })),
  ];
  const categoryOf = new Map(statInfo.map((s) => [s.id, s.category]));
  const statOptions: IconOption[] = o.stats
    .map((s) => ({ id: s.id, name: s.name, sub: `${s.count} items`, group: categoryOf.get(s.id) ?? "Stats" }))
    .sort((a, b) => a.group.localeCompare(b.group) || a.name.localeCompare(b.name));
  const unitOf = new Map(statInfo.map((s) => [s.id, s.unit]));
  const modifierOptions: IconOption[] = o.modifiers
    .filter((m) => !f.modifiers.includes(m.id))
    .map((m) => ({ id: m.id, name: m.name, sub: `${m.count} items` }));

  return (
    <div className="adv-panel">
      <Group title="Equipment" data-help="items.adv.equipment">
        <SubRow label="Slot">{chips("slots", o.slots)}</SubRow>
        <SubRow label="Weapon">{chips("weaponTypes", o.weaponTypes)}</SubRow>
        <SubRow label="Hands">
          <Seg
            value={f.hands}
            options={[
              ["any", "Any"],
              ["1h", "One-handed"],
              ["2h", "Two-handed"],
            ]}
            onChange={(hands) => onChange({ ...f, hands })}
          />
        </SubRow>
        {o.damageTypes.length > 1 ? <SubRow label="Damage">{chips("damageTypes", o.damageTypes)}</SubRow> : null}
        {o.elements.length > 0 ? <SubRow label="Element">{chips("elements", o.elements)}</SubRow> : null}
      </Group>

      <Group title="Toolbelt" data-help="items.adv.toolbelt">
        <SubRow label="Skill">{chips("tbSkills", o.tbSkills)}</SubRow>
        <SubRow label="Slot">{chips("tbCategories", o.tbCategories)}</SubRow>
      </Group>

      <Group title="Requires" data-help="items.adv.requires">
        <RangeRows
          rows={f.requires}
          onChange={(requires) => onChange({ ...f, requires })}
          options={skillOptions}
          defaultKey={o.reqSkills[0]?.id ?? ANY_SKILL}
          placeholder="Skill"
          addLabel="+ Level requirement"
          withKind
        />
      </Group>

      <Group title="Effects" data-help="items.adv.effects">
        <SubRow label="Mode">
          <Seg
            value={f.effectMode}
            options={[
              ["applies", "Applies it"],
              ["any", "Any mention"],
            ]}
            onChange={(effectMode) => onChange({ ...f, effectMode })}
            title="Applies it: inflicts or grants the effect. Any mention: also items that only change it (e.g. Bleed avoidance)."
          />
          <Seg
            value={f.effectsMatch}
            options={[
              ["any", "Any selected"],
              ["all", "All selected"],
            ]}
            onChange={(effectsMatch) => onChange({ ...f, effectsMatch })}
          />
        </SubRow>
        <SubRow label="Effect">{chips("effects", o.effects)}</SubRow>
      </Group>

      <Group title="Stats" data-help="items.adv.stats">
        <RangeRows
          rows={f.stats}
          onChange={(stats) => onChange({ ...f, stats })}
          options={statOptions}
          defaultKey={statOptions[0]?.id ?? ""}
          placeholder="Stat"
          addLabel="+ Stat"
          unitOf={(key) => unitOf.get(key) ?? ""}
        />
      </Group>

      <Group title="Modifiers" data-help="items.adv.modifiers">
        <div className="adv-row-body">
          {f.modifiers.map((k) => (
            <button
              key={k}
              type="button"
              className="tag-chip tag-chip--on"
              title="Remove"
              onClick={() => onChange({ ...f, modifiers: f.modifiers.filter((x) => x !== k) })}
            >
              {o.modifiers.find((m) => m.id === k)?.name ?? k} ×
            </button>
          ))}
          <IconPicker
            value={undefined}
            options={modifierOptions}
            placeholder={f.modifiers.length > 0 ? "+ And modifier…" : "+ Modifier…"}
            onChange={(k) => k && onChange({ ...f, modifiers: [...f.modifiers, k] })}
          />
        </div>
      </Group>

      <Group title="Food" data-help="items.adv.food">
        <SubRow label="Heals">
          <NumberRange
            min={f.food.min}
            max={f.food.max}
            onChange={(min, max) => onChange({ ...f, food: { ...f.food, min, max } })}
          />
        </SubRow>
        <SubRow label="Bonus">
          <Seg<Tri>
            value={f.food.bonus}
            options={[
              ["any", "Any"],
              ["yes", "Has a bonus"],
              ["no", "No bonus"],
            ]}
            onChange={(bonus) => onChange({ ...f, food: { ...f.food, bonus } })}
          />
        </SubRow>
      </Group>
    </div>
  );
}

function Group({ title, "data-help": help, children }: { title: string; "data-help": string; children: ReactNode }) {
  return (
    <section className="adv-group" data-help={help}>
      <h3 className="adv-group-title">{title}</h3>
      <div className="adv-group-body">{children}</div>
    </section>
  );
}

function SubRow({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="adv-row">
      <span className="adv-row-label">{label}</span>
      <div className="adv-row-body">{children}</div>
    </div>
  );
}

function Seg<T extends string>({
  value,
  options,
  onChange,
  title,
}: {
  value: T;
  options: Array<[T, string]>;
  onChange: (v: T) => void;
  title?: string;
}) {
  return (
    <div className="seg" role="group" title={title}>
      {options.map(([id, label]) => (
        <button
          key={id}
          type="button"
          className={value === id ? "seg-btn seg-btn--active" : "seg-btn"}
          aria-pressed={value === id}
          onClick={() => onChange(id)}
        >
          {label}
        </button>
      ))}
    </div>
  );
}

const parse = (s: string) => (s.trim() === "" || Number.isNaN(Number(s)) ? undefined : Number(s));

function NumberRange({ min, max, onChange }: { min?: number; max?: number; onChange: (min?: number, max?: number) => void }) {
  return (
    <span className="adv-range">
      <input
        className="input sim-number"
        type="number"
        placeholder="min"
        value={min ?? ""}
        onChange={(e) => onChange(parse(e.target.value), max)}
      />
      <span className="adv-range-dash">–</span>
      <input
        className="input sim-number"
        type="number"
        placeholder="max"
        value={max ?? ""}
        onChange={(e) => onChange(min, parse(e.target.value))}
      />
    </span>
  );
}

function RangeRows({
  rows,
  onChange,
  options,
  defaultKey,
  placeholder,
  addLabel,
  withKind,
  unitOf,
}: {
  rows: RangeRow[];
  onChange: (rows: RangeRow[]) => void;
  options: IconOption[];
  defaultKey: string;
  placeholder: string;
  addLabel: string;
  /** Requirement rows: show the Equip / Make switch. */
  withKind?: boolean;
  /** Unit shown after the inputs (e.g. "s" for intervals). */
  unitOf?: (key: string) => string;
}) {
  const update = (i: number, row: RangeRow) => onChange(rows.map((r, j) => (j === i ? row : r)));
  return (
    <div className="adv-range-rows">
      {rows.map((row, i) => (
        <div className="adv-range-row" key={i}>
          <IconPicker
            value={row.key}
            options={options}
            placeholder={placeholder}
            onChange={(key) => key && update(i, { ...row, key })}
          />
          {withKind ? (
            <Seg
              value={row.kind ?? "equip"}
              options={[
                ["equip", "Equip"],
                ["make", "Make"],
              ]}
              onChange={(kind) => update(i, { ...row, kind })}
              title="Equip: level to equip or use it. Make: level of a recipe that makes it (any one recipe)."
            />
          ) : null}
          <NumberRange min={row.min} max={row.max} onChange={(min, max) => update(i, { ...row, min, max })} />
          {unitOf?.(row.key) ? <span className="adv-unit">{unitOf(row.key)}</span> : null}
          <button type="button" className="btn btn--ghost adv-remove" title="Remove" onClick={() => onChange(rows.filter((_, j) => j !== i))}>
            ×
          </button>
        </div>
      ))}
      <button type="button" className="btn btn--ghost adv-add" disabled={!defaultKey} onClick={() => onChange([...rows, { key: defaultKey }])}>
        {addLabel}
      </button>
    </div>
  );
}
