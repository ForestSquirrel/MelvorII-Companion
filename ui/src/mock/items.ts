// SPDX-License-Identifier: MIT
import type { IconPath, ItemFacets, ItemSummary, ObjectRef, Price } from "../api/types";

/**
 * Mock item database. Everything in the UI is rendered from this data until the
 * C# host exposes /api. The 2,500 items are generated deterministically so the
 * virtualised list has a realistic workload.
 */

export const TOTAL_ITEMS = 2500;

export const coinsRef: ObjectRef = {
  id: "MelvorBase:Coins",
  type: "Currency",
  name: "Coins",
  icon: "Assets/Items/Coins.png",
};

export function coins(amount: number): Price {
  return { currency: coinsRef, amount };
}

export function toSlug(name: string): string {
  return name.replace(/[^A-Za-z0-9]/g, "");
}

export function iconFor(name: string): IconPath {
  return `Assets/Items/${toSlug(name)}.png`;
}

function curatedItem(
  name: string,
  category: string,
  sellPrice: number,
  owned: number,
  found: boolean,
): ItemSummary {
  return {
    id: `MelvorBase:${toSlug(name)}`,
    type: "Item",
    name,
    icon: iconFor(name),
    category,
    sellsFor: coins(sellPrice),
    owned,
    found,
  };
}

const CURATED: ItemSummary[] = [
  curatedItem("Copper Ore", "Ores", 3, 420, true),
  curatedItem("Tin Ore", "Ores", 5, 180, true),
  curatedItem("Iron Ore", "Ores", 9, 96, true),
  curatedItem("Coal", "Ores", 14, 51, true),
  curatedItem("Mithril Ore", "Ores", 32, 8, true),
  curatedItem("Bronze Bar", "Bars", 18, 64, true),
  curatedItem("Iron Bar", "Bars", 42, 12, true),
  curatedItem("Steel Bar", "Bars", 78, 3, true),
  curatedItem("Oak Log", "Logs", 4, 233, true),
  curatedItem("Willow Log", "Logs", 9, 88, true),
  curatedItem("Maple Log", "Logs", 24, 17, true),
  curatedItem("Bronze Sword", "Weapons", 120, 3, true),
  curatedItem("Iron Sword", "Weapons", 260, 1, true),
  curatedItem("Steel Sword", "Weapons", 640, 0, false),
  curatedItem("Bronze Dagger", "Weapons", 55, 7, true),
  curatedItem("Oak Shortbow", "Weapons", 90, 2, true),
  curatedItem("Bronze Helmet", "Armour", 80, 4, true),
  curatedItem("Iron Helmet", "Armour", 150, 1, true),
  curatedItem("Leather Body", "Armour", 35, 6, true),
  curatedItem("Iron Body", "Armour", 300, 1, true),
  curatedItem("Leather Boots", "Armour", 22, 9, true),
  curatedItem("Iron Boots", "Armour", 110, 2, true),
  curatedItem("Iron Gloves", "Armour", 95, 3, true),
  curatedItem("Iron Shield", "Armour", 210, 1, true),
  curatedItem("Adventurer Cape", "Jewellery", 500, 1, true),
  curatedItem("Copper Ring", "Jewellery", 75, 2, true),
  curatedItem("Silver Amulet", "Jewellery", 210, 1, true),
  curatedItem("Copper Arrow", "Ammo", 2, 1240, true),
  curatedItem("Iron Arrow", "Ammo", 4, 380, true),
  curatedItem("Shrimp", "Food", 3, 140, true),
  curatedItem("Trout", "Food", 12, 24, true),
  curatedItem("Small Healing Potion", "Potions", 45, 8, true),
  curatedItem("Goblin Essence", "Misc", 30, 0, false),
  curatedItem("Uncut Sapphire", "Gems", 150, 5, true),
  curatedItem("Sapphire", "Gems", 240, 1, true),
];

const named = (id: string, name: string) => ({ id: `MelvorBase:${id}`, name });
const req = (skill: string, level: number) => ({ skillId: `MelvorBase:${skill}`, skill, level });
const bleed = { id: "MelvorBase:Bleed", name: "Bleed", icon: "Assets/Icons/Combat/Bleed.png", applies: true };

/** Advanced-search facets for a few curated items, so mock mode exercises the panel. */
const MOCK_FACETS: Record<string, ItemFacets> = {
  "Bronze Sword": {
    equip: { slot: named("Weapon", "Weapon"), twoHanded: false, weaponType: named("Sword", "Sword"), elements: [named("Neutral", "Neutral")], stats: { "MelvorBase:MeleeStrengthBonus": 6, "MelvorBase:AttackInterval": 2400 } },
    requires: [req("Attack", 1)],
    effects: [],
    makes: [req("Smithing", 1)],
    modifiers: [],
  },
  "Steel Sword": {
    equip: { slot: named("Weapon", "Weapon"), twoHanded: false, weaponType: named("Sword", "Sword"), elements: [named("Neutral", "Neutral")], stats: { "MelvorBase:MeleeStrengthBonus": 18, "MelvorBase:AttackInterval": 2400 } },
    requires: [req("Attack", 20)],
    effects: [bleed],
    makes: [req("Smithing", 30)],
    modifiers: [{ key: "turn interval", name: "Turn interval" }],
  },
  "Oak Shortbow": {
    equip: { slot: named("Weapon", "Weapon"), twoHanded: true, weaponType: named("Bow", "Bow"), elements: [named("Neutral", "Neutral")], stats: { "MelvorBase:RangedStrengthBonus": 8 } },
    requires: [req("Ranged", 10)],
    effects: [],
    makes: [],
    modifiers: [],
  },
  "Iron Helmet": {
    equip: { slot: named("Helmet", "Helmet"), twoHanded: false, elements: [], stats: { "MelvorBase:StabDefenceBonus": 5 } },
    requires: [req("Defence", 10)],
    effects: [],
    makes: [],
    modifiers: [],
  },
  "Iron Gloves": {
    equip: { slot: named("Gloves", "Gloves"), twoHanded: false, elements: [], stats: { "MelvorBase:StabDefenceBonus": 2 } },
    requires: [req("Defence", 10), req("Ranged", 5)],
    effects: [{ ...bleed, applies: false }],
    makes: [],
    modifiers: [],
  },
  Shrimp: { food: { baseHealing: 30, hasBonus: false }, requires: [], effects: [], makes: [req("Cooking", 1)], modifiers: [] },
  Trout: {
    food: { baseHealing: 70, hasBonus: true, bonusIn: "Combat" },
    requires: [],
    effects: [],
    makes: [req("Cooking", 15)],
    modifiers: [{ key: "light", name: "Light" }],
  },
  "Small Healing Potion": {
    toolbelt: { slotType: named("CombatPotion", "Combat Potion"), category: named("Potion", "Potion"), skills: [{ id: "MelvorBase:Combat", name: "Combat", icon: "Assets/Icons/Combat.png" }] },
    requires: [],
    effects: [],
    makes: [],
    modifiers: [],
  },
};
for (const item of CURATED) if (MOCK_FACETS[item.name]) item.facets = MOCK_FACETS[item.name];

