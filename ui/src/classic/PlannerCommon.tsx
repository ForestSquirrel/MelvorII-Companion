// SPDX-License-Identifier: MIT
import type { PlanQuantity } from "../api/types";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { qty } from "./plannerLogic";

/** Small shared components of the Planner screens. */

export function ProgressBar({ fraction, now }: { fraction: number; now: boolean }) {
  const done = fraction >= 0.999;
  return (
    <span
      className={`planner-bar${done ? " planner-bar--done" : ""}${now ? " planner-bar--now" : ""}`}
      data-help="classic.progress"
      title={done ? "Done, by your save" : `${Math.round(fraction * 100)} % done, by your save${now ? " — doing it now" : ""}`}
    >
      <span className="planner-bar-fill" style={{ width: `${(fraction * 100).toFixed(1)}%` }} />
      <span className="planner-bar-label">{done ? "✓ done" : `${now ? "▶ " : ""}${Math.round(fraction * 100)} %`}</span>
    </span>
  );
}

export function Quantities({ list, signed }: { list: PlanQuantity[]; signed?: boolean }) {
  return (
    <span className="planner-qty">
      {list.map((q) => (
        <span key={q.item.id} className={signed ? (q.quantity < 0 ? "planner-neg" : "planner-pos") : undefined}>
          <ObjectRefChip objectRef={q.item} />
          <span className="planner-qty-n">
            {signed && q.quantity > 0 ? "+" : ""}
            {signed && q.quantity < 0 ? "−" + qty(-q.quantity) : qty(q.quantity)}
          </span>
        </span>
      ))}
    </span>
  );
}
