// SPDX-License-Identifier: MIT
import { useMemo } from "react";
import { actionIcon } from "../api/icons";
import type { CalcRow, CalcSkill, WorldGoalSkill } from "../api/types";
import { IconPicker, type IconOption } from "../components/IconPicker";
import { formatLevel } from "../lib/format";

export function SkillPicker({ skills, value, onChange, label = "Skill" }: {
  skills: (CalcSkill | WorldGoalSkill)[];
  value?: string;
  onChange: (skill: string) => void;
  label?: string;
}) {
  const options = skills.map(s => ({
    id: s.key, name: s.name, icon: s.icon,
    sub: "Level " + formatLevel(("virtualLevel" in s ? s.virtualLevel : undefined) ?? s.level)
      + ("combat" in s && s.combat ? " · combat" : ""),
  }));
  return <IconPicker portal searchable value={value} options={options} label={label} placeholder="Skill…"
    onChange={id => { if (id && id !== value) onChange(id); }} />;
}

export function ActionPicker({ rows, value, fallback, loading, onPick, placeholder = "Choose an action" }: {
  rows: CalcRow[]; value?: string; fallback?: string; loading: boolean; onPick: (row: CalcRow) => void; placeholder?: string;
}) {
  const options = useMemo(() => {
    // Keep the calculator's order within each category. A category may recur throughout the source rows.
    const groups = new Map<string, IconOption[]>();
    for (const r of rows) {
      const key = r.group ?? "";
      const list = groups.get(key) ?? [];
      list.push({
        id: r.id, name: r.name, icon: actionIcon(r.icon, r.items), group: r.group, dim: !r.unlocked,
        sub: ["Level " + r.levelRequired, !r.unlocked && "Locked", r.detail].filter(Boolean).join(" · "),
        title: r.unlocked ? undefined : r.requirement,
      });
      groups.set(key, list);
    }
    return [...groups.values()].flat();
  }, [rows]);
  return <IconPicker portal searchable label="Action" options={options} value={value} disabled={loading || !options.length}
    placeholder={fallback ?? (loading ? "Loading…" : options.length ? placeholder : "No actions available")}
    onChange={id => {
      const row = rows.find(r => r.id === id);
      if (row) onPick(row);
    }} />;
}

export function techniqueChoices(rows: CalcRow[]) {
  const choices = new Map<string, IconOption & { level: number; cap: number }>();
  for (const row of rows) for (const p of row.progress ?? []) {
    if (p.target.type === "AgilityTechnique") choices.set(p.target.id, {
      id: p.target.id, name: p.target.name, icon: p.target.icon, level: p.level, cap: p.cap,
      sub: p.level + " / " + p.cap,
    });
  }
  return [...choices.values()].sort((a, b) => a.name.localeCompare(b.name));
}
