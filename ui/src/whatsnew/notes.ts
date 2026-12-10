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
  version: "0.5.3",
  title: "Smarter Best loadout",
  intro: "Combat sim → Best loadout finds faster loadouts, and its kills/h is now much more accurate.",
  sections: [
    {
      heading: "Hotfix · memory",
      tone: "hotfix",
      items: [
        "Fixed the app slowly eating all your RAM while left in the background with Combat sim → All enemies open: every save the game wrote restarted the whole enemy list, and on slower PCs the abandoned runs piled up. Memory now stays flat.",
      ],
    },
    {
      heading: "Best loadout",
      items: [
        "The engine now screens potential loadouts more thoroughly (armour breaking, ward, special attacks, damage over time) before the precise simulation stage, and your current loadout always competes.",
        "It used to promise up to 10% more kills/h than you'd get on some enemies; now it's within about 1%.",
        "Loadouts are better overall: about 4.5% more kills/h on average, and up to 36% more on some enemies.",
        "Searches are about 2.5× faster thanks to smarter caching.",
        "Searching the same fight twice now gives the same result: a caching bug could make loadouts score slightly differently from one search to the next.",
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
