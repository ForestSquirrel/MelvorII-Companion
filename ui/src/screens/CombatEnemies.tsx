// SPDX-License-Identifier: MIT
import { Fragment, useMemo, useState } from "react";
import { api } from "../api/client";
import type {
  CalcColumn,
  CombatEnemyRow,
  CombatResult,
  FoodList,
  FoodRow,
} from "../api/types";
import { EffectText } from "../components/EffectText";
import { JobProgress } from "../components/combat/JobProgress";
import { IconPicker } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { formatNumber } from "../lib/format";
import type { CombatResultState } from "../data/useCombatResult";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { UnfoundBang } from "../components/UnfoundLoot";
import { SlayerTaskMark } from "../components/combat/SlayerTaskMark";
import {
  foodSourcesKey,
  useFoodGroupToggles,
  useFoodSources,
} from "../data/foodSources";

const RISK_LABEL = {
  safe: "Safe",
  careful: "Careful",
  deadly: "Death risk",
} as const;

function fmt(v: number | null | undefined, col: CalcColumn): string {
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  switch (col.format) {
    case "seconds":
      return v >= 60_000
        ? `${(v / 60_000).toFixed(1)} min`
        : `${(v / 1000).toFixed(1)}s`;
    case "percent":
      return `${(v * 100).toFixed(v >= 0.995 || v === 0 ? 0 : 1)}%`;
    case "int":
      return formatNumber(Math.round(v));
    default:
      return v >= 100
        ? formatNumber(Math.round(v))
        : v >= 10
          ? v.toFixed(1)
          : v.toFixed(2);
  }
}

/** Smaller is better for these columns (sort ascending). */
const ASCENDING = new Set([
  "kill",
  "enemyHit",
  "maxhit",
  "taken",
  "food",
  "upkeep",
  "prayer",
  "deaths",
]);

/**
 * The "Food upkeep" column: time spent making the best food (most HP per hour of its chain, the Food tab) to replace the
 * HP eaten in one hour of each fight (food eaten per hour × what one item of the fight's food is worth). Null: no food
 * eaten, or none can be made.
 */
function withUpkeep(
  result: CombatResult,
  foods: FoodList | undefined,
): { columns: CalcColumn[]; rows: CombatEnemyRow[]; best?: FoodRow } {
  const eaten = result.survival?.food?.id;
  const hpOf = foods?.rows.find((f) => f.item.id === eaten)?.hp;
  const best = foods?.rows.reduce<FoodRow | undefined>(
    (b, f) => ((f.hpPerHour ?? 0) > (b?.hpPerHour ?? 0) ? f : b),
    undefined,
  );
  const i = result.columns.findIndex((c) => c.key === "food");
  if (!hpOf || !best?.hpPerHour || i < 0)
    return { columns: result.columns, rows: result.enemies };
  const column: CalcColumn = {
    key: "upkeep",
    label: "Food upkeep / h",
    format: "seconds",
    sortable: true,
    primary: false,
  };
  const perHour = best.hpPerHour;
  return {
    columns: [
      ...result.columns.slice(0, i + 1),
      column,
      ...result.columns.slice(i + 1),
    ],
    rows: result.enemies.map((r) => {
      const food = r.values.food;
      return {
        ...r,
        values: {
          ...r.values,
          upkeep: food == null ? null : ((food * hpOf) / perHour) * 3_600_000,
        },
      };
    }),
    best,
  };
}

