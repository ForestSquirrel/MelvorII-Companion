/**
 * The "What's new" popup shown at app start. Written by hand: keep it short, for players, not a commit log.
 *
 * Bump `version` when you write notes for a new release: everyone who ticked "Don't show again" sees the popup once
 * more. Leave it unchanged for a release with nothing worth telling and the popup stays quiet.
 */
export interface WhatsNewSection {
  heading?: string;
  items: string[];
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
  version: "0.5.1",
  title: "Planner bugfixes & smarter fights planning",
  intro: "The Planner now counts what a fight really uses, and uses what's already in your bank.",
  sections: [
    {
      heading: "Planner",
      items: [
        "Combat level goals list their food, ammo, runes and potions, and bank their drops.",
        "Food comes from your bank first (any food that lasts at least an hour of the fight); the rest is made as the food that takes the least time per HP healed. No more fishing Glowfin with a bank full of pies.",
        "When your bank is short of a loadout's ammo, runes or potions, the Planner also tries a loadout using what you have, and keeps whichever finishes sooner.",
        "Fallen Stars, Golden Fallen Stars and Meteorite Ore use their Sightings Logs (from your bank and Mining toolbelt) instead of looking locked.",
        "Ranged and Magic mastery kill tasks are fought with Ranged or Magic, not melee.",
        "New goal: Strength “deal at least X damage in a single hit” tasks.",
        "A fight is no longer dropped because one of its supplies can't be made: that supply goes to the shopping list.",
      ],
    },
    {
      heading: "Also new",
      items: [
        "Theme: Heavenly flame, with jade fire, gold seals and borders that glow and move.",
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
