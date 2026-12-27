// SPDX-License-Identifier: MIT
import type { IndexEdge, ItemDetail, ItemSummary, ObjectRef } from "../api/types";
import { itemRef } from "./items";

/**
 * Mock reverse-index data for item detail pages. Hand-written edges cover the
 * items used by the demo flows; every other item gets deterministic, plausible
 * generated edges.
 */

export function skillRef(name: string): ObjectRef {
  return {
    id: `MelvorBase:Skill${name}`,
    type: "Skill",
    name,
    icon: `Assets/Skills/${name}.png`,
  };
}

const SKILL = {
  mining: skillRef("Mining"),
  smithing: skillRef("Smithing"),
  woodcutting: skillRef("Woodcutting"),
  fletching: skillRef("Fletching"),
  crafting: skillRef("Crafting"),
  runecrafting: skillRef("Runecrafting"),
  herblore: skillRef("Herblore"),
  cooking: skillRef("Cooking"),
  farming: skillRef("Farming"),
  combat: skillRef("Combat"),
};

function actionRef(name: string): ObjectRef {
  return {
    id: `MelvorBase:Action${name.replace(/[^A-Za-z0-9]/g, "")}`,
    type: "Action",
    name,
    icon: `Assets/Actions/${name.replace(/[^A-Za-z0-9]/g, "")}.png`,
  };
}

function enemyRef(name: string): ObjectRef {
  return {
    id: `MelvorBase:Enemy${name.replace(/[^A-Za-z0-9]/g, "")}`,
    type: "Enemy",
    name,
    icon: `Assets/Enemies/${name.replace(/[^A-Za-z0-9]/g, "")}.png`,
  };
}

function shopRef(name: string): ObjectRef {
  return {
    id: `MelvorBase:Shop${name.replace(/[^A-Za-z0-9]/g, "")}`,
    type: "Shop",
    name,
    icon: `Assets/Shops/${name.replace(/[^A-Za-z0-9]/g, "")}.png`,
  };
}

export function slotRef(name: string): ObjectRef {
  return {
    id: `MelvorBase:Slot${name.replace(/[^A-Za-z0-9]/g, "")}`,
    type: "EquipmentSlot",
    name,
    icon: `Assets/Equipment/${name.replace(/[^A-Za-z0-9]/g, "")}.png`,
  };
}

const COPPER_ORE = itemRef("Copper Ore");
const BRONZE_BAR = itemRef("Bronze Bar");
const BRONZE_SWORD = itemRef("Bronze Sword");
const OAK_LOG = itemRef("Oak Log");
const IRON_SWORD = itemRef("Iron Sword");

const DETAIL_OVERRIDES: Record<
  string,
  { description?: string; sources?: IndexEdge[]; uses?: IndexEdge[]; cycleGroup?: number }
