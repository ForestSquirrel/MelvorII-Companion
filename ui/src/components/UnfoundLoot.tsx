// SPDX-License-Identifier: MIT
import type { UnfoundDrop } from "../api/types";
import { formatProbability } from "../lib/format";
import { ItemIcon } from "./ItemIcon";
import { RichTooltip } from "./RichTooltip";

/** Hover card listing an enemy's drops the save has never found, with the chance per kill. */
export function UnfoundLootCard({ name, icon, drops }: { name: string; icon?: string; drops: UnfoundDrop[] }) {
  return (
    <div className="item-tooltip openable-tooltip">
      <div className="item-tooltip-head">
        <ItemIcon icon={icon} name={name} size={40} />
        <div className="item-tooltip-heading">
          <div className="item-tooltip-name">{name}</div>
          <div className="item-tooltip-category">
            {drops.length} drop{drops.length === 1 ? "" : "s"} never found
          </div>
        </div>
      </div>
      <UnfoundLootTable drops={drops} />
    </div>
  );
}

export function UnfoundLootTable({ drops }: { drops: UnfoundDrop[] }) {
  return (
    <table className="openable-drops">
      <thead>
        <tr>
          <th>Drop</th>
          <th title="Chance per kill">Per kill</th>
        </tr>
      </thead>
      <tbody>
        {drops.map((d) => (
          <tr key={d.item.id} className="openable-drop--missing">
            <td>
              <span className="openable-drop-name">
                <ItemIcon icon={d.item.icon} name={d.item.name} size={16} />
                <span className="openable-drop-label">{d.item.name}</span>
              </span>
            </td>
            <td>{d.chance == null ? "Always" : formatProbability(d.chance)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** Green "!" next to an enemy's name when it drops something never found; hover lists what. */
export function UnfoundBang({ name, icon, drops }: { name: string; icon?: string; drops?: UnfoundDrop[] }) {
  if (!drops || drops.length === 0) return null;
  return (
    <RichTooltip className="unfound-bang-trigger" content={<UnfoundLootCard name={name} icon={icon} drops={drops} />} hoverDelay={80}>
      <span className="mastery-skill-bang" aria-label={`${drops.length} drop${drops.length === 1 ? "" : "s"} never found`}>
        !
      </span>
    </RichTooltip>
  );
}
