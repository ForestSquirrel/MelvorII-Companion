// SPDX-License-Identifier: MIT
import type { Drop } from "../api/types";
import { formatChance, formatNumber } from "../lib/format";
import { ObjectRefChip } from "./ObjectRefChip";

/**
 * Items with amount and odds. `perLabel` names the event ("kill", "opening"); with `average`, an
 * extra column shows the expected amount per event (average amount × chance).
 */
export function DropTable({ drops, onOpenItem, average = false, perLabel = "kill" }: {
  drops: Drop[];
  onOpenItem: (id: string) => void;
  average?: boolean;
  perLabel?: string;
}) {
  return (
    <table className="drop-table">
      <thead>
        <tr>
          <th>Item</th>
          <th>Amount</th>
          <th>Chance</th>
          <th>1 in</th>
          {average ? <th>Avg per {perLabel}</th> : null}
        </tr>
      </thead>
      <tbody>
        {drops.map((d, i) => {
          const always = d.fixed || d.chance === undefined;
          const mid = d.min === undefined ? 1 : d.max !== undefined ? (d.min + d.max) / 2 : d.min;
          const avg = mid * (always ? 1 : (d.chance ?? 0));
          return (
            <tr
              key={`${d.ref.id}-${i}`}
              className={d.ref.type === "Item" ? "drop-row drop-row--link" : "drop-row"}
              onClick={() => d.ref.type === "Item" && onOpenItem(d.ref.id)}
            >
              <td>
                <ObjectRefChip objectRef={d.ref} />
              </td>
              <td>
                {d.min === undefined ? "1" : formatNumber(d.min)}
                {d.max !== undefined && d.max !== d.min ? `–${formatNumber(d.max)}` : ""}
              </td>
              <td>{always ? "Always" : formatChance(d.chance ?? 0)}</td>
              <td>{always || (d.chance ?? 0) <= 0 ? "—" : formatNumber(Math.round(1 / (d.chance ?? 1)))}</td>
              {average ? <td>{avg >= 10 ? formatNumber(Math.round(avg)) : avg.toFixed(2)}</td> : null}
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}
