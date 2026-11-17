import type { EquipmentSlot, EquippedItem, ItemSummary } from "../api/types";
import { iconFor, items, lookupItemByName, toSlug } from "./items";

const SLOT_NAMES = [
  "Helmet",
  "Body",
  "Legs",
  "Boots",
  "Gloves",
  "Cape",
  "Amulet",
  "Ring",
  "Weapon",
  "Shield",
  "Quiver",
  "Consumable",
];

export function slotIdFor(name: string): string {
  return `MelvorBase:Slot${toSlug(name)}`;
}

export const equipmentSlots: EquipmentSlot[] = SLOT_NAMES.map((name) => ({
  id: slotIdFor(name),
  name,
  icon: `Assets/Equipment/${toSlug(name)}.png`,
}));

function pickItem(name: string): ItemSummary {
  const item = lookupItemByName(name);
  if (item) return item;
  return {
    id: `MelvorBase:${toSlug(name)}`,
    type: "Item",
    name,
    icon: iconFor(name),
    category: "Misc",
    owned: 0,
    found: false,
  };
}

const CURATED_BANK_NAMES = [
  "Bronze Sword",
  "Iron Sword",
  "Steel Sword",
  "Bronze Dagger",
  "Oak Shortbow",
  "Bronze Helmet",
  "Iron Helmet",
  "Leather Body",
  "Iron Body",
  "Leather Boots",
  "Iron Boots",
  "Iron Gloves",
  "Iron Shield",
  "Adventurer Cape",
  "Copper Ring",
  "Silver Amulet",
  "Copper Arrow",
  "Iron Arrow",
  "Small Healing Potion",
  "Shrimp",
];

const curatedBank = CURATED_BANK_NAMES.map(pickItem);
const curatedBankIds = new Set(curatedBank.map((item) => item.id));

const generatedBank = items
  .filter(
    (item) =>
      ["Weapons", "Armour", "Jewellery", "Ammo"].includes(item.category) &&
      !curatedBankIds.has(item.id),
  )
  .slice(0, 24);

/** Equippable items shown in the loadout bank. */
export const bankItems: ItemSummary[] = [...curatedBank, ...generatedBank];

const initial: EquippedItem[] = [
  { slot: slotIdFor("Weapon"), item: pickItem("Iron Sword"), quantity: 1 },
  { slot: slotIdFor("Helmet"), item: pickItem("Bronze Helmet"), quantity: 1 },
  { slot: slotIdFor("Body"), item: pickItem("Leather Body"), quantity: 1 },
  { slot: slotIdFor("Boots"), item: pickItem("Leather Boots"), quantity: 1 },
  { slot: slotIdFor("Cape"), item: pickItem("Adventurer Cape"), quantity: 1 },
  { slot: slotIdFor("Ring"), item: pickItem("Copper Ring"), quantity: 1 },
  { slot: slotIdFor("Consumable"), item: pickItem("Small Healing Potion"), quantity: 8 },
];

/** Starting gear for the loadout screen. */
export function initialEquipped(): Record<string, EquippedItem> {
  const result: Record<string, EquippedItem> = {};
  for (const entry of initial) {
    result[entry.slot] = entry;
  }
  return result;
}
