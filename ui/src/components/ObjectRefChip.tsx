import type { ItemSummary, ObjectRef } from "../api/types";
import { formatChance } from "../lib/format";
import { lookupItem } from "../mock/items";
import { ItemIcon } from "./ItemIcon";
import { ItemTooltipCard } from "./ItemTooltipCard";
import { RichTooltip } from "./RichTooltip";

export interface ObjectRefChipProps {
  objectRef: ObjectRef;
  quantity?: number;
  chance?: number;
  muted?: boolean;
}

/**
 * Inline icon + name reference used in edge rows and other object lists.
 * Item references get the full item tooltip on hover.
 */
export function ObjectRefChip({ objectRef, quantity, chance, muted = false }: ObjectRefChipProps) {
  let summary: ItemSummary | undefined;
  if (objectRef.type === "Item") {
    summary = lookupItem(objectRef.id) ?? {
      ...objectRef,
      type: "Item",
      category: "Item",
    };
  }

  const chip = (
    <span className={muted ? "ref-chip ref-chip-muted" : "ref-chip"}>
      <ItemIcon icon={objectRef.icon} name={objectRef.name} size={18} />
      <span className="ref-chip-name">{objectRef.name}</span>
      {quantity !== undefined ? <span className="ref-chip-qty">×{quantity}</span> : null}
      {chance !== undefined ? (
        <span className="ref-chip-chance">{formatChance(chance)}</span>
      ) : null}
    </span>
  );

  if (!summary) return chip;

  return (
    <RichTooltip content={<ItemTooltipCard item={summary} />} hoverDelay={120}>
      {chip}
    </RichTooltip>
  );
}