const PREFIXES = [
  "Copper",
  "Iron",
  "Steel",
  "Silver",
  "Gold",
  "Mithril",
  "Adamant",
  "Rune",
  "Obsidian",
  "Frost",
  "Ember",
  "Shadow",
  "Crystal",
  "Verdant",
  "Storm",
  "Gilded",
  "Bone",
  "Coral",
  "Moonstone",
  "Sunstone",
];

const NOUNS = [
  "Ore",
  "Bar",
  "Ingot",
  "Log",
  "Sword",
  "Dagger",
  "Shortbow",
  "Longbow",
  "Arrow",
  "Helmet",
  "Body",
  "Legs",
  "Boots",
  "Gloves",
  "Shield",
  "Cape",
  "Amulet",
  "Ring",
  "Potion",
  "Fish",
  "Herb",
  "Rune",
  "Essence",
  "Gem",
];

const QUALIFIERS = [
  "",
  "Fine",
  "Superior",
  "Masterwork",
  "Blessed",
  "Cursed",
  "Tempered",
  "Runed",
  "Frostbound",
  "Sunforged",
  "Warded",
  "Gleaming",
];

const CATEGORY_BY_NOUN: Record<string, string> = {
  Ore: "Ores",
  Bar: "Bars",
  Ingot: "Bars",
  Log: "Logs",
  Sword: "Weapons",
  Dagger: "Weapons",
  Shortbow: "Weapons",
  Longbow: "Weapons",
  Arrow: "Ammo",
  Helmet: "Armour",
  Body: "Armour",
  Legs: "Armour",
  Boots: "Armour",
  Gloves: "Armour",
  Shield: "Armour",
  Cape: "Jewellery",
  Amulet: "Jewellery",
  Ring: "Jewellery",
  Potion: "Potions",
  Fish: "Food",
  Herb: "Herbs",
  Rune: "Runes",
  Essence: "Misc",
  Gem: "Gems",
};

function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const random = mulberry32(20261117);

const generated: ItemSummary[] = [];
const usedNames = new Set(CURATED.map((item) => item.name));
const usedIds = new Set(CURATED.map((item) => item.id));

for (const noun of NOUNS) {
  for (const prefix of PREFIXES) {
    for (const qualifier of QUALIFIERS) {
      if (CURATED.length + generated.length >= TOTAL_ITEMS) break;
      const name = qualifier ? `${qualifier} ${prefix} ${noun}` : `${prefix} ${noun}`;
      if (usedNames.has(name)) continue;
      const id = `MelvorBase:${toSlug(name)}`;
      if (usedIds.has(id)) continue;

      const found = random() > 0.28;
      const owned = found ? Math.floor(random() * 260) : 0;
      const category = CATEGORY_BY_NOUN[noun] ?? "Misc";

      usedNames.add(name);
      usedIds.add(id);
      generated.push({
        id,
        type: "Item",
        name,
        icon: iconFor(name),
        category,
        sellsFor: coins(1 + Math.floor(random() * 850)),
        owned,
        found,
      });
    }
    if (CURATED.length + generated.length >= TOTAL_ITEMS) break;
  }
  if (CURATED.length + generated.length >= TOTAL_ITEMS) break;
}

export const items: ItemSummary[] = [...CURATED, ...generated];

export const itemCategories: string[] = Array.from(new Set(items.map((item) => item.category))).sort();

export const itemById: ReadonlyMap<string, ItemSummary> = new Map(
  items.map((item) => [item.id, item] as const),
);

const itemByName: ReadonlyMap<string, ItemSummary> = new Map(
  items.map((item) => [item.name, item] as const),
);

export function lookupItem(id: string): ItemSummary | undefined {
  return itemById.get(id);
}

export function lookupItemByName(name: string): ItemSummary | undefined {
  return itemByName.get(name);
}

/** Turn a name into an ObjectRef pointing at the mock item when it exists. */
export function itemRef(name: string): ObjectRef {
  const item = lookupItemByName(name);
  if (item) {
    return { id: item.id, type: "Item", name: item.name, icon: item.icon };
  }
  return {
    id: `MelvorBase:${toSlug(name)}`,
    type: "Item",
    name,
    icon: iconFor(name),
  };
}
