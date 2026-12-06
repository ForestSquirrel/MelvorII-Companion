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
  version: "0.4.0",
  title: "The Planner is here",
  intro: "A new tab to line up goals and see how long they take and what they need.",
  sections: [
    {
      heading: "Planner",
      items: [
        "Add goals in order (an item, a skill level, an action count, a kill count) and get the time and resources for each.",
        "Steps view: every goal is broken into the steps it needs, including making its missing inputs first.",
        "Materials ledger and shopping list: what you have, what each step uses, what's still missing.",
        "Combat goals pick the best loadout per enemy and show where to train; enemy drops count as item sources.",
        "Use “+ Plan” on items in other tabs to add them straight to the plan.",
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