> = {
  "Copper Ore": {
    description:
      "A soft green-flecked ore found near the surface. Smelting it together with tin produces bronze, the backbone of every starting smithy.",
    sources: [
      {
        role: "produces",
        source: actionRef("Mining: Copper Ore"),
        target: COPPER_ORE,
        skill: SKILL.mining,
        quantity: 1,
        requirement: "Mining level 1",
      },
      {
        role: "drops",
        source: enemyRef("Copper Golem"),
        target: COPPER_ORE,
        quantity: 1,
        chance: 0.42,
        requirement: "Combat level 5",
      },
      {
        role: "drops",
        source: enemyRef("Cave Bat"),
        target: COPPER_ORE,
        quantity: 2,
        chance: 0.18,
        requirement: "Combat level 3",
      },
      {
        role: "sells",
        source: shopRef("Dwarven Merchant"),
        target: COPPER_ORE,
        quantity: 5,
        requirement: "15 Coins",
      },
    ],
    uses: [
      {
        role: "consumes",
        source: actionRef("Smithing: Bronze Bar"),
        target: COPPER_ORE,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 1",
      },
      {
        role: "consumes",
        source: actionRef("Crafting: Copper Ring"),
        target: COPPER_ORE,
        skill: SKILL.crafting,
        quantity: 2,
        requirement: "Crafting level 3",
      },
      {
        role: "requires",
        source: actionRef("Smithing: Bronze Sword"),
        target: COPPER_ORE,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 5",
      },
    ],
  },
  "Bronze Bar": {
    description:
      "Copper and tin fused in a furnace. Bronze bars feed the first tier of smithing recipes, and leftover bars can be melted back into ore with the right furnace upgrade.",
    cycleGroup: 3,
    sources: [
      {
        role: "produces",
        source: actionRef("Smithing: Bronze Bar"),
        target: BRONZE_BAR,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 1",
      },
      {
        role: "drops",
        source: enemyRef("Bronze Golem"),
        target: BRONZE_BAR,
        quantity: 1,
        chance: 0.12,
        requirement: "Combat level 18",
      },
    ],
    uses: [
      {
        role: "consumes",
        source: actionRef("Smithing: Bronze Sword"),
        target: BRONZE_BAR,
        skill: SKILL.smithing,
        quantity: 2,
        requirement: "Smithing level 5",
      },
      {
        role: "consumes",
        source: actionRef("Smithing: Bronze Helmet"),
        target: BRONZE_BAR,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 4",
      },
      {
        role: "consumes",
        source: actionRef("Smithing: Bronze Dagger"),
        target: BRONZE_BAR,
        skill: SKILL.smithing,
        quantity: 1,
        chance: 0.9,
        requirement: "Smithing level 2",
      },
      {
        role: "other",
        source: actionRef("Furnace: Recycle Bronze"),
        target: BRONZE_BAR,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Returns 1 Copper Ore and 1 Tin Ore",
      },
    ],
  },
  "Bronze Sword": {
    description:
      "A dependable starter blade. Slow to swing, but cheap enough that losing one to a goblin is only a minor setback.",
    sources: [
      {
        role: "produces",
        source: actionRef("Smithing: Bronze Sword"),
        target: BRONZE_SWORD,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 5",
      },
      {
        role: "drops",
        source: enemyRef("Goblin Raider"),
        target: BRONZE_SWORD,
        quantity: 1,
        chance: 0.05,
        requirement: "Combat level 12",
      },
      {
        role: "sells",
        source: shopRef("Bronze Merchant"),
        target: BRONZE_SWORD,
        quantity: 1,
        requirement: "240 Coins",
      },
    ],
    uses: [
      {
        role: "equips",
        source: BRONZE_SWORD,
        target: slotRef("Weapon"),
        quantity: 1,
        requirement: "Weapon slot",
      },
      {
        role: "consumes",
        source: actionRef("Combat: Goblin"),
        target: BRONZE_SWORD,
        skill: SKILL.combat,
        quantity: 1,
        requirement: "Attack level 1",
      },
    ],
  },
  "Oak Log": {
    description:
      "A sturdy log from the oak groves east of the starting village. Burns well, fletches better.",
    sources: [
      {
        role: "produces",
        source: actionRef("Woodcutting: Oak Log"),
        target: OAK_LOG,
        skill: SKILL.woodcutting,
        quantity: 1,
        requirement: "Woodcutting level 1",
      },
      {
        role: "drops",
        source: enemyRef("Treant Sapling"),
        target: OAK_LOG,
        quantity: 3,
        chance: 0.35,
        requirement: "Combat level 8",
      },
      {
        role: "sells",
        source: shopRef("Forester's Camp"),
        target: OAK_LOG,
        quantity: 10,
        requirement: "40 Coins",
      },
    ],
    uses: [
      {
        role: "consumes",
        source: actionRef("Fletching: Oak Shortbow"),
        target: OAK_LOG,
        skill: SKILL.fletching,
        quantity: 2,
        requirement: "Fletching level 4",
      },
      {
        role: "consumes",
        source: actionRef("Crafting: Oak Shield"),
        target: OAK_LOG,
        skill: SKILL.crafting,
        quantity: 3,
        requirement: "Crafting level 6",
      },
      {
        role: "consumes",
        source: actionRef("Firemaking: Oak Log"),
        target: OAK_LOG,
        skill: skillRef("Firemaking"),
        quantity: 1,
        requirement: "Firemaking level 1",
      },
    ],
  },
  "Iron Sword": {
    description:
      "Heavier than bronze, and noticeably less forgiving of a missed swing. A common first upgrade for anyone who survives the copper mines.",
    sources: [
      {
        role: "produces",
        source: actionRef("Smithing: Iron Sword"),
        target: IRON_SWORD,
        skill: SKILL.smithing,
        quantity: 1,
        requirement: "Smithing level 18",
      },
      {
        role: "drops",
        source: enemyRef("Iron Sentinel"),
        target: IRON_SWORD,
        quantity: 1,
        chance: 0.04,
        requirement: "Combat level 35",
      },
    ],
    uses: [
      {
        role: "equips",
        source: IRON_SWORD,
        target: slotRef("Weapon"),
        quantity: 1,
        requirement: "Weapon slot",
      },
      {
        role: "other",
        source: actionRef("Combat: Moss Giant"),
        target: IRON_SWORD,
        skill: SKILL.combat,
        quantity: 1,
        requirement: "Attack level 20",
      },
    ],
  },
  "Small Healing Potion": {
    description:
      "A bitter herbal draught that restores a small amount of health. Brewed in batches; drink one before every fight you expect to lose.",
    sources: [
      {
        role: "produces",
        source: actionRef("Herblore: Small Healing Potion"),
        target: itemRef("Small Healing Potion"),
        skill: SKILL.herblore,
        quantity: 1,
        requirement: "Herblore level 3",
      },
      {
        role: "drops",
        source: enemyRef("Goblin Shaman"),
        target: itemRef("Small Healing Potion"),
        quantity: 1,
        chance: 0.24,
        requirement: "Combat level 15",
      },
    ],
    uses: [
      {
        role: "consumes",
        source: actionRef("Combat: Goblin Raider"),
        target: itemRef("Small Healing Potion"),
        skill: SKILL.combat,
        quantity: 1,
        requirement: "Consumable slot",
      },
      {
        role: "consumes",
        source: actionRef("Combat: Cave Bat"),
        target: itemRef("Small Healing Potion"),
        skill: SKILL.combat,
        quantity: 1,
        requirement: "Consumable slot",
      },
    ],
  },
};

