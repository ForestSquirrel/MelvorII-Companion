import { Fragment, useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { CalcColumn, CalcRow, CalcSurvival, CalcTable, ItemRateInfo, StatBreakdownInfo } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import type { IconOption } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

/** A row to open (from the acquisition tree's "calc" links); seq makes repeated jumps re-trigger. */
export interface CalcTarget {
  skill: string;
  row: string;
  seq: number;
}

export function CalculatorsScreen({ hostConnected, target }: { hostConnected: boolean; target?: CalcTarget }) {
  const { version } = useGameData();
  const skills = useFetch(hostConnected ? api.calcSkills : null, `skills@${version}`);
  const [skill, setSkill] = useState(target?.skill ?? "woodcutting");
  useEffect(() => {
    if (target) setSkill(target.skill);
  }, [target]);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Calculators need the tool running</div>
          <div className="empty-state-text">They use your save's levels and modifiers.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen calc-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Calculators</h1>
          <p className="screen-subtitle">Rates per hour from the game's own formulas and your save's levels and modifiers.</p>
        </div>
      </header>
      <div className="tabs calc-tabs" role="tablist">
        {(skills.value ?? []).map((s) => (
          <button
            key={s.key}
            type="button"
            role="tab"
            aria-selected={skill === s.key}
            className={skill === s.key ? "tab tab--active" : "tab"}
            onClick={() => setSkill(s.key)}
          >
            <ItemIcon icon={s.icon} name={s.name} size={16} />
            {s.name}
            <span className="tab-count">{s.level}</span>
          </button>
        ))}
      </div>
      <SkillCalc key={skill} skill={skill} version={version} focusRow={target?.skill === skill ? target : undefined} />
    </div>
  );
}