/** Offence and defence stats, the player's combat effects and the gear's special effects. */
export function CombatStats({ result }: { result: CombatResult }) {
  return (
    <div className="combat-stats">
      <StatCard title="Offence" lines={result.offence} />
      <StatCard title="Defence" lines={result.defence} />
      <section className="loadout-section combat-effects">
        <h2 className="section-heading">Your combat effects</h2>
        {result.playerEffects.length === 0 ? (
          <p className="empty-inline">Nothing applies effects in combat.</p>
        ) : null}
        {result.playerEffects.map((e, i) => (
          <div className="combat-effect combat-effect--applier" key={i}>
            {e.icon ? (
              <ItemIcon icon={e.icon} name={e.text} size={20} />
            ) : (
              <span />
            )}
            <div>
              <div>
                <strong>
                  {(e.chance * 100).toFixed(e.chance < 0.1 ? 1 : 0)}%
                </strong>{" "}
                {e.when}: {e.onSelf ? "you gain " : ""}
                {e.text}
              </div>
              <div className="combat-effect-source">
                {e.sources.join(" · ")}
              </div>
            </div>
          </div>
        ))}
        {result.playerAttacks.length > 0 ? (
          <>
            <h3 className="skill-title">Your attacks</h3>
            <ul>
              {result.playerAttacks.map((a, i) => (
                <li key={i}>{a}</li>
              ))}
            </ul>
          </>
        ) : null}
      </section>
      <section className="loadout-section combat-effects">
        <h2 className="section-heading">Gear effects</h2>
        {result.effects.length === 0 ? (
          <p className="empty-inline">No special effects on this gear.</p>
        ) : null}
        {result.effects.map((g) => (
          <div className="combat-effect" key={g.item.id}>
            <ObjectRefChip objectRef={g.item} />
            <ul>
              {g.lines.map((l, i) => (
                <li key={i}>
                  <EffectText line={l} />
                </li>
              ))}
            </ul>
          </div>
        ))}
      </section>
    </div>
  );
}

/** The auto-eat survival banner and the fight against every enemy. */
export function CombatEnemies({ state }: { state: CombatResultState }) {
  const { result, error, loading } = state;
  const { version } = useGameData();
  // Same sources as the Food tab, so its top food is the one this column counts.
  const sources = useFoodSources();
  const groups = useFoodGroupToggles();
  const foods = useFetch(
    () => api.food({ sources, groups }),
    `food@${version}@${foodSourcesKey(sources, groups)}`,
  );
  const table = useMemo(
    () => (result ? withUpkeep(result, foods.value) : undefined),
    [result, foods.value],
  );
  const progress = (
    <JobProgress fraction={state.fraction}>
      {state.total
        ? `Fighting every enemy · ${state.done} of ${state.total}`
        : "Starting…"}
    </JobProgress>
  );
  if (!result)
    return error && !loading ? (
      <p className="empty-inline">{error}</p>
    ) : (
      progress
    );
  return (
    <div className="combat-enemies-tab">
      {loading ? progress : null}
      {error && !loading ? <p className="empty-inline">{error}</p> : null}
      <div
        className={
          loading
            ? "combat-enemies-body combat-panel--loading"
            : "combat-enemies-body"
        }
      >
        {result.survival ? (
          <div className="banner survival-banner">
            <span>
              <strong>{formatNumber(result.survival.maxHp)} HP</strong> ·
              auto-eat when HP ≤ {formatNumber(result.survival.autoEatHp - 1)} (
              {Math.round(result.survival.threshold * 100)}%)
              {result.survival.food ? (
                <>
                  {" "}
                  with <ObjectRefChip objectRef={result.survival.food} />
                </>
              ) : (
                <strong className="risk-text--deadly">
                  {" "}
                  · no food selected
                </strong>
              )}
            </span>
            <span className="survival-bands">
              Enemy max hit:{" "}
              <span className="risk risk--safe">
                Safe &lt;{" "}
                {formatNumber(Math.ceil(0.9 * result.survival.autoEatHp))}
              </span>
              <span className="risk risk--careful">
                Careful up to {formatNumber(result.survival.autoEatHp - 1)}
              </span>
              <span className="risk risk--deadly">
                Death risk ≥ {formatNumber(result.survival.autoEatHp)}
              </span>
            </span>
          </div>
        ) : null}
        <p className="sim-hint">
          {result.enemies.length} enemies computed in{" "}
          {Math.round(result.computeMs)} ms, each fight simulated tick by tick
          (300 kills or 10 h, unlimited food) with every combat effect, ward,
          armour breaking, reflect and special attacks. Toolbelt changes on the
          left don't apply here (it uses the save's toolbelt). Not modelled yet:{" "}
          {result.notModelled.join("; ")}.
        </p>
        {table?.best ? (
          <p className="sim-hint" data-help="combat.upkeep">
            Food upkeep: time spent making{" "}
            <ObjectRefChip objectRef={table.best.item} /> (the food with the
            most HP per hour of making it,{" "}
            {formatNumber(Math.round(table.best.hpPerHour ?? 0))} HP / h — see
            the Food tab) to replace what one hour of the fight eats.
          </p>
        ) : null}
        <EnemyTable
          columns={table?.columns ?? result.columns}
          rows={table?.rows ?? result.enemies}
        />
      </div>
    </div>
  );
}

