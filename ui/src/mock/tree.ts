// SPDX-License-Identifier: MIT
import type { AcquisitionNode, ObjectRef } from "../api/types";
import { skillRef } from "./itemDetail";
import { itemRef } from "./items";

function actionRef(name: string, type = "Action"): ObjectRef {
  return {
    id: `MelvorBase:Tree${type}${name.replace(/[^A-Za-z0-9]/g, "")}`,
    type,
    name,
    icon: `Assets/Actions/${name.replace(/[^A-Za-z0-9]/g, "")}.png`,
  };
}

const bronzeSword = itemRef("Bronze Sword");
const bronzeBar = itemRef("Bronze Bar");
const copperOre = itemRef("Copper Ore");
const tinOre = itemRef("Tin Ore");
const oakLog = itemRef("Oak Log");

/**
 * Mock acquisition tree: bronze sword -> bronze bar -> copper ore -> mining,
 * with a cycle link back to copper ore and a "see above" link for oak logs.
 * Five levels deep, three distinct item branches.
 */
export const acquisitionTree: AcquisitionNode = {
  kind: "item",
  key: "root-bronze-sword",
  ref: bronzeSword,
  quantity: 1,
  owned: 3,
  children: [
    {
      kind: "action",
      key: "action-smith-bronze-sword",
      ref: actionRef("Smithing: Bronze Sword"),
      skill: skillRef("Smithing"),
      requirement: "Smithing level 5",
      children: [
        {
          kind: "item",
          key: "item-bronze-bar",
          ref: bronzeBar,
          quantity: 2,
          owned: 64,
          children: [
            {
              kind: "action",
              key: "action-smith-bronze-bar",
              ref: actionRef("Smithing: Bronze Bar"),
              skill: skillRef("Smithing"),
              requirement: "Smithing level 1",
              children: [
                {
                  kind: "item",
                  key: "item-copper-ore",
                  ref: copperOre,
                  quantity: 1,
                  owned: 420,
                  children: [
                    {
                      kind: "action",
                      key: "action-mine-copper-ore",
                      ref: actionRef("Mining: Copper Ore"),
                      skill: skillRef("Mining"),
                      requirement: "Mining level 1",
                      children: [
                        {
                          kind: "cycle",
                          key: "cycle-copper-ore",
                          ref: copperOre,
                        },
                      ],
                    },
                  ],
                },
                {
                  kind: "item",
                  key: "item-tin-ore",
                  ref: tinOre,
                  quantity: 1,
                  owned: 180,
                  children: [
                    {
                      kind: "action",
                      key: "action-mine-tin-ore",
                      ref: actionRef("Mining: Tin Ore"),
                      skill: skillRef("Mining"),
                      requirement: "Mining level 2",
                      children: [],
                    },
                  ],
                },
              ],
            },
          ],
        },
        {
          kind: "item",
          key: "item-oak-log",
          ref: oakLog,
          quantity: 1,
          owned: 233,
          children: [
            {
              kind: "action",
              key: "action-chop-oak-log",
              ref: actionRef("Woodcutting: Oak Log"),
              skill: skillRef("Woodcutting"),
              requirement: "Woodcutting level 1",
              children: [
                {
                  kind: "seeAbove",
                  key: "seeabove-oak-log",
                  ref: oakLog,
                },
              ],
            },
          ],
        },
      ],
    },
    {
      kind: "action",
      key: "action-shop-bronze-sword",
      ref: actionRef("Shop: Bronze Merchant", "Shop"),
      requirement: "240 Coins",
      children: [
        {
          kind: "cycle",
          key: "cycle-bronze-sword",
          ref: bronzeSword,
        },
      ],
    },
  ],
};

export const acquisitionTreeRootName = bronzeSword.name;

export function countTreeNodes(node: AcquisitionNode): number {
  if (node.kind !== "item" && node.kind !== "action" && node.kind !== "group") return 1;
  return 1 + (node.children ?? []).reduce((total: number, child) => total + countTreeNodes(child), 0);
}
