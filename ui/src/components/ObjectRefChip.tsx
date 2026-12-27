// SPDX-License-Identifier: MIT
import type { MouseEvent } from "react";
import type { ItemSummary, ObjectRef } from "../api/types";
import { formatChance, formatNumber } from "../lib/format";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { ItemIcon } from "./ItemIcon";
import { ItemTooltipCard } from "./ItemTooltipCard";
import { RichTooltip } from "./RichTooltip";

export interface ObjectRefChipProps {
  objectRef: ObjectRef;
  quantity?: number;
  quantityMax?: number;
  chance?: number;
  /** Item opened on Ctrl/Cmd+click; defaults to the ref itself when it is an item. */
  jump?: string;
  /** Custom Ctrl/Cmd+click action (e.g. a quest chip scrolling to that quest); wins over `jump`. */
  onJump?: () => void;
  muted?: boolean;
}

/**
 * Inline icon + name reference used in edge rows and other object lists.
 * Item references get the full item tooltip on hover.
 */
export function ObjectRefChip({ objectRef, quantity, quantityMax, chance, muted = false, jump, onJump }: ObjectRefChipProps) {
  const { lookup } = useGameData();
  const nav = useNavigation();
  // Ctrl/Cmd+click: enemies and areas open on the Enemies screen, everything else opens an item.
  const open: (() => void) | undefined = onJump ?? (
    objectRef.type === "Enemy"
      ? () => nav.openEnemy(objectRef.id)
      : objectRef.type === "Dungeon" || objectRef.type === "CombatArea"
        ? () => nav.openArea(objectRef.id)
        : (jump ?? (objectRef.type === "Item" ? objectRef.id : undefined)) !== undefined
          ? () => nav.openItem((jump ?? objectRef.id) as string)
          : undefined);
  const target = open !== undefined;
  const onClick = (e: MouseEvent) => {
    if (!open || !(e.ctrlKey || e.metaKey)) return;
    e.preventDefault();
    e.stopPropagation();
    open();
  };
  let summary: ItemSummary | undefined;
  if (objectRef.type === "Item") {
    summary = lookup(objectRef.id, "Item") ?? {
      ...objectRef,
      type: "Item",
      category: "Item",
    };
  }

  const chip = (
    <span
      className={[muted ? "ref-chip ref-chip-muted" : "ref-chip", target ? "ref-chip--jump" : ""].join(" ")}
      onClick={onClick}
      title={target ? `Ctrl+click to open ${objectRef.type === "Enemy" ? "this enemy" : objectRef.type === "Quest" ? "this quest" : objectRef.type === "Item" || jump ? "this item" : "it"}` : undefined}
    >
      <ItemIcon icon={objectRef.icon} name={objectRef.name} size={18} />
      <span className="ref-chip-name">{objectRef.name}</span>
      {quantity !== undefined ? (
        <span className="ref-chip-qty">
          ×{formatNumber(quantity)}
          {quantityMax !== undefined ? `–${formatNumber(quantityMax)}` : ""}
        </span>
      ) : null}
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
