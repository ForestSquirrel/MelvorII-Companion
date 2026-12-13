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
  version: "0.6.3",
  title: "A new Planner",
  intro:
    "The Planner is rebuilt around goals: each one gets its own tab, an Overview adds them all up, and progress now follows your save without re-planning behind your back.",
  sections: [
    {
      heading: "Planner",
      items: [
        "Goal tabs: every goal gets a tab with its own colour, name and progress line. Drag tabs to reorder, mark a goal done, or duplicate it; goals that don't fit go into More ▾. The Overview shows the total time, the order goals run in, the materials they share, the shopping list and levels gained.",
        "Each goal has three views: Steps (a checklist in phases — Gather, Process, Make, Fight, Buy — with the step you're doing now highlighted), Tree (pick how each item is got, see which other goals need it) and Materials.",
        "Progress is measured against the save the plan was made from: items you make stay counted even after a later step uses them up, and bars never go backwards. Levelling up from the plan's own steps no longer re-plans it; Re-plan from here does it when you want.",
        "Combat mastery tasks that fit the same fight (enemy, style and stance) are planned as one fight, its time counted once, with a counter per task. Defence \"evade attacks\" tasks can now be planned too.",
        "Run shared steps first (Plan options): what several goals make is made once, up front, for all of them.",
        "Goal settings per goal (Count bank, Overnight, Fight supplies), and a Layout section in Plan options: the view goals open in, where the Planner opens, phases, side column, compact rows.",
      ],
    },
    {
      heading: "Food",
      items: [
        "New Food tab: every combat food ranked by HP per hour spent making it, counting the whole chain from scratch at your levels (fishing, cooking, every ingredient). HP includes your healing bonuses and food preservation.",
        "From bank: what the food in your bank is worth, how much more you can cook from the ingredients you already have (nothing fished or gathered), how long that takes and which ingredient runs out first.",
        "Combat sim → All enemies has a Food upkeep / h column: the time spent making the best food to replace what one hour of the fight eats.",
      ],
    },
    {
      heading: "Help",
      items: [
        "Help (F1) is rebuilt: instead of a bubble on everything at once, each control gets a small numbered marker; hover or click one to read its tip, with More › for the details.",
        "A help panel on the right explains the screen you're on (what it's for, the ideas behind it) and lists every tip, including ones for things scrolled out of view. Show advanced adds the in-depth ones.",
        "Every hover hint in the app now uses the same card, styled by your theme, and appears on keyboard focus too.",
      ],
    },
    {
      heading: "UI",
      items: [
        "The top bar cat is redrawn and has more to do: it sits, grooms, stretches, yawns and naps when you're away (and while the save isn't synced). Each common skill gets its own pose: hammering at an anvil, stirring a pot, tending a campfire, brewing, whittling, a bow or staff in ranged/magic combat. It takes a short break now and then, and its collar matches your theme.",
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
    {
      heading: "0.6.1 – 0.6.2 · Food sources",
      tone: "hotfix",
      items: [
        "The Food tab no longer takes every ingredient its fastest way (bread stolen instead of baked): a new Sources view says where each one comes from. Cooking cooks what it can, fish are fished, crops farmed (stolen only when you can't farm them), Egg, Milk and Honey come from Ranching, Flour, Sugar and Grain from your bank.",
        "Every row is yours to change: a skill, one action, Free (taken as given) or Not available (from the bank only). Reset to default brings back the default list.",
        "Quick toggles switch everything from Farming or Ranching to fastest, free or not available at once, for the Full chain; From bank always keeps your list.",
        "Ranching now counts your pastures as they are (their animals and care, as the Planner does) instead of a single animal, so dishes with eggs, milk or honey come out far quicker.",
        "From bank has a Crafting only mode: what you can cook from the bank as it is, with nothing planted, grown or ranched. 10 apples in the bank count as 10 apples; apple seeds aren't planted.",
      ],
    },
    {
      heading: "0.6.3 · Game & save folders",
      tone: "hotfix",
      items: [
        "The game is found in more places: wherever Steam itself is installed (not only Program Files), and in SteamLibrary or Steam folders at the root of any drive.",
        "New Game & save folders (sidebar, and Save folder… in the save picker): see where the game and your saves are read from, or set your own folders with Browse…. Leave a field empty to find it automatically.",
        "If the game still can't be found, the tool now opens on that screen and asks for the folders instead of a bare folder dialog, then restarts itself with them.",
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
