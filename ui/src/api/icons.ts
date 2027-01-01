// SPDX-License-Identifier: MIT
import type { IconPath, ItemRateInfo, PlanQuantity } from "./types";

/** URL the host serves an icon at: any source extension (.png/.svg/.jpg) becomes .webp. */
export function iconUrl(icon: IconPath): string {
  return "/icons/" + icon.replace(/\.[A-Za-z0-9]+$/, ".webp");
}

/** Represent actions without artwork by their largest yield, independent of the order of the drops. */
export function actionIcon(icon: IconPath | undefined, outputs: (ItemRateInfo | PlanQuantity)[]) {
  const artwork = (path?: IconPath) => path && path !== "Assets/Icons/missing_artwork.png";
  if (artwork(icon)) return icon;
  let best: IconPath | undefined;
  let largest = -Infinity;
  for (const output of outputs) {
    const path = output.item.icon;
    if (!path || !artwork(path)) continue;
    const amount = "perHour" in output ? output.perHour : output.quantity;
    if (amount > largest || (amount === largest && best && path < best)) {
      largest = amount;
      best = path;
    }
  }
  return best;
}
