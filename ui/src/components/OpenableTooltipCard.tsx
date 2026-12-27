// SPDX-License-Identifier: MIT
import type { LiveOpenable, LiveOpenableDrop } from "../api/types";
import { formatNumber, formatProbability } from "../lib/format";
import { ItemIcon } from "./ItemIcon";

/**
 * Hover card for an openable item: times opened, bank count, and per possible drop the chance per
 * opening, the expected amount so far and the odds of having / not having seen it by now.
 */
export function OpenableTooltipCard({ openable: o }: { openable: LiveOpenable }) {
  const found = o.drops.filter((d) => d.found).length;
  const items = o.drops.filter((d) => d.found !== undefined).length;
  return (
    <div className="item-tooltip openable-tooltip">
      <div className="item-tooltip-head">
        <ItemIcon icon={o.icon} name={o.name} size={40} />
        <div className="item-tooltip-heading">
          <div className="item-tooltip-name">{o.name}</div>
          <div className="item-tooltip-category">Openable</div>
        </div>
      </div>
      <div className="item-tooltip-rows">
        <span className="item-tooltip-label">Opened</span>
        <span className="item-tooltip-value">{formatNumber(o.opened)}</span>
        <span className="item-tooltip-label">In bank</span>
        <span className="item-tooltip-value">{formatNumber(o.owned)}</span>
        <span className="item-tooltip-label">Drops found</span>
        <span className="item-tooltip-value">
          {found} / {items}
        </span>
      </div>
      <table className="openable-drops">
        <thead>
          <tr>
            <th>Drop</th>
            <th title="Chance per opening">Per open</th>
            <th title="Expected amount over your openings so far">Expected</th>
            <th title="Odds of having seen it at least once by now">Have</th>
            <th title="Odds of still not having seen it">Not</th>
          </tr>
        </thead>
        <tbody>
          {o.drops.map((d, i) => (
            <DropRow key={`${d.ref.id}-${i}`} drop={d} />
          ))}
        </tbody>
      </table>
    </div>
  );
}

function DropRow({ drop: d }: { drop: LiveOpenableDrop }) {
  const cls = d.found === true ? "openable-drop--found" : d.found === false ? "openable-drop--missing" : "";
  const qty = d.min == null ? "" : d.max != null ? `${formatNumber(d.min)}–${formatNumber(d.max)}` : d.min !== 1 ? formatNumber(d.min) : "";
  return (
    <tr className={cls}>
      <td>
        <span className="openable-drop-name">
          <ItemIcon icon={d.ref.icon} name={d.ref.name} size={16} />
          <span className="openable-drop-label">{d.ref.name}</span>
          {qty ? <span className="openable-drop-qty">×{qty}</span> : null}
          {d.found === true ? (
            <span className="openable-drop-mark" aria-label="Found">
              ✓
            </span>
          ) : null}
        </span>
      </td>
      <td>{d.fixed ? "Always" : formatProbability(d.chance ?? 0)}</td>
      <td>{d.expected >= 100 ? formatNumber(Math.round(d.expected)) : d.expected.toFixed(d.expected >= 10 ? 1 : 2)}</td>
      <td>{formatProbability(d.chanceHave)}</td>
      <td>{formatProbability(d.chanceMissing)}</td>
    </tr>
  );
}
