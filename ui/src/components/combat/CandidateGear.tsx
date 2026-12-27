// SPDX-License-Identifier: MIT
import type { OptimizeCandidate } from "../../api/types";
import { ItemIcon } from "../ItemIcon";

/** A found loadout's items, toolbelt items, prayers and imbuement as icons (items still to get dimmed). */
export function CandidateGear({ c }: { c: OptimizeCandidate }) {
  return (
    <div className="sim-gear">
      {[...c.items, ...c.toolbeltItems].map((it, k) => {
        const missing = c.notOwned.some((m) => m.id === it.id);
        return (
          <span key={k} title={missing ? `${it.name} (to get)` : it.name} className={missing ? "csim-missing" : undefined}>
            <ItemIcon icon={it.icon} name={it.name} size={28} />
          </span>
        );
      })}
      {c.prayers.map((p) => (
        <span key={p.id} title={`Prayer: ${p.name}`} className="csim-prayer">
          <ItemIcon icon={p.icon} name={p.name} size={24} />
        </span>
      ))}
      {c.imbuement ? (
        <span title={`Imbuement: ${c.imbuement.name}`} className="csim-prayer">
          <ItemIcon icon={c.imbuement.icon} name={c.imbuement.name} size={24} />
        </span>
      ) : null}
    </div>
  );
}
