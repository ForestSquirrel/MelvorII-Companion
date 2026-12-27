// SPDX-License-Identifier: MIT
import type { CalcOption } from "../api/types";
import { IconPicker, itemChoice } from "./IconPicker";

/** A goal's Hunting calculator choices. Unset keys follow the calculator defaults. */
export function HuntingOptions({ options, value, onChange, disabled }: {
  options: CalcOption[];
  value?: Record<string, string>;
  onChange: (choice?: Record<string, string>) => void;
  disabled?: boolean;
}) {
  const change = (key: string, id?: string) => {
    const next = { ...value };
    if (id) next[key] = id;
    else delete next[key];
    onChange(Object.keys(next).length ? next : undefined);
  };
  return <>{options.map((o) => o.toggle ? (
    <label key={o.key} className="toggle" title={o.hint}>
      <input type="checkbox" checked={value?.[o.key] === "on"} disabled={disabled}
        onChange={(e) => change(o.key, e.target.checked ? "on" : undefined)} />
      {o.label}
    </label>
  ) : (
    <span key={o.key} className="planner-setup-pick">
      <span className="planner-hint">{o.label}</span>
      <IconPicker value={value?.[o.key]} options={o.choices.map(itemChoice)} noneLabel={o.noneLabel ?? "None"}
        disabled={disabled} portal onChange={(id) => change(o.key, id)} />
    </span>
  ))}</>;
}
