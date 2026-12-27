// SPDX-License-Identifier: MIT
import type { SimAction } from "../../api/types";
import type { IconOption } from "../IconPicker";
import { slayerTaskText } from "./SlayerTaskMark";

/**
 * The Combat sim's enemy (and dungeon) choices for an IconPicker: grouped by area (dungeons first), each area's
 * enemies by combat level, locked ones dimmed, current slayer tasks named. `dungeons: false` leaves dungeons out.
 */
export function enemyPickerOptions(actions: SimAction[], { dungeons = true }: { dungeons?: boolean } = {}): IconOption[] {
  const groups = new Map<string, SimAction[]>();
  for (const a of actions) {
    if (!dungeons && a.group?.startsWith("Dungeons")) continue;
    groups.set(a.group ?? "", [...(groups.get(a.group ?? "") ?? []), a]);
  }
  const ordered = [...groups.entries()].sort(
    (x, y) =>
      Number(!x[0].startsWith("Dungeons")) - Number(!y[0].startsWith("Dungeons")) ||
      Math.min(...x[1].map((a) => a.levelRequired)) - Math.min(...y[1].map((a) => a.levelRequired)),
  );
  return ordered.flatMap(([g, list]) =>
    [...list]
      .sort((a, b) => a.levelRequired - b.levelRequired)
      .map((a) => ({
        id: a.id,
        name: a.name,
        icon: a.icon,
        group: g,
        sub: `combat lvl ${a.levelRequired}${a.unlocked ? "" : " · locked"}${a.slayerTasks?.length ? ` · Slayer task (${slayerTaskText(a.slayerTasks)})` : ""}`,
        dim: !a.unlocked,
      })),
  );
}
