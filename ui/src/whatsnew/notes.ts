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
  title: "The Planner plays out your options",
  intro:
    "The new world model starts from your save and simulates different ways to reach your goal. It gathers supplies, earns XP and tries new actions as they unlock. The Planner compares finish times and shows you the best route it finds, step by step.",
  sections: [
    {
      heading: "Which route gets you there sooner?",
      items: [
        "Keep chopping or get a better axe first? An upgrade that pays off over five levels could slow you down if you only need one.",
        "A Smithing recipe with lower XP per hour can win if you already have the bars and the faster recipe sends you back to the mines.",
      ],
    },
    {
      heading: "Try it on your save",
      items: [
        "Use Add goal → One-off question to preview a Guild task, pet hunt or Slayer assignment without interrupting your plan.",
        "Pick a source in Tree or check supplies in Materials. Explore → Future bank shows what carries over to your next goal.",
        "Adjust Luck to plan for extra kills and supplies. Got the drop early? Following updates your steps when the game saves.",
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
