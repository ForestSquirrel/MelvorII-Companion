// SPDX-License-Identifier: MIT
import type { PlanQuantity } from "../api/types";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { materialCount } from "./plannerLogic";

export function Bill({ label, lines }: { label: string; lines: PlanQuantity[] }) {
  if (!lines.length) return null;
  return <div className="wm-bill"><span className="planner-hint">{label}</span>
    {lines.map(({ item, quantity }, i) => <span key={i}>
      <ObjectRefChip objectRef={item} /> × {materialCount(quantity)}
    </span>)}
  </div>;
}
