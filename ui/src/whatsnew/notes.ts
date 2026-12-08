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
  version: "0.5.0",
  title: "Planner v2",
  intro: "The Planner now knows the shop, Farming, Ranching, Agility techniques and combat mastery tasks.",
  sections: [
    {
      heading: "Planner",
      items: [
        "More item sources: shop purchases (with their requirements and costs), chests and geodes, item upgrades.",
        "Farming and Ranching run alongside the plan: plots and pastures produce from the start, and steps only wait when needed. Set your plots and compost under “Farming & ranching”; ranching food, treats and maintenance are listed under the plan.",
        "Agility: plan technique levels and course completions; Agility mastery tasks become goals.",
        "Combat mastery kill/damage tasks become fights; potions, food and ammo can be planned as steps.",
        "Level goals use your bank and make their inputs as they go; potions are only used when they pay off.",
        "Item lists: a whitelist (free items) and a blacklist (ignored items).",
      ],
    },
    {
      heading: "Also new",
      items: [
        "UI scale: Normal, Big or Extra large, in the sidebar above the themes.",
        "Items: an “In bank only” toggle shows just what your save's bank holds (empty placeholders don't count).",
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
