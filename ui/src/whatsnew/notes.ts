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
  version: "0.7.0",
  title: "Linux, and game 0.11.9",
  sections: [
    {
      heading: "Linux",
      items: [
        "MelvorII Companion now runs on Linux as an AppImage. It finds the game and saves for native and Flatpak Steam, and adds itself to your app menu.",
      ],
    },
    {
      heading: "Game 0.11.9",
      items: [
        "Reads the new save format (version 34).",
        "Evasion charms are now used up only when the enemy attacks in their matching style, as in the game.",
      ],
    },
    {
      heading: "Look",
      items: ["Drop-down lists and checkboxes follow your theme."],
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
