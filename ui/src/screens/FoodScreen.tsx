// SPDX-License-Identifier: MIT
import { Fragment, useMemo, useState } from "react";
import { api } from "../api/client";
import type { FoodRow, FoodSource } from "../api/types";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import {
  FASTEST,
  foodSourcesKey,
  resetFoodSources,
  setFoodGroupToggle,
  setFoodSource,
  TOGGLE_GROUPS,
  useFoodGroupToggles,
  useFoodSources,
  type FoodGroupMode,
} from "../data/foodSources";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { Select } from "../components/Select";

const TOP_CHOICES = [5, 10, 20, 0] as const; // 0 = all

/** Shown in turn while the food list is first computed. */
const FOOD_FLAVOUR = [
  "Weighing every fish against the clock...",
  "Timing the chef with a very small hourglass...",
  "Counting how many shrimp fit in one sushi...",
  "Asking the fish politely to bite faster...",
  "Scraping burnt bits off the numbers...",
] as const;

/** Time per food: seconds under a minute, else minutes. */
export function formatFoodTime(hours: number): string {
  const s = hours * 3600;
  return s >= 60 ? `${(s / 60).toFixed(1)} min` : `${s.toFixed(1)} s`;
}

/** A step's quantity per food, rounded for its chip: whole from 10, two decimals from 1, else two significant digits. */
function quantity(q: number): number {
  if (q >= 10) return Math.round(q);
  return q >= 1 ? Number(q.toFixed(2)) : Number(q.toPrecision(2));
}

type Mode = "chain" | "bank" | "sources";
type BankSort = "total" | "make" | "rate";
/** From bank's ingredients: every way on the list, or crafting only (nothing planted, grown or ranched). */
type BankWays = "all" | "craft";

/** Batch time: minutes under an hour, else hours. */
function formatBatchTime(hours: number): string {
  return hours >= 1
    ? `${hours.toFixed(1)} h`
    : `${Math.max(hours * 60, 0.1).toFixed(1)} min`;
}

