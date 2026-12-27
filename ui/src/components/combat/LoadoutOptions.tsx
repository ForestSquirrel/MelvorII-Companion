// SPDX-License-Identifier: MIT
import type { PlanLoadout } from "../../api/types";

export function LoadoutOptions({ value, onChange, requiresPrayers = false }: {
  value: PlanLoadout;
  onChange: (patch: Partial<PlanLoadout>) => void;
  requiresPrayers?: boolean;
}) {
  return (
    <>
      <label className="planner-pop-check" data-help="planner.loadoutNonConsumable">
        <input type="checkbox" checked={value.nonConsumableToolbelt} onChange={(e) => onChange({ nonConsumableToolbelt: e.target.checked })} />
        Non-consumable toolbelt items only
      </label>
      <label className="planner-pop-check" data-help="planner.loadoutPrayers">
        <input type="checkbox" checked={value.prayers === "search"} disabled={requiresPrayers}
          onChange={(e) => onChange({ prayers: e.target.checked ? "search" : "none" })} />
        Use prayers{requiresPrayers && " (required)"}
      </label>
      <label className="planner-pop-check" data-help="planner.loadoutImbuement">
        <input type="checkbox" checked={value.imbuement === "search"} onChange={(e) => onChange({ imbuement: e.target.checked ? "search" : "none" })} />
        Use an imbuement
      </label>
    </>
  );
}
