import { Fragment, useMemo, useState } from "react";
import { api } from "../api/client";
import type { FoodRow } from "../api/types";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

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

export function FoodScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const food = useFetch(hostConnected ? api.food : null, `food@${version}`);
  const [count, setCount] = useState<number>(10);
  const [unmakeable, setUnmakeable] = useState(false);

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

  const shown = count > 0 ? made.slice(0, count) : made;

  return (
    <div className="screen money-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Food</h1>
          <p className="screen-subtitle">
            Which food heals the most per hour spent making it, counting its
            whole chain from scratch at your levels. HP is what one item heals
            in combat with your bonuses and food preservation.
          </p>
        </div>
      </header>

      <div className="money-scroll">
        <div className="calc-controls money-controls">
          <div className="field field--inline">
            <span className="field-label">Top</span>
            <div className="segmented" role="radiogroup">
              {TOP_CHOICES.map((n) => (
                <button
                  key={n}
                  type="button"
                  role="radio"
                  aria-checked={count === n}
                  className={
                    count === n
                      ? "segmented-btn segmented-btn--active"
                      : "segmented-btn"
                  }
                  onClick={() => setCount(n)}
                >
                  {n === 0 ? "All" : n}
                </button>
              ))}
            </div>
          </div>
          {notMade.length > 0 ? (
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
            {shown.length} of {made.length}
          </span>
        </div>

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
      </div>
    </div>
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