function Coverage({ calc }: { calc: CalcTable }) {
  return (
    <div className="banner banner--info">
      <strong>
        {calc.name} level {calc.level}
      </strong>{" "}
      · {formatNumber(calc.modifierCount)} modifiers counted from {calc.read.join(", ")}.
      {calc.notYetRead.length > 0 ? ` Not read from the save yet: ${calc.notYetRead.join(", ")}.` : ""}
      {calc.notModelled.length > 0 ? ` Not modelled: ${calc.notModelled.join(", ")}.` : ""} Expand a row to see exactly what was counted.
      {calc.notes.length > 0 ? (
        <details className="banner-notes">
          <summary>
            {calc.notes.length} caveat{calc.notes.length === 1 ? "" : "s"}
          </summary>
          <ul>
            {calc.notes.map((n, i) => (
              <li key={i}>{n}</li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}

const RISK_LABEL = { safe: "Safe", careful: "Careful", deadly: "Death risk" } as const;

/** Hitpoints vs the auto-eat threshold, and the three max-hit bands. */
function SurvivalBanner({ s }: { s: CalcSurvival }) {
  const careful = Math.ceil(0.9 * s.autoEatHp);
  return (
    <div className="banner survival-banner">
      <span>
        <strong>{formatNumber(s.maxHp)} HP</strong> · auto-eat when HP ≤ {formatNumber(s.autoEatHp - 1)} ({Math.round(s.threshold * 100)}%)
        {s.food ? (
          <>
            {" "}
            with <ObjectRefChip objectRef={s.food} />
          </>
        ) : (
          <strong className="risk-text--deadly"> · no food to auto-eat (none selected, or none left in the bank), so any hit can kill</strong>
        )}
      </span>
      <span className="survival-bands">
        Max hit: <span className="risk risk--safe">Safe &lt; {formatNumber(careful)}</span>
        <span className="risk risk--careful">
          Careful {formatNumber(careful)}–{formatNumber(s.autoEatHp - 1)}
        </span>
        <span className="risk risk--deadly">Death risk ≥ {formatNumber(s.autoEatHp)}</span>
        <span className="survival-note">Only actions that can fail are rated; a hit lands only on a failure.</span>
      </span>
    </div>
  );
}

/** An item choice; a trailing "(N in bank)" in its name becomes the second line. */
function itemChoice(c: { id: string; name: string; icon?: string }): IconOption {
  const m = /^(.*) \(([\d,.\s]+) in bank\)$/.exec(c.name);
  return m
    ? { id: c.id, name: m[1], icon: c.icon, sub: `${m[2]} in bank`, dim: /^0$/.test(m[2].trim()) }
    : { id: c.id, name: c.name, icon: c.icon };
}

function formatValue(v: number | null | undefined, col: CalcColumn): string {
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  switch (col.format) {
    case "seconds":
      return `${(v / 1000).toFixed(2)}s`;
    case "percent":
      return `${(v * 100).toFixed(v >= 0.995 || v === 0 ? 0 : 1)}%`;
    case "int":
      return formatNumber(Math.round(v));
    case "hours":
      return v < 1 ? `${Math.round(v * 60)} min` : v < 48 ? `${v.toFixed(1)} h` : `${(v / 24).toFixed(1)} d`;
    default:
      return v >= 100 ? formatNumber(Math.round(v)) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
  }
}

function SkillCalc({ skill, version, focusRow }: { skill: string; version: string; focusRow?: CalcTarget }) {
  const [options, setOptions] = useState<Record<string, string | undefined>>({});
  const calc = useFetch(() => api.calc(skill, options), `${skill}@${version}@${JSON.stringify(options)}`);
  const [sortKey, setSortKey] = useState<string>("level");
  const [open, setOpen] = useState<string | undefined>();
  const [onlyUnlocked, setOnlyUnlocked] = useState(false);
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({});
  // "Show which action gives me the most of this item": an item filter sorts rows by its gives/h.
  const { items } = useGameData();
  const [itemFilter, setItemFilter] = useState<string | undefined>();
  const itemOptions = useMemo(() => items.map((i) => ({ id: i.id, name: i.name, icon: i.icon })), [items]);
  const pickedItem = itemFilter ? items.find((i) => i.id === itemFilter) : undefined;
  const bodyRef = useRef<HTMLDivElement>(null);
  const loaded = !!calc.value;
  // Jump from the tree: open the row and scroll to it once the table is there.
  useEffect(() => {
    if (!focusRow || !loaded) return;
    setOpen(focusRow.row);
    setCollapsed({});
    requestAnimationFrame(() =>
      bodyRef.current?.querySelector(`[data-row="${CSS.escape(focusRow.row)}"]`)?.scrollIntoView({ block: "center" }),
    );
  }, [focusRow, loaded]);

  const table = calc.value;
  const primary = table?.columns.find((c) => c.primary);
  const givesOf = (r: CalcRow) => (itemFilter ? r.items.find((x) => x.item.id === itemFilter)?.perHour ?? 0 : 0);
  const rows = useMemo(() => {
    const list = (table?.rows ?? []).filter((r) => !onlyUnlocked || r.unlocked);
    // An item filter sorts by that item's gives/h, descending (rows that don't give it go last).
    if (itemFilter) return [...list].sort((a, b) => givesOf(b) - givesOf(a) || a.name.localeCompare(b.name));
    const col = table?.columns.find((c) => c.key === sortKey);
    const key = (r: CalcRow) => (col ? -(r.values[col.key] ?? -Infinity) : r.levelRequired);
    // Ascending for "next node in" / hits (smaller is better), descending for rates.
    const asc = col?.key === "next" || col?.key === "hits";
    return [...list].sort((a, b) => (asc ? -1 : 1) * (key(a) - key(b)) || a.name.localeCompare(b.name));
  }, [table, sortKey, onlyUnlocked, itemFilter]);

  // Sections by area (in order of their lowest level requirement), rows keep the chosen sort inside.
  const sections = useMemo(() => {
    if (!table?.groupRows) return [{ name: "", rows }];
    const map = new Map<string, CalcRow[]>();
    for (const r of rows) {
      const g = r.group ?? "Other";
      map.set(g, [...(map.get(g) ?? []), r]);
    }
    const minLevel = (list: CalcRow[]) => Math.min(...list.map((r) => r.levelRequired));
    return [...map.entries()].map(([name, list]) => ({ name, rows: list })).sort((a, b) => minLevel(a.rows) - minLevel(b.rows));
  }, [table, rows]);

  if (!table) return <p className="empty-inline calc-body">{calc.error ?? "Calculating…"}</p>;
  const best = primary ? Math.max(...table.rows.filter((r) => r.unlocked).map((r) => r.values[primary.key] ?? 0), 0) : undefined;
  const colCount = table.columns.length + 3 + (itemFilter ? 1 : 0);

  return (
    <div className="calc-body" ref={bodyRef}>
      <Coverage calc={table} />
      {table.survival ? <SurvivalBanner s={table.survival} /> : null}
      <div className="calc-controls">
        {table.options.map((o) =>
          o.choices.length > 0 && o.choices.every((c) => c.type === "Item") ? (
            <div key={o.key} className="field field--inline">
              <span className="field-label">{o.label}</span>
              <IconPicker
                value={options[o.key]}
                options={o.choices.map(itemChoice)}
                noneLabel={o.noneLabel ?? "None"}
                onChange={(id) => setOptions((p) => ({ ...p, [o.key]: id }))}
              />
            </div>
          ) : (
          <label key={o.key} className="field field--inline">
            <span className="field-label">{o.label}</span>
            <select className="select" value={options[o.key] ?? ""} onChange={(e) => setOptions((p) => ({ ...p, [o.key]: e.target.value || undefined }))}>
              <option value="">{o.noneLabel ?? "None"}</option>
              {o.choices.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </select>
          </label>
          ),
        )}
        <div className="field field--inline">
          <span className="field-label">Item</span>
          <IconPicker
            value={itemFilter}
            options={itemOptions}
            noneLabel="Any item"
            placeholder="Sort by gives / h of…"
            onChange={setItemFilter}
          />
        </div>
        <label className="toggle">
          <input type="checkbox" checked={onlyUnlocked} onChange={(e) => setOnlyUnlocked(e.target.checked)} />
          Only what I can do
        </label>
      </div>
      <table className="calc-table">
        <thead>
          <tr>
            <th>Action</th>
            <th className={sortKey === "level" ? "sortable sorted" : "sortable"} onClick={() => setSortKey("level")}>
              Requires
            </th>
            {table.columns.map((c) => (
              <th
                key={c.key}
                className={[c.sortable ? "sortable" : "", sortKey === c.key ? "sorted" : ""].join(" ")}
                onClick={() => c.sortable && setSortKey(c.key)}
              >
                {c.label}
              </th>
            ))}
            {itemFilter ? (
              <th className="sorted" title={`Rows sorted by how much ${pickedItem?.name ?? "this item"} they give per hour`}>
                <ItemIcon icon={pickedItem?.icon} name={pickedItem?.name ?? "item"} size={14} /> Gives / h
              </th>
            ) : null}
            <th>Gives / h</th>
          </tr>
        </thead>
        <tbody>
          {sections.map((sec) => (
            <Fragment key={sec.name || "all"}>
              {sec.name ? (
                <tr className="calc-section-row" onClick={() => setCollapsed((c) => ({ ...c, [sec.name]: !c[sec.name] }))}>
                  <td colSpan={colCount}>
                    <span className="calc-caret">{collapsed[sec.name] ? "▸" : "▾"}</span> {sec.name}
                    <span className="calc-section-count">
                      {sec.rows.filter((r) => r.unlocked).length} / {sec.rows.length} available
                    </span>
                  </td>
                </tr>
              ) : null}
              {collapsed[sec.name]
                ? null
                : sec.rows.map((r) => (
                    <CalcRowView
                      key={r.id}
                      r={r}
                      table={table}
                      open={open === r.id}
                      best={!!primary && r.unlocked && (r.values[primary.key] ?? 0) === best}
                      colCount={colCount}
                      itemGives={itemFilter ? givesOf(r) : undefined}
                      onToggle={() => setOpen(open === r.id ? undefined : r.id)}
                    />
                  ))}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function CalcRowView(props: {
  r: CalcRow;
  table: CalcTable;
  open: boolean;
  best: boolean;
  colCount: number;
  /** Per-hour rate of the selected item filter (absent when no item is chosen). */
  itemGives?: number;
  onToggle: () => void;
}) {
  const { r, table, open, best, colCount, itemGives, onToggle } = props;
  return (
    <>
      <tr
        data-row={r.id}
        className={[
          r.unlocked ? "" : "calc-row--locked",
          open ? "calc-row--open" : "",
          best ? "calc-row--best" : "",
        ].join(" ")}
        onClick={onToggle}
      >
        <td>
          <span className="calc-name">
            <span className="calc-caret">{open ? "▾" : "▸"}</span>
            <ItemIcon icon={r.icon} name={r.name} size={22} />
            <span>
              {r.name}
              {(r.tags ?? []).map((t) => (
                <span key={t.id} className="calc-tag" title={t.name}>
                  <ItemIcon icon={t.icon} name={t.name} size={14} />
                </span>
              ))}
              {r.detail || (!table.groupRows && r.group) ? <span className="calc-group">{r.detail ?? r.group}</span> : null}
            </span>
          </span>
        </td>
        <td title={r.requirement}>{r.levelRequired > 0 ? `Lvl ${r.levelRequired}` : (r.requirement ?? "—")}</td>
        {table.columns.map((c) => (
          <td key={c.key}>
            {c.key === "maxhit" ? (
              <span className={r.risk ? `risk risk--${r.risk}` : "risk risk--none"} title={r.risk ? RISK_LABEL[r.risk] : "Never fails, so never hit"}>
                {formatValue(r.values[c.key], c)}
                {r.risk ? ` · ${RISK_LABEL[r.risk]}` : ""}
              </span>
            ) : c.primary ? (
              <strong>{formatValue(r.values[c.key], c)}</strong>
            ) : (
              formatValue(r.values[c.key], c)
            )}
          </td>
        ))}
        {itemGives !== undefined ? (
          <td className={itemGives > 0 ? "" : "calc-item--none"}>
            {itemGives > 0 ? formatNumber(Math.round(itemGives * 100) / 100) : "—"}
          </td>
        ) : null}
        <td>
          <Rates rates={r.items.slice(0, 4)} />
          {r.items.length > 4 ? <span className="calc-more">+{r.items.length - 4}</span> : null}
        </td>
      </tr>
      {open ? (
        <tr className="calc-breakdown-row">
          <td colSpan={colCount}>
            <div className="calc-detail">
              {r.requirement ? <p className="calc-req">Requires: {r.requirement}</p> : null}
              <RateList title="Gives per hour" rates={r.items} />
              {r.costs.length > 0 ? <RateList title="Spends per hour" rates={r.costs} /> : null}
            </div>
            <Breakdown stats={r.breakdown} />
          </td>
        </tr>
      ) : null}
    </>
  );
}

function rateText(x: ItemRateInfo): string {
  return x.perHour >= 10 ? formatNumber(Math.round(x.perHour)) : x.perHour.toFixed(2);
}

function Rates({ rates }: { rates: ItemRateInfo[] }) {
  return (
    <>
      {rates.map((x, i) => (
        <span key={`${x.item.id}-${i}`} className="calc-extra" title={`${x.item.name}: ${(x.chance * 100).toFixed(2)}% ${x.when}`}>
          <ItemIcon icon={x.item.icon} name={x.item.name} size={16} />
          {rateText(x)}
        </span>
      ))}
    </>
  );
}

function RateList({ title, rates }: { title: string; rates: ItemRateInfo[] }) {
  return (
    <div className="rate-list">
      <h4 className="skill-title">{title}</h4>
      {rates.map((x, i) => (
        <div className="rate-row" key={`${x.item.id}-${i}`}>
          <ObjectRefChip objectRef={x.item} />
          <span className="rate-value">{rateText(x)} / h</span>
          <span className="rate-when">
            {x.when}
            {x.chance < 1 ? ` · ${(x.chance * 100).toFixed(x.chance < 0.01 ? 3 : 1)}%` : ""}
          </span>
        </div>
      ))}
    </div>
  );
}

function fmt(v: number): string {
  return Math.abs(v) < 1 && v !== 0 ? `${(v * 100).toFixed(2).replace(/\.?0+$/, "")}%` : `${Math.round(v * 1000) / 1000}`;
}

/** Every stat: value, formula, and each modifier total with its sources. */
function Breakdown({ stats }: { stats: StatBreakdownInfo[] }) {
  return (
    <div className="breakdown">
      {stats.map((s) => (
        <div className="breakdown-stat" key={s.name}>
          <div className="breakdown-head">
            <strong>{s.name}</strong> = {Math.round(s.value * 1000) / 1000}
            <span className="breakdown-formula">{s.formula}</span>
          </div>
          {s.parts.map((p) => (
            <div className="breakdown-part" key={p.stat}>
              <span className="breakdown-part-name">
                {p.stat}: <strong>{p.total === 0 ? "0" : fmt(p.total)}</strong>
              </span>
              {p.entries.length === 0 ? <span className="breakdown-none">no modifiers</span> : null}
              {p.entries.map((e, i) => (
                <span key={i} className={e.notCounted ? "breakdown-entry breakdown-entry--skipped" : "breakdown-entry"} title={e.notCounted}>
                  {e.value > 0 ? "+" : ""}
                  {fmt(e.value)} {e.kind}: {e.source}
                  {e.notCounted ? " (not counted)" : ""}
                </span>
              ))}
            </div>
          ))}
        </div>
      ))}
    </div>
  );
}
