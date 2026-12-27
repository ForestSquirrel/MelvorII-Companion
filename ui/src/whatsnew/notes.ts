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
  version: "0.7.3",
  title: "Linux, game 0.11.9 and a clearer Planner",
  sections: [
    {
      heading: "0.7.3: Combat optimizations",
      tone: "hotfix",
      items: ["Combat now computes faster: 1.6× to more than 5×, depending on what you are simulating."],
    },
    {
      heading: "0.7.2: Slayer masters",
      tone: "hotfix",
      items: [
        'New Combat sim tab: what you get by picking a Slayer master and taking whatever tasks it gives while AFK, with no rerolling. "Find loadouts" on a master searches the best loadout for Melee, Ranged and Magic, each with and without prayers and with and without consumable utility items. It uses items you own, always on task, and never a potion.',
        "Rates are averaged the way the game hands out tasks: every enemy the master can give (blocked ones left out) gets as many kills, each fought in its own area.",
        "Each loadout shows XP per hour for every combat skill (Slayer and Prayer included), GP, Slayer coins, food and food upkeep, prayer points, ammo, runes and consumables, and the enemies' max hit. Open a row for the gear and each enemy's share.",
      ],
    },
    {
      heading: "0.7.2: Planner fixes",
      tone: "hotfix",
      items: [
        "Level goals no longer make too many inputs when those inputs also train the skill (Adamantite Bars for Smithing): their XP now counts on every level, so nothing is left over when the plan switches to another action.",
        "Steps are grouped correctly when an input step uses what its level step makes on the way: Ironsteel Spikes now come after the bars, not in Gather.",
        "Such a step now says where those inputs come from and what to run first.",
        "Materials help: the counts are averages that already include preservation and double-item chances.",
        "Steps now show the currency their actions earn: prayer points from burning blessed logs and cores, GP from Thieving.",
        'The "with chosen actions" list opens full size instead of a tiny scrolling box inside the goal settings.',
      ],
    },
    {
      heading: "0.7.2: Money making",
      tone: "hotfix",
      items: ["Full chain is now the default mode for Money making."],
    },
    {
      heading: "0.7.1: Updates",
      tone: "hotfix",
      items: [
        'Linux: the AppImage now updates itself. "Update automatically" downloads the new version, checks it and restarts into it.',
        "Windows: updates now run inside the app with a progress bar, with no terminal window.",
        "Both keep your current version next to the app until the new one starts, and put it back if the new one doesn't.",
        "Takes effect from the next update after this one.",
      ],
    },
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
      heading: "Planner",
      items: [
        "A step that switches actions (a level goal) lists each one in order: its levels, actions, time, why the plan switches there (an action unlocks, the bank's stock runs short…), and what it uses and makes.",
        'Long "uses" and "makes" lists show the biggest few, the rest one click away.',
        "New goal: kill an enemy N times.",
        "Plan options: loadout searches can keep to non-consumable toolbelt items, and leave out prayers or the imbuement.",
        "Actions that make two things you need (a Steam Rune Pack's Fire and Water Runes) are now counted for both, so they get picked when faster.",
        "Rare enemy drops: the plan counts kills by the real drop rate (a 1 in 3,001 map no longer plans a few hundred kills).",
      ],
    },
    {
      heading: "Combat sim",
      items: [
        'Where to train follows "non-consumable toolbelt items only", like Find the best loadout.',
      ],
    },
    {
      heading: "Masteries",
      items: [
        '"Equip it to complete" only shows for items you can equip; otherwise the task says what the item still needs.',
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
