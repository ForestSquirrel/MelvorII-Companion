// SPDX-License-Identifier: MIT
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
  version: "1.0.0",
  title: "A Planner that follows your save",
  intro:
    "Got that rare drop on your first kill? Following updates your steps when the game saves. After a break, a recap shows what changed while you were away.",
  sections: [
    {
      heading: "Try a goal",
      items: [
        "Plan your next few levels or a new piece of gear. The new world model carries supplies between goals and counts XP from steps like smelting bars.",
        "Use Add goal → One-off question to preview a Guild task, pet hunt or Slayer assignment without interrupting your plan.",
      ],
    },
    {
      heading: "Compare your options",
      items: [
        "Pick an ingredient’s source in Tree. Check Materials for the stacks you need and Explore → Future bank for what you’ll have left.",
        "See whether an upgrade saves time after you count the work to get it. Adjust Luck to plan for extra kills and supplies.",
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
