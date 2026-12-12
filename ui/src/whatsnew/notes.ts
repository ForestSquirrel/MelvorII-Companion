/**
 * The "What's new" popup shown at app start. Written by hand: keep it short, for players, not a commit log.
 *
 * Bump `version` when you write notes for a new release: everyone who ticked "Don't show again" sees the popup once
 * more. Leave it unchanged for a release with nothing worth telling and the popup stays quiet.
 */
export interface WhatsNewSection {
  heading?: string;
  items: string[];
  /** "hotfix": highlighted, for a fix shipped on top of the notes of the last release. */
  tone?: "hotfix";
}

export interface WhatsNew {
  /** Identity of these notes (usually the release they ship with). Changing it shows the popup again. */
  version: string;
  title: string;
  /** Optional line under the title. */
  intro?: string;
  sections: WhatsNewSection[];
}

export const WHATS_NEW: WhatsNew = {
  version: "0.6.0",
  title: "",
  intro: "",
  sections: [
    {
      heading: "UI",
      items: [
        "Simulators → Spent / lost: a consumable that runs out mid-run (potions, food, runes, ammo, tools, bait) now shows when it ran out, and its per-hour rate counts only the time it lasted instead of the whole run.",
      ],
    },
    {
      heading: "Hotfix · Dark areas",
      tone: "hotfix",
      items: [
        "Fixed Best loadout offering 0 kills/h loadouts in dark areas such as Dreary Barrens: it now combines enough light sources (lanterns, Glowstone Rings, jars) to hit, and a loadout that can't get a kill is never suggested.",
      ],
    },
  ],
};

const SEEN_KEY = "melvor-calc.whatsNewHidden";

/** True unless the player ticked "Don't show again" for the current notes. */
export function shouldShowWhatsNew(): boolean {
  try {
    return localStorage.getItem(SEEN_KEY) !== WHATS_NEW.version;
  } catch {
    return true;
  }
}

export function saveWhatsNewHidden(hidden: boolean) {
  try {
    if (hidden) localStorage.setItem(SEEN_KEY, WHATS_NEW.version);
    else localStorage.removeItem(SEEN_KEY);
  } catch {
    /* storage unavailable: shows again next start */
  }
}
