// SPDX-License-Identifier: MIT
/**
 * The "What's new" popup shown at app start. Keep each entry short and written for players.
 *
 * Prepend new notes to RELEASE_NOTES. The first entry opens by default and controls "Don't show again".
 * Leave the list unchanged for a release with no new notes.
 */
export interface WhatsNewSection {
  heading?: string;
  intro?: string;
  items?: string[];
  tone?: "hotfix" | "feature";
  details?: { summary: string; paragraphs: [heading: string, text: string][] };
}

export interface WhatsNew {
  /** Identity of these notes (usually the release they ship with). Changing it shows the popup again. */
  version: string;
  title?: string;
  /** Optional paragraphs under the title. Use blank lines and **bold**. */
  intro?: string;
  sections: WhatsNewSection[];
}

const v113: WhatsNew = {
  version: "1.1.3",
  title: "Faster loadout searches",
  sections: [
    {
      heading: "Faster & Smarter",
      items: [
        "Loadout searches got a lot faster.",
        "Combat sim's best loadout finder now shows more accurate and more relevant loadouts.",
        "Stable Planner now uses new search engine when it need to look for loadouts.",
      ],
    },
    {
      heading: "",
      tone: "hotfix",
      items: [
        "Beta Planer still uses old loadout finder engine.",
      ],
    },
  ],
};

const v112: WhatsNew = {
  version: "1.1.2",
  title: "GP goals and quest guides",
  sections: [
    {
      heading: "GP goals in the Stable Planner",
      tone: "feature",
      items: [
        "Choose “Do an action” and switch to “Until I earn N GP”. The estimate includes GP drops and planned sales, minus shop costs.",
        "Turn “Count bank” on to reach a total balance, or off to earn the full amount from scratch.",
        "Set “Sell by default” in Item lists, then adjust what to sell for each activity in Tree view. The Planner keeps supplies you’ll need later.",
        "“Ready to sell” means your loot can cover the remaining GP. Sell it yourself in the game.",
      ],
    },
    {
      heading: "Quicker setup",
      items: [
        "New goals and targets in Stable open for editing right away. The controls stay in place while the plan updates.",
        "Search by name or browse icons to choose skills, actions and items. Both planners show your bank counts in the item picker.",
        "In Stable’s Item lists, filter by name, source or bank stock and add or remove all matching items at once.",
      ],
    },
    {
      heading: "More detail in the Quests tab",
      tone: "feature",
      items: [
        "Choose “Show guide” on any quest to see the skill levels you need and what to do step by step, including what to equip on your toolbelt.",
        "Follow the list or graph to see how to get each item and which earlier quests you need to complete. Hide the task list for more room.",
        "Select an item in the guide to compare all its available sources.",
        "Select a blocker in the Quests tab to jump straight to the requirement you need to meet.",
      ],
    },
    {
      heading: "Simulator fix",
      tone: "hotfix",
      items: [
        "The Thieving and Hunting setup panels now fit without horizontal scrolling, even with long target names.",
      ],
    },
  ],
};

const v111: WhatsNew = {
  version: "1.1.1",
  title: "A note on the new Planner",
  intro: `I apologize for shipping the new Planner before it was ready. In trying to expand its capabilities, I overlooked the simplicity and usability that many of you valued in the original.

With **v1.1.1**, the original Planner is back, and the new Planner will remain available as an opt-in Beta. Both operate independently, with an option to transfer plans from the original to the Beta.

Thank you for your honest feedback, patience, and support. I hope this strikes a better balance between preserving what already worked and exploring new possibilities.`,
  sections: [],
};

const v110: WhatsNew = {
  version: "1.1.0",
  sections: [
    {
      heading: "Planner fixes and refinements",
      tone: "hotfix",
      items: [
        "The Planner runs faster. For the quickest estimate, turn off “Compare skilling upgrades” to use your current setup.",
        "UI was polished to become much more comfy, friendly and less ambiguous to use.",
        "Resolved cases when planner oscillated, repeatedly gathering and crafting same thing in minor batches",
      ],
    },
    {
      heading: "New diagnostic export for bug reports",
      tone: "feature",
      intro:
        "Choose “Report a bug…” in Plan options or below the sidebar themes. You can attach the encrypted ZIP to a GitHub issue. Nothing is sent automatically.",
      details: {
        summary: "What it shares & how it works",
        paragraphs: [
          ["Why your save helps",
            "The hardest part of reproducing a Planner issue is matching your starting point. A stack of bars in your bank can let the Planner skip mining and smelting. Your levels, gear and unlocks also affect which routes it tries and how long the search takes."],
          ["Your full save is optional",
            "It’s off by default. Replaying a calculation requires its inputs (request.json) and the exact save it used (save.bin). That file includes your character’s name, ID, bank and all other saved data. You can leave it out and still send useful timings or errors."],
          ["System and versions",
            "The environment.json file lists the app, game and .NET versions, operating system, processor architecture, logical processor count and available memory. It allows the developer to create a sandbox for testing that matches your environment as closely as possible."],
          ["Calculation and plans",
            "Choose one of your last three calculations or skip this part. You can include phase timings and memory use (performance.json), the result (result.json) or an error (errors.log). Inputs and results can reveal progress or inventory even without a save. You can also include your draft or selected saved plans (plans.json)."],
          ["Who can decrypt the report?",
            "Only the developer has the private key needed to decrypt the report. That key has never been on GitHub and will never be published there. The app contains only the public key, which can encrypt reports but cannot decrypt them."],
          ["Review and share",
            "Open “Review files” to inspect each file and uncheck anything you want to leave out. The app encrypts the selected files and saves a ZIP on your device. To share it, attach the ZIP manually to your GitHub issue. “Copy GitHub summary” copies only the text of report.md. Anyone can read what you paste into a public issue."],
        ],
      },
    },
    {
      heading: "Build your plan",
      items: [
        "Name and save a plan before calculating. Select the plan name to switch between saved plans and drafts.",
        "Search for actions by name or category. The list shows the level you need for each one.",
        "Choose a Mastery Guild rank as a goal and let the Planner find a route across tasks.",
        "In Compare activities, you can now change one step while leaving the rest of the goal open to other activities.",
      ],
    },
    {
      heading: "Follow along",
      items: [
        "Dawnline now tracks the whole plan behind the cat. Move it back into the plan or turn it off in Plan options → Layout.",
        "Open Progress to see what changed on your latest save. Small differences no longer replay the animation.",
      ],
    },
  ],
};

const v100: WhatsNew = {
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

export const RELEASE_NOTES = [v113, v112, v111, v110, v100] as const;
const latest = RELEASE_NOTES[0];
const SEEN_KEY = "melvor-calc.whatsNewHidden";

/** True unless the player ticked "Don't show again" for the current notes. */
export function shouldShowWhatsNew(): boolean {
  try {
    return localStorage.getItem(SEEN_KEY) !== latest.version;
  } catch {
    return true;
  }
}

export function saveWhatsNewHidden(hidden: boolean) {
  try {
    if (hidden) localStorage.setItem(SEEN_KEY, latest.version);
    else localStorage.removeItem(SEEN_KEY);
  } catch {
    /* storage unavailable: shows again next start */
  }
}