const CATEGORY_SKILL: Record<string, ObjectRef> = {
  Ores: SKILL.mining,
  Bars: SKILL.smithing,
  Logs: SKILL.woodcutting,
  Weapons: SKILL.smithing,
  Armour: SKILL.smithing,
  Ammo: SKILL.fletching,
  Jewellery: SKILL.crafting,
  Potions: SKILL.herblore,
  Food: SKILL.cooking,
  Herbs: SKILL.farming,
  Runes: SKILL.runecrafting,
  Gems: SKILL.mining,
  Misc: SKILL.crafting,
};

const ENEMIES = [
  "Goblin",
  "Goblin Raider",
  "Moss Giant",
  "Cave Bat",
  "Iron Sentinel",
  "Frost Wisp",
  "Sand Wurm",
  "Bone Archer",
];

const SHOPS = ["General Store", "Dwarven Merchant", "Forester's Camp", "Travelling Alchemist"];

const USED_IN_PRODUCTS = [
  "Bronze Sword",
  "Iron Helmet",
  "Oak Shortbow",
  "Small Healing Potion",
  "Copper Ring",
  "Iron Shield",
  "Steel Bar",
  "Maple Log",
];

function hashString(value: string): number {
  let hash = 2166136261;
  for (let index = 0; index < value.length; index += 1) {
    hash = Math.imul(hash ^ value.charCodeAt(index), 16777619);
  }
  return hash >>> 0;
}