export function FoodScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const sources = useFoodSources(hostConnected);
  const groups = useFoodGroupToggles();
  const food = useFetch(
    hostConnected ? () => api.food({ sources, groups }) : null,
    `food@${version}@${foodSourcesKey(sources, groups)}`,
  );
  const [mode, setMode] = useState<Mode>("chain");
  const [count, setCount] = useState<number>(10);
  const [unmakeable, setUnmakeable] = useState(false);
  const [bankSort, setBankSort] = useState<BankSort>("total");
  const [bankWays, setBankWays] = useState<BankWays>("all");

  const made = useMemo(
    () =>
      (food.value?.rows ?? [])
        .filter((r) => r.unitHours !== undefined)
        .sort(
          (a, b) =>
            (b.hpPerHour ?? Infinity) - (a.hpPerHour ?? Infinity) ||
            a.item.name.localeCompare(b.item.name),
        ),
    [food.value],
  );
  const notMade = useMemo(
    () =>
      (food.value?.rows ?? [])
        .filter((r) => r.unitHours === undefined)
        .sort((a, b) => b.hp - a.hp || a.item.name.localeCompare(b.item.name)),
    [food.value],
  );
  const banked = useMemo(() => {
    const rows = (food.value?.rows ?? []).flatMap((r) => {
      const b = bankWays === "craft" ? r.bankCraft : r.bank;
      return b && (b.inBank > 0 || b.canMake > 0) ? [{ ...r, bank: b }] : [];
    });
    const key = (r: FoodRow) =>
      bankSort === "make"
        ? r.bank!.canMake * r.hp
        : bankSort === "rate"
          ? (r.bank!.hpPerHour ?? 0)
          : (r.bank!.inBank + r.bank!.canMake) * r.hp;
    return rows.sort(
      (a, b) => key(b) - key(a) || a.item.name.localeCompare(b.item.name),
    );
  }, [food.value, bankSort, bankWays]);
  const hasBank = (food.value?.rows ?? []).some((r) => r.bank);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Food needs the tool running</div>
          <div className="empty-state-text">
            It uses your levels, bonuses and unlock state.
          </div>
        </div>
      </div>
    );
  }
  if (!food.value)
    return (
      <div className="screen">
        {food.error ? (
          <p className="empty-inline">{food.error}</p>
        ) : (
          <div className="busy-state">
            <BusyBar messages={FOOD_FLAVOUR} />
          </div>
        )}
      </div>
    );

  const bankMode = mode === "bank" && hasBank;
  const sourcesMode = mode === "sources";
  const changed = (food.value.sources ?? []).filter(
    (s) => s.choice !== s.preset,
  ).length;
  const list = bankMode ? banked : made;
  const shown = count > 0 ? list.slice(0, count) : list;
  const bankHp = banked.reduce((t, r) => t + r.bank!.inBank * r.hp, 0);

  return (
    <div className="screen money-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Food</h1>
          <p className="screen-subtitle">
            {sourcesMode
              ? "Where each ingredient of the food chains comes from: your list, seeded from the default one. Pick a skill (its fastest action), one action, or Free; the Food list and the Combat sim's Food upkeep follow it."
              : bankMode
                ? bankWays === "craft"
                  ? "What your bank holds and how much more you can cook from it, crafting only: nothing fished or gathered, and nothing planted, grown or ranched (crops and animal goods count only as the bank holds them)."
                  : "What your bank holds and how much more you can cook from it: cooking and other processing only, nothing fished or gathered."
                : "Which food heals the most per hour spent making it, counting its whole chain from scratch at your levels."}{" "}
            HP is what one item heals in combat with your bonuses and food
            preservation.
          </p>
        </div>
      </header>

      <div className="money-scroll">
        <div className="calc-controls money-controls">
          <div className="field field--inline" data-help="food.mode">
            <span className="field-label">Show</span>
            <Segmented
              value={mode}
              options={[
                { value: "chain" as Mode, label: "Full chain" },
                ...(hasBank
                  ? [{ value: "bank" as Mode, label: "From bank" }]
                  : []),
                { value: "sources" as Mode, label: "Sources" },
              ]}
              onChange={setMode}
            />
          </div>
          {sourcesMode ? (
            <>
              <button
                type="button"
                className="btn btn--small"
                data-help="food.sources.reset"
                disabled={changed === 0}
                onClick={() => void resetFoodSources()}
              >
                Reset to default
              </button>
              <span className="money-showing">
                {changed === 0
                  ? "default list"
                  : `${changed} changed from the default list`}
              </span>
            </>
          ) : (
            <>
              <div className="field field--inline">
                <span className="field-label">Top</span>
                <Segmented
                  value={count}
                  options={TOP_CHOICES.map((n) => ({
                    value: n,
                    label: n === 0 ? "All" : String(n),
                  }))}
                  onChange={setCount}
                />
              </div>
              {bankMode ? (
                <div className="field field--inline" data-help="food.bank.ways">
                  <span className="field-label">Ingredients</span>
                  <Segmented
                    value={bankWays}
                    options={[
                      { value: "all" as BankWays, label: "Grow & ranch" },
                      { value: "craft" as BankWays, label: "Crafting only" },
                    ]}
                    onChange={setBankWays}
                  />
                </div>
              ) : null}
              {!bankMode && notMade.length > 0 ? (
                <label className="toggle" data-help="food.unmakeable">
                  <input
                    type="checkbox"
                    checked={unmakeable}
                    onChange={(e) => setUnmakeable(e.target.checked)}
                  />
                  Can't make yet ({notMade.length})
                </label>
              ) : null}
              <span className="money-showing">
                {shown.length} of {list.length}
              </span>
            </>
          )}
        </div>
        {!bankMode ? <GroupToggles /> : null}

        {sourcesMode ? (
          <SourcesTable
            rows={food.value.sources ?? []}
            loading={food.loading}
          />
        ) : bankMode ? (
          <>
            <p className="sim-hint">
              Food in the bank now:{" "}
              <strong>{formatNumber(Math.round(bankHp))} HP</strong>. Each row
              counts its food on its own: foods that share an ingredient (raw
              fish, bread…) compete for it.
            </p>
            <BankTable rows={shown} sort={bankSort} onSort={setBankSort} />
          </>
        ) : (
          <table
            className="calc-table money-table food-table"
            data-help="food.table"
          >
            <colgroup>
              <col className="money-col-rank" />
              <col className="money-col-action" />
              <col />
              <col className="money-col-num" />
              <col className="money-col-num" />
              <col className="money-col-num" />
            </colgroup>
            <thead>
              <tr>
                <th className="num">#</th>
                <th>Food</th>
                <th>Chain (per food)</th>
                <th className="num">HP / food</th>
                <th className="num">Time / food</th>
                <th className="num sorted">HP / h</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((r, i) => (
                <FoodTableRow
                  key={r.item.id}
                  row={r}
                  rank={i + 1}
                  best={i === 0}
                />
              ))}
              {shown.length === 0 ? (
                <tr>
                  <td colSpan={6} className="empty-inline">
                    No food you can make yet.
                  </td>
                </tr>
              ) : null}
              {unmakeable && notMade.length > 0 ? (
                <>
                  <tr className="calc-section-row">
                    <td colSpan={6}>Can't make at your levels</td>
                  </tr>
                  {notMade.map((r) => (
                    <FoodTableRow key={r.item.id} row={r} />
                  ))}
                </>
              ) : null}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}

function Segmented<T extends string | number>(props: {
  value: T;
  options: { value: T; label: string }[];
  onChange: (v: T) => void;
}) {
  return (
    <div className="segmented" role="radiogroup">
      {props.options.map((o) => (
        <button
          key={String(o.value)}
          type="button"
          role="radio"
          aria-checked={props.value === o.value}
          className={
            props.value === o.value
              ? "segmented-btn segmented-btn--active"
              : "segmented-btn"
          }
          onClick={() => props.onChange(o.value)}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}

/** From bank: what each food has in the bank, how many more its ingredients make, and the time to cook them. */
function BankTable({
  rows,
  sort,
  onSort,
}: {
  rows: FoodRow[];
  sort: BankSort;
  onSort: (s: BankSort) => void;
}) {
  const th = (key: BankSort, label: string, title: string) => (
    <th
      className={sort === key ? "num sortable sorted" : "num sortable"}
      title={title}
      onClick={() => onSort(key)}
    >
      {label}
    </th>
  );
  return (
    <table className="calc-table money-table food-table" data-help="food.bank">
      <colgroup>
        <col className="money-col-rank" />
        <col className="money-col-action" />
        <col />
        <col className="money-col-num" />
        <col className="money-col-num" />
        <col className="money-col-num" />
        <col className="money-col-num" />
        <col className="money-col-num" />
      </colgroup>
      <thead>
        <tr>
          <th className="num">#</th>
          <th>Food</th>
          <th>Uses from bank</th>
          <th className="num">In bank</th>
          {th(
            "make",
            "Can cook",
            "Sort by the HP of what you can cook from the bank",
          )}
          <th className="num">Cook time</th>
          {th(
            "rate",
            "HP / h",
            "HP of the food you can cook ÷ the time to cook it",
          )}
          {th(
            "total",
            "Total HP",
            "HP of what's in the bank plus what you can cook",
          )}
        </tr>
      </thead>
      <tbody>
        {rows.map((r, i) => {
          const b = r.bank!;
          return (
            <tr
              key={r.item.id}
              className={i === 0 ? "calc-row--best" : undefined}
            >
              <td className="num money-rank">{i + 1}</td>
              <td>
                <span className="money-action">
                  <ObjectRefChip objectRef={r.item} />
                </span>
                <span className="calc-group money-where">
                  {formatNumber(Math.round(r.hp))} HP each
                </span>
              </td>
              <td className="money-sells">
                <div className="food-chain">
                  {b.uses.map((u) => (
                    <span
                      key={u.item.id}
                      title={`${formatNumber(Math.round(u.quantity))} of ${formatNumber(u.inBank)} in the bank`}
                    >
                      <ObjectRefChip
                        objectRef={u.item}
                        quantity={quantity(u.quantity)}
                      />
                    </span>
                  ))}
                  {b.uses.length === 0 ? (
                    <span className="money-none">—</span>
                  ) : null}
                  {b.limitedBy ? (
                    <span className="calc-group food-limit">
                      {b.canMake > 0 ? "runs out of" : "needs"}{" "}
                      {b.limitedBy.name}
                    </span>
                  ) : b.canMake === 0 ? (
                    <span className="calc-group food-limit">
                      can't cook at your levels
                    </span>
                  ) : null}
                </div>
              </td>
              <td className="num">
                {b.inBank > 0 ? formatNumber(b.inBank) : "—"}
              </td>
              <td className="num">
                {b.canMake > 0 ? formatNumber(b.canMake) : "—"}
              </td>
              <td className="num">
                {b.canMake > 0 ? formatBatchTime(b.hours) : "—"}
              </td>
              <td className="num">
                {b.hpPerHour ? formatNumber(Math.round(b.hpPerHour)) : "—"}
              </td>
              <td className="num">
                <strong>
                  {formatNumber(Math.round((b.inBank + b.canMake) * r.hp))}
                </strong>
              </td>
            </tr>
          );
        })}
        {rows.length === 0 ? (
          <tr>
            <td colSpan={8} className="empty-inline">
              No food or ingredients in the bank.
            </td>
          </tr>
        ) : null}
      </tbody>
    </table>
  );
}

function FoodTableRow({
  row: r,
  rank,
  best,
}: {
  row: FoodRow;
  rank?: number;
  best?: boolean;
}) {
  const kept =
    r.preservation > 0 ? ` · ${Math.round(r.preservation * 100)}% kept` : "";
  return (
    <tr className={best ? "calc-row--best" : undefined}>
      <td className="num money-rank">{rank ?? ""}</td>
      <td>
        <span className="money-action">
          <ObjectRefChip objectRef={r.item} />
        </span>
        <span className="calc-group money-where">
          heals {formatNumber(r.heal)}
          {kept}
        </span>
      </td>
      <td className="money-sells">
        <div className="food-chain">
          {r.chain.length === 0 ? <span className="money-none">—</span> : null}
          {r.chain.map((s, i) => (
            <Fragment key={s.item.id}>
              {i > 0 ? <span className="food-chain-arrow">→</span> : null}
              <span
                className="food-step"
                title={`${s.group}: ${s.action} · ${formatFoodTime(s.hours)} per food`}
              >
                {s.groupIcon ? (
                  <ItemIcon icon={s.groupIcon} name={s.group} size={14} />
                ) : null}
                <ObjectRefChip
                  objectRef={s.item}
                  quantity={
                    s.item.id === r.item.id ? undefined : quantity(s.quantity)
                  }
                />
              </span>
            </Fragment>
          ))}
        </div>
      </td>
      <td className="num">{formatNumber(Math.round(r.hp))}</td>
      <td className="num">
        {r.unitHours === undefined
          ? "—"
          : r.unitHours === 0
            ? "none"
            : formatFoodTime(r.unitHours)}
      </td>
      <td className="num">
        <strong>
          {r.hpPerHour === undefined
            ? r.unitHours === 0
              ? "∞"
              : "—"
            : formatNumber(Math.round(r.hpPerHour))}
        </strong>
      </td>
    </tr>
  );
}

const GROUP_MODES: { value: FoodGroupMode | "list"; label: string }[] = [
  { value: "list", label: "As listed" },
  { value: "fastest", label: "Fastest" },
  { value: "free", label: "Free" },
  { value: "none", label: "Not available" },
];

/** Quick toggles: every cooking ingredient from Farming / Ranching at once, Full chain only. */
function GroupToggles() {
  const toggles = useFoodGroupToggles();
  return (
    <div className="calc-controls money-controls" data-help="food.toggles">
      <span className="field-label">Full chain:</span>
      {TOGGLE_GROUPS.map((g) => (
        <div key={g.id} className="field field--inline">
          <span className="field-label">{g.name}</span>
          <Segmented
            value={toggles[g.id] ?? "list"}
            options={GROUP_MODES}
            onChange={(v) =>
              setFoodGroupToggle(g.id, v === "list" ? undefined : v)
            }
          />
        </div>
      ))}
    </div>
  );
}

/** One option's text in the source picker: label and its time for one unit. */
/** The "Not available" source: always selectable, it has no time of its own. */
const NOT_AVAILABLE = "none";

function optionText(
  label: string,
  hours: number | undefined,
  way: boolean,
): string {
  const time =
    hours === undefined
      ? "not available"
      : hours === 0
        ? "no time"
        : formatFoodTime(hours);
  return `${way ? "\u00a0\u00a0\u00a0· " : ""}${label} — ${time}`;
}

/** Sources: each item of the chains and on the list, the source it is got from and the way that gives. */
function SourcesTable({
  rows,
  loading,
}: {
  rows: FoodSource[];
  loading: boolean;
}) {
  const inChains = rows.filter((s) => s.usedBy > 0);
  const elsewhere = rows.filter((s) => s.usedBy === 0);
  const [showElsewhere, setShowElsewhere] = useState(false);
  return (
    <table
      className={
        loading
          ? "calc-table money-table food-sources combat-panel--loading"
          : "calc-table money-table food-sources"
      }
      data-help="food.sources"
    >
      <colgroup>
        <col className="money-col-action" />
        <col />
        <col />
        <col className="money-col-num" />
      </colgroup>
      <thead>
        <tr>
          <th>Item</th>
          <th>Source</th>
          <th>Taken from</th>
          <th className="num">Time / item</th>
        </tr>
      </thead>
      <tbody>
        {inChains.map((s) => (
          <SourceRow key={s.item.id} source={s} />
        ))}
        {rows.length === 0 ? (
          <tr>
            <td colSpan={4} className="empty-inline">
              Every ingredient has only one way to get it.
            </td>
          </tr>
        ) : null}
        {elsewhere.length > 0 ? (
          <>
            <tr className="calc-section-row">
              <td colSpan={4}>
                <button
                  type="button"
                  className="btn btn--ghost btn--small"
                  data-help="food.sources.elsewhere"
                  onClick={() => setShowElsewhere((v) => !v)}
                >
                  {showElsewhere ? "▾" : "▸"} On the list, in no food's chain
                  now ({elsewhere.length})
                </button>
              </td>
            </tr>
            {showElsewhere
              ? elsewhere.map((s) => <SourceRow key={s.item.id} source={s} />)
              : null}
          </>
        ) : null}
      </tbody>
    </table>
  );
}

function SourceRow({ source: s }: { source: FoodSource }) {
  const value = s.choice ?? FASTEST;
  const changed = s.choice !== s.preset;
  const best = Math.min(
    ...s.options
      .filter((o) => !o.way && o.key !== "free" && o.unitHours !== undefined)
      .map((o) => o.unitHours!),
  );
  const used = s.options.find((o) => o.key === s.usedGroup);
  return (
    <tr>
      <td>
        <span className="money-action">
          <ObjectRefChip objectRef={s.item} />
        </span>
        {s.usedBy > 0 ? (
          <span className="calc-group money-where">
            in {s.usedBy} food{s.usedBy === 1 ? "" : "s"}
          </span>
        ) : null}
      </td>
      <td>
        <div className="food-source-pick">
          <Select
            className="select"
            value={value}
            onChange={(v) => setFoodSource(s.item.id, v)}
          >
            <option value={FASTEST}>
              {optionText(
                "Fastest",
                Number.isFinite(best) ? best : undefined,
                false,
              )}
            </option>
            {s.options.map((o) => (
              <option
                key={o.key}
                value={o.key}
                disabled={
                  o.unitHours === undefined &&
                  o.key !== value &&
                  o.key !== NOT_AVAILABLE
                }
              >
                {o.key === NOT_AVAILABLE
                  ? o.label
                  : optionText(o.label, o.unitHours, o.way)}
              </option>
            ))}
          </Select>
          {changed ? (
            <button
              type="button"
              className="btn btn--ghost btn--small"
              title="Back to the default list's source"
              onClick={() => setFoodSource(s.item.id, s.preset ?? FASTEST)}
            >
              ↺
            </button>
          ) : null}
          <span className={changed ? "flow-tag flow-tag--good" : "flow-tag"}>
            {changed ? "changed" : "default"}
          </span>
          {s.toggled ? (
            <span
              className="flow-tag food-source-toggled"
              title={`The ${s.toggled} quick toggle overrides this row in the Full chain (From bank keeps the list).`}
            >
              {s.toggled} toggle
            </span>
          ) : null}
        </div>
      </td>
      <td>
        {s.choice === NOT_AVAILABLE ? (
          <span className="money-none">not available: from the bank only</span>
        ) : s.usedGroup === "free" ? (
          <span>Free</span>
        ) : s.usedName ? (
          <span className="food-step">
            {used?.groupIcon ? (
              <ItemIcon icon={used.groupIcon} name={used.group} size={14} />
            ) : null}
            <span>
              {used ? `${used.group}: ` : ""}
              {s.usedName}
            </span>
          </span>
        ) : (
          <span className="money-none">can't get it at your levels</span>
        )}
        {s.fallback ? (
          <span className="calc-group food-limit food-source-fallback">
            chosen source not available: fastest taken
          </span>
        ) : null}
      </td>
      <td className="num">
        {s.unitHours === undefined
          ? "—"
          : s.unitHours === 0
            ? "none"
            : formatFoodTime(s.unitHours)}
      </td>
    </tr>
  );
}