function StatCard({
  title,
  lines,
}: {
  title: string;
  lines: CombatResult["offence"];
}) {
  return (
    <section className="loadout-section">
      <h2 className="section-heading">{title}</h2>
      <div className="stat-groups">
        {lines.map((l) => (
          <div className="stat-row" key={l.name} title={l.hint}>
            <span>{l.name}</span>
            <span className="stat-value">
              {l.value}
              {l.hint ? <span className="combat-hint"> · {l.hint}</span> : null}
            </span>
          </div>
        ))}
      </div>
    </section>
  );
}

function EnemyTable({
  columns,
  rows,
}: {
  columns: CalcColumn[];
  rows: CombatEnemyRow[];
}) {
  const [sortKey, setSortKey] = useState("xp");
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState<string>();
  const [grouped, setGrouped] = useState(true);
  const [unfoundOnly, setUnfoundOnly] = useState(false);
  const anyUnfound = rows.some((r) => (r.unfound?.length ?? 0) > 0);
  const { items } = useGameData();
  const [itemFilter, setItemFilter] = useState<string | undefined>();
  const itemOptions = useMemo(
    () => items.map((i) => ({ id: i.id, name: i.name, icon: i.icon })),
    [items],
  );
  const pickedItem = itemFilter
    ? items.find((i) => i.id === itemFilter)
    : undefined;
  const dropsOf = (r: CombatEnemyRow) =>
    itemFilter
      ? (r.drops.find((d) => d.item.id === itemFilter)?.perHour ?? 0)
      : 0;
  const primary = columns.find((c) => c.primary);

  const sorted = useMemo(() => {
    const q = query.trim().toLowerCase();
    const list = rows.filter(
      (r) =>
        (!q ||
          r.name.toLowerCase().includes(q) ||
          (r.area ?? "").toLowerCase().includes(q)) &&
        (!unfoundOnly || (r.unfound?.length ?? 0) > 0),
    );
    if (itemFilter)
      return [...list].sort(
        (a, b) => dropsOf(b) - dropsOf(a) || a.name.localeCompare(b.name),
      );
    const asc = ASCENDING.has(sortKey);
    const val = (r: CombatEnemyRow) =>
      sortKey === "level"
        ? r.combatLevel
        : (r.values[sortKey] ?? (asc ? Infinity : -Infinity));
    return [...list].sort(
      (a, b) =>
        (sortKey === "level" || asc ? 1 : -1) * (val(a) - val(b)) ||
        a.name.localeCompare(b.name),
    );
  }, [rows, query, sortKey, itemFilter, unfoundOnly]);

  const sections = useMemo(() => {
    if (!grouped) return [{ name: "", rows: sorted }];
    const map = new Map<string, CombatEnemyRow[]>();
    for (const r of sorted)
      map.set(r.area ?? "Elsewhere", [
        ...(map.get(r.area ?? "Elsewhere") ?? []),
        r,
      ]);
    const minLevel = (l: CombatEnemyRow[]) =>
      Math.min(...l.map((r) => r.combatLevel));
    return [...map.entries()]
      .map(([name, list]) => ({ name, rows: list }))
      .sort((a, b) => minLevel(a.rows) - minLevel(b.rows));
  }, [sorted, grouped]);

  const best = primary
    ? Math.max(
        ...rows
          .filter((r) => r.risk !== "deadly")
          .map((r) => r.values[primary.key] ?? 0),
        0,
      )
    : undefined;
  const colCount = columns.length + 3 + (itemFilter ? 1 : 0);
  return (
    <section className="combat-enemies">
      <div className="calc-controls">
        <input
          className="input bank-search"
          type="search"
          placeholder="Search enemy or area…"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
        />
        <div className="field field--inline">
          <span className="field-label">Item</span>
          <IconPicker
            value={itemFilter}
            options={itemOptions}
            noneLabel="Any item"
            placeholder="Sort by drops / h of…"
            onChange={setItemFilter}
          />
        </div>
        <label className="toggle">
          <input
            type="checkbox"
            checked={grouped}
            onChange={(e) => setGrouped(e.target.checked)}
          />
          Group by area
        </label>
        {anyUnfound || unfoundOnly ? (
          <label
            className="toggle"
            title="Only enemies that drop an item you have never found"
          >
            <input
              type="checkbox"
              checked={unfoundOnly}
              onChange={(e) => setUnfoundOnly(e.target.checked)}
            />
            Unfound loot only
          </label>
        ) : null}
      </div>
      <table className="calc-table">
        <thead>
          <tr>
            <th>Enemy</th>
            <th
              className={sortKey === "level" ? "sortable sorted" : "sortable"}
              onClick={() => setSortKey("level")}
            >
              Level
            </th>
            <th>HP</th>
            {columns.map((c) => (
              <th
                key={c.key}
                className={[
                  c.sortable ? "sortable" : "",
                  sortKey === c.key ? "sorted" : "",
                ].join(" ")}
                onClick={() => c.sortable && setSortKey(c.key)}
              >
                {c.label}
              </th>
            ))}
            {itemFilter ? (
              <th
                className="sorted"
                title={`Enemies sorted by how much ${pickedItem?.name ?? "this item"} they drop per hour`}
              >
                <ItemIcon
                  icon={pickedItem?.icon}
                  name={pickedItem?.name ?? "item"}
                  size={14}
                />{" "}
                Drops / h
              </th>
            ) : null}
          </tr>
        </thead>
        <tbody>
          {sections.map((sec) => (
            <Fragment key={sec.name || "all"}>
              {sec.name ? (
                <tr className="calc-section-row">
                  <td colSpan={colCount}>{sec.name}</td>
                </tr>
              ) : null}
              {sec.rows.map((r) => (
                <Fragment key={r.id}>
                  <tr
                    className={[
                      open === r.id ? "calc-row--open" : "",
                      primary &&
                      r.risk !== "deadly" &&
                      (r.values[primary.key] ?? 0) === best
                        ? "calc-row--best"
                        : "",
                    ].join(" ")}
                    onClick={() => setOpen(open === r.id ? undefined : r.id)}
                  >
                    <td>
                      <span className="calc-name">
                        <span className="calc-caret">
                          {open === r.id ? "▾" : "▸"}
                        </span>
                        <ItemIcon icon={r.icon} name={r.name} size={24} />
                        {r.name}
                        <UnfoundBang
                          name={r.name}
                          icon={r.icon}
                          drops={r.unfound}
                        />
                        <SlayerTaskMark tasks={r.slayerTasks} />
                      </span>
                    </td>
                    <td>{r.combatLevel}</td>
                    <td>{formatNumber(r.hp)}</td>
                    {columns.map((c) => (
                      <td key={c.key}>
                        {c.key === "maxhit" ? (
                          <span
                            className={
                              r.risk
                                ? `risk risk--${r.risk}`
                                : "risk risk--none"
                            }
                            title={
                              r.risk ? RISK_LABEL[r.risk] : "Can't hit you"
                            }
                          >
                            {fmt(r.values[c.key], c)}
                            {r.risk ? ` · ${RISK_LABEL[r.risk]}` : ""}
                          </span>
                        ) : c.primary ? (
                          <strong>{fmt(r.values[c.key], c)}</strong>
                        ) : (
                          fmt(r.values[c.key], c)
                        )}
                      </td>
                    ))}
                    {itemFilter ? (
                      <td className={dropsOf(r) > 0 ? "" : "calc-item--none"}>
                        {dropsOf(r) > 0
                          ? formatNumber(Math.round(dropsOf(r) * 100) / 100)
                          : "—"}
                      </td>
                    ) : null}
                  </tr>
                  {open === r.id ? (
                    <tr className="calc-breakdown-row">
                      <td colSpan={colCount}>
                        <div className="calc-detail">
                          <div className="rate-list">
                            <h4 className="skill-title">Enemy attacks</h4>
                            {r.enemyAttacks.map((a, i) => (
                              <div className="rate-row" key={i}>
                                {a}
                              </div>
                            ))}
                          </div>
                          {r.enemyEffects.length > 0 ? (
                            <div className="rate-list">
                              <h4 className="skill-title">Enemy passives</h4>
                              {r.enemyEffects.map((a, i) => (
                                <div className="rate-row" key={i}>
                                  {a}
                                </div>
                              ))}
                            </div>
                          ) : null}
                          {r.notes.length > 0 ? (
                            <div className="rate-list">
                              <h4 className="skill-title">
                                Effects in this fight
                              </h4>
                              {r.notes.map((a, i) => (
                                <div className="rate-row" key={i}>
                                  {a}
                                </div>
                              ))}
                            </div>
                          ) : null}
                          {r.used.length > 0 ? (
                            <div className="rate-list">
                              <h4 className="skill-title">Used per hour</h4>
                              {r.used.map((d, i) => (
                                <div
                                  className="rate-row"
                                  key={`${d.item.id}-${i}`}
                                >
                                  <ObjectRefChip objectRef={d.item} />
                                  <span className="rate-value">
                                    {d.perHour >= 10
                                      ? formatNumber(Math.round(d.perHour))
                                      : d.perHour.toFixed(2)}{" "}
                                    / h
                                  </span>
                                </div>
                              ))}
                            </div>
                          ) : null}
                          {r.unfound && r.unfound.length > 0 ? (
                            <div className="rate-list">
                              <h4 className="skill-title">Never found</h4>
                              {r.unfound.map((d) => (
                                <div className="rate-row" key={d.item.id}>
                                  <ObjectRefChip objectRef={d.item} />
                                  <span className="rate-when">
                                    {d.chance == null
                                      ? "every kill"
                                      : `${(d.chance * 100).toFixed(d.chance < 0.01 ? 3 : 1)}% per kill`}
                                  </span>
                                </div>
                              ))}
                            </div>
                          ) : null}
                          <div className="rate-list">
                            <h4 className="skill-title">Drops per hour</h4>
                            {r.drops.map((d, i) => (
                              <div
                                className="rate-row"
                                key={`${d.item.id}-${i}`}
                              >
                                <ObjectRefChip objectRef={d.item} />
                                <span className="rate-value">
                                  {d.perHour >= 10
                                    ? formatNumber(Math.round(d.perHour))
                                    : d.perHour.toFixed(2)}{" "}
                                  / h
                                </span>
                                <span className="rate-when">
                                  {d.chance < 1
                                    ? `${(d.chance * 100).toFixed(d.chance < 0.01 ? 3 : 1)}% per kill`
                                    : d.when}
                                </span>
                              </div>
                            ))}
                          </div>
                        </div>
                        <div className="breakdown">
                          {r.breakdown.map((b, i) => (
                            <div className="breakdown-stat" key={i}>
                              <div className="breakdown-head">
                                <strong>{b.name}</strong> ={" "}
                                {Math.round(b.value * 1000) / 1000}
                                <span className="breakdown-formula">
                                  {b.formula}
                                </span>
                              </div>
                              {b.parts
                                .filter((p) => p.entries.length > 0)
                                .map((p) => (
                                  <div className="breakdown-part" key={p.stat}>
                                    <span className="breakdown-part-name">
                                      {p.stat}
                                    </span>
                                    {p.entries.map((e, k) => (
                                      <span
                                        key={k}
                                        className={
                                          e.notCounted
                                            ? "breakdown-entry breakdown-entry--skipped"
                                            : "breakdown-entry"
                                        }
                                      >
                                        {e.value > 0 ? "+" : ""}
                                        {Math.abs(e.value) < 1
                                          ? `${Math.round(e.value * 1000) / 10}%`
                                          : e.value}{" "}
                                        {e.kind}: {e.source}
                                      </span>
                                    ))}
                                  </div>
                                ))}
                            </div>
                          ))}
                        </div>
                      </td>
                    </tr>
                  ) : null}
                </Fragment>
              ))}
            </Fragment>
          ))}
        </tbody>
      </table>
    </section>
  );
}
