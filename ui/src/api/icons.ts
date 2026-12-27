// SPDX-License-Identifier: MIT
import type { IconPath } from "./types";

/** URL the host serves an icon at: any source extension (.png/.svg/.jpg) becomes .webp. */
export function iconUrl(icon: IconPath): string {
  return "/icons/" + icon.replace(/\.[A-Za-z0-9]+$/, ".webp");
}