function generatedDescription(item: ItemSummary): string {
  const templates: Record<string, string> = {
    Ores: "Raw ore pulled from a shallow seam. Needs a furnace before it is good for anything but selling.",
    Bars: "A refined bar, still warm from the forge. Most of the early crafting tree flows through stock like this.",
    Logs: "Seasoned timber. Useful for fletching, firemaking, and the occasional improvised club.",
    Weapons: "A serviceable weapon. The balance is acceptable, the edge is honest, and the price is right.",
    Armour: "Layered protection that trades a little speed for a lot of survival.",
    Ammo: "Cheap, light, and consumed by the handful. Buy them in bulk.",
    Jewellery: "Small enough to carry, valuable enough to keep away from goblins.",
    Potions: "A stoppered vial of something herbal and faintly alarming.",
    Food: "Edible, mostly. Restores a little health between fights.",
    Herbs: "A fragrant herb used in potions and, in a pinch, as seasoning.",
    Runes: "A rune humming with stored magic. Handle with care.",
    Gems: "A cut stone with a pleasant shine and a surprisingly high sell price.",
    Misc: "A curious trinket of uncertain origin. Someone, somewhere, wants it.",
  };
  return (
    templates[item.category] ??
    "An item recovered from the wilds. Its full history has not been indexed yet."
  );
}

function generatedSources(item: ItemSummary): IndexEdge[] {
  const hash = hashString(item.id);
  const skill = CATEGORY_SKILL[item.category] ?? SKILL.crafting;
  const enemy = ENEMIES[hash % ENEMIES.length];
  const shop = SHOPS[(hash >>> 3) % SHOPS.length];
  const level = 1 + (hash % 70);

  const edges: IndexEdge[] = [
    {
      role: "produces",
      source: actionRef(`${skill.name}: ${item.name}`),
      target: item,
      skill,
      quantity: 1,
      requirement: `${skill.name} level ${level}`,
    },
    {
      role: "drops",
      source: enemyRef(enemy),
      target: item,
      quantity: 1 + (hash % 3),
      chance: 0.03 + ((hash >>> 5) % 60) / 100,
      requirement: `Combat level ${5 + ((hash >>> 7) % 80)}`,
    },
    {
      role: "sells",
      source: shopRef(shop),
      target: item,
      quantity: 1,
      requirement: `${item.sellsFor ? item.sellsFor.amount * 2 : 50} Coins`,
    },
  ];

  if (item.category === "Food" || item.category === "Herbs") {
    edges.push({
      role: "produces",
      source: actionRef(`${SKILL.farming.name}: ${item.name}`),
      target: item,
      skill: SKILL.farming,
      quantity: 2,
      requirement: "Farming level 10",
    });
  }

  return edges;
}

function generatedUses(item: ItemSummary): IndexEdge[] {
  const hash = hashString(item.id);
  const skill = CATEGORY_SKILL[item.category] ?? SKILL.crafting;
  const productName = USED_IN_PRODUCTS[(hash >>> 2) % USED_IN_PRODUCTS.length];

  const edges: IndexEdge[] = [
    {
      role: "consumes",
      source: actionRef(`${skill.name}: ${productName}`),
      target: item,
      skill,
      quantity: 1 + (hash % 4),
      requirement: `${skill.name} level ${5 + (hash % 60)}`,
    },
    {
      role: "requires",
      source: actionRef(`Crafting: ${item.name} Token`),
      target: item,
      skill: SKILL.crafting,
      quantity: 1,
      requirement: `Crafting level ${3 + ((hash >>> 4) % 50)}`,
    },
  ];

  if (["Weapons", "Armour", "Jewellery", "Ammo"].includes(item.category)) {
    const slotName = item.category === "Weapons" ? "Weapon" : item.category === "Ammo" ? "Quiver" : "Body";
    edges.push({
      role: "equips",
      source: item,
      target: slotRef(slotName),
      quantity: 1,
      requirement: `${slotName} slot`,
    });
  }

  if (item.category === "Potions" || item.category === "Food") {
    edges.push({
      role: "consumes",
      source: actionRef(`Combat: ${ENEMIES[(hash >>> 6) % ENEMIES.length]}`),
      target: item,
      skill: SKILL.combat,
      quantity: 1,
      requirement: "Consumable slot",
    });
  }

  return edges;
}

export function getItemDetail(item: ItemSummary): ItemDetail {
  const override = DETAIL_OVERRIDES[item.name];
  return {
    ...item,
    description: override?.description ?? generatedDescription(item),
    sources: override?.sources ?? generatedSources(item),
    uses: override?.uses ?? generatedUses(item),
    cycleGroup: override?.cycleGroup,
  };
}

export { SKILL as mockSkills };
