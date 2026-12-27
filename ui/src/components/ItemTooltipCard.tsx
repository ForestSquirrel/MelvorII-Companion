// SPDX-License-Identifier: MIT
import type { ItemSummary } from "../api/types";
import { formatFound, formatOwned, formatPrice } from "../lib/format";
import { ItemIcon } from "./ItemIcon";

export interface ItemTooltipCardProps {
  item: ItemSummary;
}

/** Compact item card used inside every hover tooltip. Pets show "obtained" instead of price/owned. */
export function ItemTooltipCard({ item }: ItemTooltipCardProps) {
  if (item.type === "Pet") {
    return (
      <div className="item-tooltip">
        <div className="item-tooltip-head">
          <ItemIcon icon={item.icon} name={item.name} size={40} />
          <div className="item-tooltip-heading">
            <div className="item-tooltip-name">{item.name}</div>
            <div className="item-tooltip-category">Pet</div>
          </div>
        </div>
        <div className="item-tooltip-rows">
          <span className="item-tooltip-label">Obtained</span>
          <span className={`item-tooltip-value ${item.found ? "item-tooltip-found" : "item-tooltip-not-found"}`}>
            {formatFound(item.found)}
          </span>
          {item.petHow ? (
            <>
              <span className="item-tooltip-label">How to get</span>
              <span className="item-tooltip-value">{item.petHow}</span>
            </>
          ) : null}
        </div>
      </div>
    );
  }

  const foundClass = item.found === undefined ? "unknown" : item.found ? "found" : "not-found";

  return (
    <div className="item-tooltip">
      <div className="item-tooltip-head">
        <ItemIcon icon={item.icon} name={item.name} size={40} />
        <div className="item-tooltip-heading">
          <div className="item-tooltip-name">{item.name}</div>
          <div className="item-tooltip-category">{item.category}</div>
        </div>
      </div>
      <div className="item-tooltip-rows">
        <span className="item-tooltip-label">Sell price</span>
        <span className="item-tooltip-value">{formatPrice(item.sellsFor)}</span>
        <span className="item-tooltip-label">Owned</span>
        <span className="item-tooltip-value">{formatOwned(item.owned)}</span>
        <span className="item-tooltip-label">Found</span>
        <span className={`item-tooltip-value item-tooltip-${foundClass}`}>{formatFound(item.found)}</span>
      </div>
    </div>
  );
}
