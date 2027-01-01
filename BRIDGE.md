# BRIDGE.md — the C# ↔ UI bridge

How the React/TypeScript frontend talks to the C# backend. The two sides are deliberately
decoupled: the UI only knows an HTTP/JSON API, never the C# types, and the host only emits JSON
DTOs, never DOM/React.

## Transport

- `Melvor.Host` (`src/Melvor.Host/ToolHost.cs`) runs an ASP.NET Core minimal API bound to
  **`http://127.0.0.1:5177`** (loopback only, never exposed to the network).
- JSON serialization is `System.Text.Json` with **camelCase** property names and **null values
  omitted** (`WhenWritingNull`). Keep DTO property names camelCase-friendly on the C# side
  (`CamelCase` policy handles PascalCase members).
- Two URL namespaces:
  - `/api/*` — JSON endpoints (status, saves, items, enemies, calculators, simulators, combat).
  - `/icons/*` — game icons served from the cache (`webp`), with missing-art fallback to
    `Assets/Icons/missing_artwork.webp`.

## Two run modes

| Mode | UI source | API |
|---|---|---|
| **Development** | Vite dev server (`npm run dev`) in a browser | Vite proxies `/api` and `/icons` to `127.0.0.1:5177` (`ui/vite.config.ts`) |
| **Packaged** | `ui/dist` embedded in `MelvorIICompanion.exe` as resources | Host serves the files itself via `ManifestEmbeddedFileProvider` |

The host detects the mode from `ToolHostOptions.UiFiles` (null in dev, an embedded file provider
in the packaged exe). `src/Melvor.App` builds the embedded provider; `Melvor.Cli` runs the same
host headless with no UI files.

## The contract

- **`ui/src/api/types.ts`** is the single source of truth for the wire shapes. Its comment header
  says it mirrors what Core produces; UI code must `import` these types, never redefine shapes.
- **`src/Melvor.Host/ApiModels.cs`** holds the C# DTO records that serialize to those shapes.
- Keeping the two in sync is manual: when you change one side, update the other, and the
  TypeScript build (`tsc -b`) plus `dotnet build` are the check.

## Request flow

```
React component
  → api.* helper (ui/src/api/client.ts)         // typed fetch wrapper, throws ApiError on non-2xx
  → fetch("/api/...")                            // Vite proxy in dev; same-origin in the exe
  → ToolHost route (MapGet/MapPost/MapPut)       // src/Melvor.Host/ToolHost.cs
  → View (ItemView, EnemyView, CalcView, SimView, CombatView, …)
       reads Core (GameData, ReverseIndex, SaveWatcher, Melvor.Calc) and projects to DTOs
  → JSON (camelCase, null omitted)
  → api.* parses into the types.ts shape
```

The **View objects** in `Melvor.Host` are the seam: they own no state except the dependencies
handed to them in `ToolHost.Build` (`Lookups`, `SaveWatcher`, other views), and each method turns
a domain question into a response DTO.

## Save sync & status

- `SaveWatcher` polls the selected `.sav` (mtime-based; WSL drvfs does not fire inotify) and holds
  the last good read.
- The UI polls `GET /api/status` every 3s (`ui/src/api/useHost.ts`) and reports
  `noSave | selectSave | synced | reading | error`.
- If the host is unreachable on the first poll, the UI falls back to **mock mode** (`ui/src/mock/`)
  so `npm run dev` alone still renders.

### Refetch on save re-read — don't blink

`useGameData().version` is `"<saveId>@<saveReadAt>"`, so it changes on **every save re-read**
(roughly every 10 s while the game is running). Fetches keyed on it
(`useFetch(fetcher, \`thing|${id}|${version}\`)`) refetch each time, and `useFetch` reports
`loading: true` until the new response arrives. **`useFetch` keeps the previous `value` while it
refetches.** If a component hides its content whenever `loading` is true
(`const rows = x.loading ? undefined : x.value`), it flashes "Loading…" for a moment on every save
re-read. This bit the mastery eligible-enemies popup and the Astrology rare-things popup.

How to handle it:

- Render from `value` and ignore `loading` on refetches: `const rows = x.value;`. Show "Loading…" only
  when there is no value yet (`!x.value && !x.error`).
- Only discard the old value when it belongs to a *different* question (another skill, enemy,
  constellation…), not to an older save read. Either make the component per-question (mounted per
  id, like the popups) or check the id, as `MasteriesSection` does with `detail.value?.id === skill`.
- To dim stale content instead, add a class on the existing content (e.g. `CombatPanel` dims only
  when the *request* changed, not when the save was re-read). Don't unmount it.
- Host side: a save re-read that changes nothing combat uses returns the cached result
  (`CombatView` signature). If a response depends on new save state, add it to that signature
  (e.g. the found-items count), or the data will stay stale.

## Endpoints (source of truth: `ToolHost.cs`)

| Method + path | Purpose |
|---|---|
| `GET /api/status` | Sync/version/connection status, plus the active skill/action and combat style (top bar cat) |
| `GET /api/saves`, `PUT /api/saves/selected` | List save slots; select the active save |
| `GET /api/items`, `GET /api/items/{id}`, `GET /api/items/{id}/tree` | Item list, detail, acquisition tree |
| `GET /api/item-stats` | Equipment stats (`StatInfo[]`: id, name, category) for the Items tab's advanced search; the list's `facets` carry the values |
| `GET /api/enemies`, `GET /api/enemies/{id}`, `GET /api/areas` | Enemies and combat areas/dungeons |
| `GET /api/tags`, `GET /api/equipment`, `GET /api/quests` | Tags, gear state, quests. An optional `blockerTarget` links to an item, enemy, dungeon or prerequisite quest. `blockerStep` is the zero-based fallback step. |
| `GET /api/quests/{id}/guide` | Ordered prerequisite quests followed by the selected quest. Unknown or unregistered IDs return 404. |
| `GET /api/calc`, `GET /api/calc/{skill}` | Skilling calculators |
| `GET /api/live` | Live activity |
| `GET /api/money` | Money making. Each row gives direct `rawGp`, `sellGp` and `sells` per hour of the action. `supplyHours` and `supplyGp` fund that hour from scratch. `chainGp` is the net total per hour including supplies, (raw + sold − fees) / (1 + supply hours). When a supply has no repeatable source the net rate is absent and `missing` identifies the input. Full chain compares alternatives per skill and action. Gross tables use the original setup. |
| `GET /api/mastery`, `GET /api/mastery/{skill}` | Mastery Guild tasks, progress and ranks. A task may carry `worldMode` to open Planner v2 by ID. |
| `GET /api/mastery-task/enemies?task=` | Enemies a combat mastery task can be done on (`EligibleEnemy[]`), with their never-found loot |
| `GET /api/astrology` | Astrology nodes per constellation: taken, free points, requirements, time to next point |
| `GET /api/astrology/rare?constellation=` | A constellation's rare things (`SimTarget[]`): expected rate, times seen in the save |
| `POST /api/combat/setup` | The fighting setup |
| `POST /api/combat/all`, `GET /api/combat/all/{id}`, `DELETE /api/combat/all/{id}` | All enemies: the player's stats and one fight per enemy as a background job (`CombatRequest` → `JobStatus<CombatResult>`, one at a time; a new start cancels the running one; progress is fights done of all enemies; a save re-read that changes nothing combat uses finishes at once from the last result), cancel |
| `POST /api/combat/optimize`, `GET /api/combat/optimize/{id}`, `DELETE /api/combat/optimize/{id}` | Best loadout: a background job (`OptimizeRequest` → `JobStatus<OptimizeResult>`, one at a time; a new start cancels the running one), poll its progress (screening, then simulating) and result, cancel |
| `POST /api/combat/sim`, `GET /api/combat/sim/{id}`, `DELETE /api/combat/sim/{id}` | Combat simulation: a background job (`SimRequest` → `JobStatus<SimResult>`; progress from the stop condition: hours, XP to the level, events, food eaten, else the compute-time cap), cancel |
| `POST /api/combat/train`, `GET /api/combat/train/{id}`, `DELETE /api/combat/train/{id}` | Training spots: start a background search (`TrainRequest` → `TrainStatus`, one job at a time; a new start cancels the running one), poll its progress and partial results, cancel |
| `POST /api/plan`, `GET /api/plan/{id}`, `DELETE /api/plan/{id}` | Planner job using `ClassicPlanGoal[]` and `PlanResult`. |
| `GET /api/plan/inputs?skills=&combat=` | Signature of the skills and combat setup used by a Planner result. |
| `GET /api/plan/progress`, `POST /api/plan/progress` | Planner XP and step progress against the supplied baseline. |
| `GET /api/plan/lists/defaults` | Starting item lists for new goal tabs. The whitelist starts empty and the blacklist excludes geode pickaxes. |
| `GET /api/plan/passive-setup` | Farming plot categories, composts and saved Ranching pastures (`PlanPassiveSetup`). |
| `GET /api/plan/mastery-task?task=` | Import the unfinished requirements of a Mastery Guild task as editable plan goals (`PlanTask`). |
| `GET /api/world/skills` | Skills available to Planner v2 with their current XP levels and combat flag (`WorldGoalSkill[]`). |
| `POST /api/world/plan`, `GET /api/world/plan/{id}`, `DELETE /api/world/plan/{id}` | Planner v2 runs one background job at a time (`WorldPlanRequest` → `JobStatus<WorldPlanResult>`). Mode `goal` trains a skill or a group of combat skills to a level, optionally followed by more levels in `then`. Mode `sequence` combines skill levels, techniques, items, actions, enemy fights, combat drops and checklist lines in order. Mode `technique` trains an Agility technique to its level target. Mode `actions` counts one or more named rows. Mode `item` targets owned stock or new finds. Mode `kills` counts kills, HP damage, qualifying hits or evades across one or more eligible enemies, optionally by style or stance. Mode `task` plans a combat Mastery Guild task (`taskId`). Both modes accept another enemy goal (`secondFight`) or Guild task (`secondTaskId`). Mode `skilltask` plans one skilling, combat level, Slayer assignment, Prayer loot, equipment, Astrology node, sighting, Hunting journal, skill pet or passive production Guild task by ID. Mode `drops` collects `quantity` more of `item` from fights. Mode `slayer` follows a master’s assignments toward a completion count, coin balance or level. The result gives the next step and its end event, a comparison with the default plan, choices with hours saved, alternatives, confidence and any reason the goal is out of reach. Upgrade actions can buy a shop upgrade, equip gear, unlock an Astrology node or earn a Guild rank. Totals include time spent getting supplies, studying and completing tasks. Mode `advance` ranks skills by hours saved over the next `hours` on reference goals. The generated list covers skilling. Supply `goals` to include combat training. `freeInputs` makes inputs free. The server ignores the retired `awayHours` field. DTOs live in `WorldView.cs` |
| `GET /api/world/combat-tasks?withTaskId=` | Unfinished combat Mastery Guild tasks for the current save (`WorldGuildTask[]`). Each entry includes its skill, category, points, requirements, progress, accessible enemy count, search limit and any reason the planner cannot run it. The optional first ID adds `commonEnemies` for other available tasks. |
| `GET /api/world/skill-tasks` | Unfinished skilling, combat level, Slayer assignment, Prayer loot, equipment, Astrology node, sighting and Hunting journal Guild tasks with saved progress and counting rules (`WorldSkillTask[]`). |
| `GET /api/world/slayer` | Active assignments at unlocked Slayer masters, current Slayer level and coin balance (`WorldAssignments`). The picker and forecast DTOs live in `WorldView.Slayer.cs`. |
| `GET /api/world/sources?item=` | [Item sources](#planner-item-sources) with stable Planner keys, access and lock reasons for the current save (`WorldItemSource[]`). |
| `GET /api/world/drops` | Potential combat drops (`ObjectRef[]`) from enemy drop tables, sorted by name. This picker uses game data only. The plan checks access and actual yield. |
| `GET /api/world/goals` | Advance mode's generated reference goals for the current save (`WorldRefGoalResult[]`) |
| `POST /api/world/track/note/{id}` | Check off the current reminder with its `noteId`. Returns the updated `WorldTrack`, or HTTP 409 if that line is no longer waiting. |
| `GET /api/world/track`, `DELETE /api/world/track` | `WorldTrack` follows a level goal (including combat), an Agility technique, an action or item goal, an unrestricted kill, damage or evade goal, one skilling or up to two combat Mastery Guild tasks, a combat drop goal, a Slayer goal or an ordered list of levels, techniques, actions, items, trackable fights, combat drops and checklist lines. For kills, `skillName` names the eligible enemies and `killsDone` counts their combined defeats toward `targetKills` since the starting save. For combat drops, `skillName` names the item and `dropsDone` counts new combat loot toward `targetDrops`. The report includes the next step, hours ahead or behind, interrupts and reasons for replanning. Status `complete` holds the final result until dismissed. DELETE stops tracking. Drift is logged in `world-drift.jsonl` next to `settings.json`. |
| `GET /api/sim`, `GET /api/sim/{skill}`, `GET /api/sim/{skill}/targets`, `POST /api/sim/{skill}/run` | Simulators (thieving, hunting; combat via the combat screen — astrology has none) |
| `GET /api/update[?force=true]`, `POST /api/update/apply` | Update check against GitHub's latest release (`UpdateInfo`; cached 6 h, only called while the UI's "Check for updates" setting is on); apply hands the verified plan to the app's updater, which closes and restarts the app (`StartUpdate` in `ToolHostOptions`; absent in the CLI) |
| `GET /api/paths`, `PUT /api/paths`, `POST /api/paths/browse`, `POST /api/restart` | Game & save folders (`GamePaths`): the player's own folders in `settings.json` (`GameDir`, `SaveDir`; blank = automatic), else Steam (registry, `libraryfolders.vdf`, drive roots) and `%APPDATA%`. PUT validates (400 with the reason); a new save folder applies at once, a new game folder after `POST /api/restart` (the app relaunches with `--restart`). `browse` opens the Windows folder picker. All 404/400 in the CLI host (no `Paths`/`Restart`/`PickFolder` in `ToolHostOptions`). When no game folder works, the host starts in **setup mode**: only these routes, `/api/help` and `/api/status` (`state: "setup"`, `message`: why) |
| `GET /api/help/{lang}` | The user's `help.<lang>.json` override for Help mode (`HelpOverride`: path + entries; 404 when none, 400 with the file's problem when it doesn't parse) from the settings folder or the exe's folder |
| `POST /api/diagnostics/runs` | Recent calculations for the current character, newest first (`DiagnosticRunList`) |
| `POST /api/diagnostics/review` | Freeze a report for `{ planner, runId, includeSave }`. Use a null run ID to omit calculation data. Returns `DiagnosticReview`. |
| `POST /api/diagnostics/export` | Encrypt the selected `{ planner, files }` and ask for a destination. Returns `{ path }` or 204 on cancellation. In a browser the response is the ZIP download. |
| `GET /icons/*` | Cached game icons (webp, missing-art fallback) |

Bad requests return `{ "error": "..." }`; the client surfaces it as `ApiError.message`.

### Diagnostic reports

Open **Report a bug** in the sidebar or under **Plan options** in either planner. The dialog
defaults to the workspace selection. Changing the planner in the dialog resets optional
attachments and leaves the workspace unchanged. The host keeps the last three jobs for
each planner in memory, including previews and cancellations. Each refers to the same save
read as the calculation. A later autosave cannot replace it. A job that expires before review
must be reselected. A report without a calculation can include the current save.

Runs, requests, timings, environment details and drafts identify the planner as `stable` or
`beta`. The chosen run determines the version in the report. The GitHub summary and ZIP
filename identify it even when the report has no calculation.

The user explicitly selects any save, current draft and named v2 plans. The review shows
the exact files and lets the user deselect each one. The readable save summary and
component tree are local inspection aids. Only the original compressed payload goes into
`save.bin`. It includes character identifiers and may include fields the companion cannot
decode. Even without a save, calculation inputs and results can reveal progress or inventory.
**Copy GitHub summary** copies only the displayed `report.md` template. The user controls
where to post it and whether to attach the archive. No upload is performed.

The loopback endpoints require `X-Companion-Review: 1` and reject foreign browser origins.
The client sends back only the checked, frozen file contents. All are UTF-8 strings except
the Base64 representation of `save.bin`. No second lookup of plans or saves occurs at export.
The total uncompressed attachment limit is 16 MiB. The outer ZIP contains one compact JWE
named `report.jwe`. Its payload is the inner ZIP encrypted with a fresh AES-256-GCM key,
wrapped with RSA-OAEP-256. The protected header identifies the format and the SHA-256
fingerprint of the recipient's public key in DER SubjectPublicKeyInfo format.

The application embeds only `src/Melvor.Host/Defaults/diagnostics.pub.pem`. Keep the separate
RSA-3072 private PEM outside the repository and maintain an encrypted backup. Keep old
private keys when rotating the public key if earlier reports still need to be read.

#### Inspecting a report locally

Use the developer CLI on a machine that has the matching private key. The first command
lists the included files. The second prints one file, and the third reruns the calculation.

```sh
dotnet run --project src/Melvor.Cli -- diagnose report.zip --key ~/.melvor/diagnostics.pem
dotnet run --project src/Melvor.Cli -- diagnose report.zip --key ~/.melvor/diagnostics.pem --show performance.json
dotnet run --project src/Melvor.Cli -- diagnose report.zip --key ~/.melvor/diagnostics.pem --replay cache
```

Treat reports as untrusted input. Anyone with the public key can create one. Review the
request before choosing replay and use a resource-limited environment for outside reports.
The CLI decrypts the allowlisted files in memory. Replay uses `save.bin`, `request.json`
and an existing game data cache, checking the game version when `environment.json` is present.
The CLI dispatches `request.json` to the Stable solver or a v2 preview. Older requests
without a `planner` field use v2. Both run without polling the local player's save, installing a tracker or writing
a drift log. For a useful comparison use the reported companion build. Phase durations are
wall-clock milliseconds between planner progress updates. Memory readings refer to the
managed heap of the whole app. Timing can vary between machines and runs.

### Two independent planners

**Planner** uses the v0.7.3 goal tabs, automatic calculation and live progress
in `ui/src/classic`. Its goals, settings, layout, checklist and result use
`classic.*` in local storage. **Planner v2 (Beta)** keeps its existing
`planner.*` storage, saved plans and world tracker. Each has its own job
and cancellation endpoint. They share the read-only save, rate providers,
default item lists, passive setup and Guild task lookup. Neither loads
the other’s plan.

The sidebar opens **Stable** by default. Switching modes or opening a planner
through a direct link updates `melvor-calc.plannerMode` and shows that
planner’s badge. The switch leaves both job slots and the v2 tracker alone.

**+ Plan** adds a goal or targets in Planner. **+ v2** adds a new goal in
Planner v2. Shift-click also opens the selected planner. Training and Guild
task previews open in v2.

### Stable Planner sales

`/api/plan` accepts an optional `sellByDefault` array of item IDs. Each goal can
override it with `sellOverrides[activity][itemId]` set to true or false. Use the
activity key returned in each step's `sales`. Reset removes that activity's overrides.
Sale quantities distinguish newly produced units (`sold`) from existing bank units
(`stock`). The projected bank change deducts both after reserving supplies.

An action goal can supply `goldTarget` in place of `count`. With `useBank` enabled,
the target includes the wallet and eligible stock of the selected outputs. With it
disabled, the goal earns the full amount from scratch. Root `gold` totals include
direct GP, planned sales and shop costs. The baseline and tracking response carry
the wallet in GP. Progress reflects wallet and inventory changes in the read-only save.

### Quest guide

The Quests list keeps its inexpensive unlock check. **Show guide** fetches a route
for one quest and refreshes it when the save changes. Each entry has `id`, `name`
and `tasks`. Each task has a stable `key`, one-based `step` and `task` numbers
(zero for quest requirements or claiming), and `goals`. The guide skips finished
tasks. Opening a claimed quest directly shows its original tasks for reference.

Each goal and its recursive `children` have a `label` and `status` of `action`,
`needed`, `met`, `planned`, `choice` (any child suffices) or `unknown`.
Optional `type`, `id` and `icon` identify a destination. `from` links to a task
that supplies an item. `current` and `target` describe a condition or allocated
stock and the amount needed. One selected source is expanded per material.
Quantities use base recipes, full objectives for unfinished tasks, and bank
stock allocated in task order. Random drops do not guarantee a completion count.

### Planner v2 (Beta) goals and one-off questions

**Plan** edits ordered goal tabs and follows the open plan across saves.
It shows the next instruction, progress and checklist controls above the goal.
Combat goals show equipment and tactics before the work views. Overview
shows shared supplies.
**Explore** contains the original report and Future bank. The bank slider stops at goal and shared preparation
boundaries. It uses the original ledger for each part, including stock
returned after a from-scratch goal. The slider never splices a live replay
into a projection from an older save.

Each tab edits one goal. Older grouped targets become separate goals with
the same order, colour, completion state and supply overrides.
Overview offers a combined **All steps** list. The UI sends active goals in order
in a single `sequence` and keeps tab IDs in the client. **Add goal** offers ordered goals and one-off questions. Sales, combat drops
and skilling Guild ranks can join a sequence. A `guildrank` entry takes a
calculator `skill` key and a `rankId` from its Mastery Guild. The calculator
list exposes the corresponding `guildSkill` entity for active skilling.
The goal compares estimated hours per point with supplies, using expected
rates for random events. A stretch can report several `rankCredits` from
the same actions. Following checks the saved points against the rank
threshold, regardless of which tasks the player completed.
Time windows, individual Guild tasks, pets and Slayer assignments
run as standalone plans. One-off questions use the isolated preview job,
including Tree edits, and leave the live job and tracker alone.
Edits stay local until the user chooses **Calculate plan** (the preview
endpoint) or **Follow this plan** (the live endpoint). New lists use
`quickPlan: true` to skip optional skilling upgrades. Enabling
**Compare skilling upgrades** restores the full search. Omitted or false
keeps the previous API behavior. The option applies to ordered lists.
Item source comparisons use `sourceKey` to preview a full sequence with
the source pinned for that goal. Applying the preview retains both the
goal and plan totals and leaves Following alone. An
Astrology upgrade can include `effect`. Item detail edges mark a shop
purchase at its saved buy limit with `purchased`. Unlisted purchases
continue to carry an `unavailable` reason.

**Follow this plan** recalculates from the latest save with new counters.
The plan name opens a switcher for saved plans and unsaved drafts. **New plan**
starts with empty goals and the current options. The name defaults to the next
number after existing Plan N names, ignoring case. **Save plan** stores the
editor and request, plus the estimate when it matches the current settings.
A saved list without a result can be loaded and calculated later. Comparisons
only include plans with estimates. The Saved plans table expands to show
goals, settings and the saved estimate's details.
Opening an editable list restores its goals and options without starting a tracker.
The browser keeps displaced unsaved lists and standalone requests in `planner.drafts`. Older plans
rebuild targets from the request. Standalone plans reopen in their own editor.
Saving under the same name updates the stored copy.

Calculations show a compact phase label and cancellation control. **Dawnline** in Following
uses the entire plan for the light and percentage. Each part spans its
original share of the planned hours, including shared preparation.
Saved remaining hours position the marker within the active part.
Untimed lists count each part equally. The route ahead uses the
tracker's remaining stretches for the current goal.
The bright path highlights up to five upcoming steps. Fainter branches show
available first moves or conditional responses. A dashed marker can move along
the first timed run when the current save reports the matching activity.
This estimate never updates a counter. The opening ripple plays once and
only a completed tracker lights the destination. By default the open
followed plan shows a still Dawnline behind the topbar cat, updated on saves.
Planner layout preferences can move the animated scene into the Following
card or turn it off. Progress expansion is remembered independently.
The canvas uses the existing theme and suspends animation offscreen or
with reduced motion.

The browser keeps the existing `planner.plan` goals and tab preferences.
It stores the world model response separately in `planner.worldResult`
and the new stock and supply settings in `planner.worldRules`. Older
Farming recipes are resolved against available plots by category and
compost preference. Older Ranching choices use the saved pastures.
The Tree inspector exposes those resolved choices. Plan options stores
one Hunting setup in `planner.hunting`, seeded from the first legacy
target with a setup. Requests copy it to each eligible goal. The next calculation includes source edits at any depth. A save update just reads
Following, preserving counters for actions, sales, kills and drops.

**Previews and save recaps**

- `POST /api/world/preview` accepts a normal world plan request and
  returns the same job status as `/api/world/plan`. Poll or cancel via
  `GET` or `DELETE /api/world/preview/{id}`. Preview has its own job slot,
  with no save observer or live tracker. Once the first job finishes, pass
  `?baseline={id}` on the second POST to reuse that exact save. An expired
  baseline or character change returns 400. Both searches start the full
  request afresh. Neither preview replaces Following.
- `GET /api/world/track` can include `recap` with `at`, `offlineHours`
  and a ledger of observed net changes between two unrestricted saves.
  It records offline training or a gap of at least five minutes with
  changes. It stays available through ordinary saves and goal handoffs
  for this tracker. Dismissing a recap is local to the UI.

**One result across views**

- Steps follows the order of `stretches`. Each list stretch carries a
  one-based `goalNumber` into `parts`. Shared preparation comes first
  and `sharedFor` names its original targets. The Tree allocates each
  input to opening stock and earlier output in order. Links to the same
  batch reuse one step. Protected stock can satisfy a stock target and
  stays unavailable for recipes.
- A stretch's optional `actionIcon` points to the local activity, purchase
  or conversion sprite. Steps and Tree use the enemy for fights and the
  intended product or skill for older estimates without artwork.
- A stretch's optional `work` identifies the skill, action count, source,
  supplied item, upgrade, enemy and activity variant. Use its inputs and
  outputs when the existing production, fight or loot data lacks a bill.
  `equipItems` lists gear moved out of the bank. `payment` holds a shop
  upgrade's item and currency charges. `outside` is a shopping receipt.
- `ledger` on a single result, or on each list part, supplies elapsed
  hours, materials, XP gains for skills and techniques, and unavailable
  ingredients. Material lines give spendable `start`, net `change`,
  gross `used`, `made` and `outside`, plus `setAside` when stock is held
  back for a from-scratch goal. Use the simulated net change for the
  ending balance. Free inputs, equipment changes and capped wallets
  can make gross receipts and consumption differ from the net movement.
  Materials and Overview sum each selected part once, including each
  shared batch only once. The figures describe one simulated outcome.
  Alternative routes and conditional shopping lists stay separate.
- Parts can carry `confidence`, `bestWays` and `upgrades`. Compare a
  candidate's `id` and `variant` with the selected step to distinguish
  different setups for the same activity. Upgrade `requirements` include
  items and currencies. `detourHours` prices a separate detour when known.
  `savesHours` measures the benefit of a selected upgrade. `vsPlanHours`
  compares the whole candidate with the chosen route.
- On a non-combat level in a sequence, pass the `id` of an available
  `bestWays` activity without a variant as `openingRow` to use that
  comparison's first training step. Supplies may come before it. The
  estimate includes the rest of the goal under the normal training
  policy. Following adopts the same opening and forecast. Omit
  `openingRow` to restore automatic selection. The separate `rows`
  filter restricts training throughout the goal.
- The result and the installed tracker share a `trackingId` across saves
  and goal changes. Only apply live progress to a matching calculation.
  With `GET /api/world/track?route=true`, `remaining` can include the
  current goal's replayed ledger, stretches, next instruction and
  `moreSteps`. The host builds it on demand from the existing replay.
  The UI omits completed goals and labels future estimates from the
  original calculation. **Original plan** restores the original view.
  A blocked sale or missing source hides stale instructions. A recorded
  combat death clears the stopped route.

### Skill levels and XP targets

Skill effects, unlocks, combat stats and new level events stop at 99.
XP keeps accumulating. The companion labels higher XP thresholds as virtual
levels, up to 120.

- Calculators and simulator setup return the in-game `level`. Calculator
  summaries and tables add `virtualLevel` above 99. Simulator setup always
  supplies `virtualLevel`. With a save, combat setup includes `trainingLevels`
  keyed by skill entity ID for the eight trainable skills.
- A simulator stop of kind `level` requires a whole number from 2 through
  120 above the current XP level. It stops on the XP threshold. Results
  report XP levels in `startLevel` and `endLevel`. Live & Stats omits
  `hoursToNextLevel` once the in-game level is 99.
- The Planner suggests goals through 99. Explicit targets, the skill and
  Slayer pickers, plan `fromLevel` and `targetLevel`, and Following use XP
  levels. A plan for a virtual level still needs the full XP. A character
  that has already reached 120 can still plan action counts and items.

### Planner for skill levels

The Planner warns when a target is over five levels above the starting
save. This is a guide to search time and the reliability of later steps.
It leaves the calculation and selected luck level unchanged.
For ordered lists, optional `startingLevels` maps each targeted skill
key to its original XP level, including shared combat targets. A part's
`fromLevel` already includes progress from earlier goals. Older saved
lists fall back to the first recorded level of each skill. The UI shows
the largest gain in any one skill. The optional `targetLevel` on
`/api/world/skill-tasks` entries and `production.guild` identifies
actual skill requirements and excludes technique levels and counts.

Send `{"mode":"goal","skill":"smithing","targetLevel":82,"rows":["MelvorBase:SteelSword"],"fromScratch":true}`.
For non-combat skills, omit `rows` to allow every activity or pass one or
more IDs from the skill calculator. All variants of each chosen activity
are eligible. Locked activities can become available later. A missing ID
or an empty list is an error. If every choice is locked or excluded,
the result explains the obstacle and keeps the existing tracker.

If a recipe level plan has no usable action, `outOfReach` can name
ingredients that neither spendable stock nor the selected suppliers
can provide. It reports one blocker per eligible recipe and shows up
to five examples. Getting everything on this list may reveal another
shortfall. For a crop, the Tree inspector offers **Choose plots**.
After selecting a plot, the message can show its missing seed and
compost quantities. **Gather missing planting supplies** still requires
an explicit choice. A failed request leaves Following unchanged.

Leave **Rank by XP/h** off for the default search by total time. Set
`fastestXp: true` to choose the highest training XP per hour among the
allowed activities at each decision, using the Planner's `PickFastest`
rule. When a bare variant exists, using consumables must be worth
about 5% more XP per hour. This setting corresponds to the old
`fastest` level method, or `chosen` with `rows`. It still uses the
bank and gathers missing materials. Only `freeInputs` or the item's
free list entry makes those supplies unlimited. An unavailable input
can block the chosen activity. A faster unlock during an offline
interval waits for the next opportunity to switch.

The restriction also applies to optional training for upgrades. Required
supplies can use other activities of the same skill. For example, smelting
bars for swords earns Smithing XP. The timeline marks that work with
`production.main: false`. Following counts all saved XP toward the level.
`fromScratch` sets aside the items held at the start of this goal. Equipped
tools, currency, XP and new supplies remain available.

For repeated gathering or crafting, the selected route can group
supplies. Optional `batching` on a result or individual list part contains
`originalSwitches`, `groupedSwitches`, `originalHours` and `groupedHours`.
If a level goal keeps returning to the same recipe after gathering, the
planner can also test stocking it through intervening unlocks. The order
ends at the XP where the selected route changes recipes or finishes.
Following uses the same orders until a fresh search replaces them.
Each replay starts with the same inventory and uses the selected luck
level. A switch is a change of active work in that example. Crossing a
level while continuing the same activity adds no switch. The grouped
route must reach the goal and have fewer switches. It may add up to 5% to that goal's estimate.
`bestHours` includes the full time for the chosen route. An alternative
may be faster. The separate margin for replacing a tracked plan after
a save still accounts for short horizons.

When any of these options are set, the result and Following include
`levelChoice` with `fastestXp`, `fromScratch` and a `rows` map of activity
IDs to names. An empty map
in the response means every activity is eligible. The same field appears
on the relevant list parts and tracked goals. Use `sequence` for activity,
ranking or bank choices on later goals. The older `then` entries take only skill
and level.

### Planner for a shared combat level

Send `{"mode":"goal","skill":"attack","targetLevel":82,"trainWith":["strength","defence"]}`.
Use distinct combat skill keys. Omit `trainWith` for one skill. The same
fields work on any level entry in `sequence` and the first level in a
`goal` plus `then` list. Combat levels use the bank and the loadout search.
Activity filters, `fastestXp` and `fromScratch` apply only to non-combat levels.

The first unfinished skill takes priority. The search includes as many
remaining skills as an attack stance can train together and rechecks the
choice as levels change. Slayer uses known assignments only. Prayer needs
active prayers. The fight timeline reports the actual XP for each skill,
including incidental XP and gains past the target. An unavailable fight
or insufficient assignments can block the rest of the goal.

`levelChoice.group` includes all members as `WorldGoalSkill` entries
with individual levels. The primary `skill` key stays fixed while
`skillName` lists the members. The group’s `fromLevel` and tracked
list `level` are the lowest member level. On each training fight, `groupRates`
lists the individual level ranges and XP per hour for members earning XP.
Following reports current
levels and advances only after every skill reaches `targetLevel`,
including virtual XP targets. Skipping a completed list entry uses
the same check.

### Train with a selected combat setup

`TrainStatus.skills` contains the qualified IDs used in that search.
The Combat Training link uses those IDs even if the checkboxes have
changed. It sends the displayed candidate, including the runner-up
when selected. The first skill becomes the lowercase `skill` key and
the others go in `trainWith`. Set the target level in the Planner.

The optional `trainAt` field belongs to a combat level goal, including
an entry in `sequence` or the first goal in a `then` list.

```json
{
  "mode": "goal",
  "skill": "attack",
  "targetLevel": 61,
  "trainWith": ["strength"],
  "trainAt": {
    "enemy": "MelvorBase:Golbin",
    "stance": "MelvorBase:Slash",
    "equipment": { "MelvorBase:Weapon": "MelvorBase:IronSword" },
    "toolbelt": {},
    "prayers": []
  }
}
```

Include the complete slot maps and prayer IDs. Add `spell` and
`imbuement` IDs when used. Empty slots stay empty. Rates, food, task
bonuses and costs come from the projected save and the local combat
simulator. The setup must be available with the character’s levels,
unlocked slots, item lists and protected stock. Loadout search preferences
apply to automatic choices. A fixed fight can stop when supplies or
assignments run out. Clear the setup to search for another.

`levelChoice.spot` identifies the selected fight on the result, list
entry and Following report. Each fight’s `loadout` gives the full
measured setup. Save the original request to rerun it on a later save.

### Hunting setup for a goal

A level, item, action or technique request can include `hunting`. The
same field is available on each of those entries in `sequence`. For
example, to hunt 25 Wild Chickens with a Reinforced Snare and Seed Bait,
send the following request.

```json
{
  "mode": "actions",
  "skill": "hunting",
  "rows": ["MelvorBase:WildChicken"],
  "count": 25,
  "hunting": {
    "trap:MelvorBase:Snare": "MelvorBase:ReinforcedSnare",
    "bait": "on"
  }
}
```

Use the option keys and item IDs from `GET /api/calc/hunting`. Omit
unset keys. `"trapless": "on"` takes priority on animals where the
character meets the requirements. Otherwise each animal uses its
specified trap, falling back to the best available after reserves or a
basic trap when the type is unset. `"bait": "on"` uses each animal’s
preferred bait where applicable. A mismatched trap type or an unknown
setting is rejected.

Set `"compareTraps": "on"` to try each compatible trap for types
without an explicit selection. Each animal still uses just one type.
Trapless retains priority and preferred bait is unchanged. The search
compares time including missing supplies. The usual free-input and
raw XP/h settings still take precedence. A level goal with this option
counts completed catches and complete supply actions. It checks for a
trap before the preservation roll and charges expected consumption per
catch. The hunt can change traps between stretches. Without this option,
including on existing saved plans, Automatic still uses usable stock
as above. Goal tabs and one-off questions both support this setting.

Set `"stockForLuck": "on"` to plan extra traps and bait for missed
attempts at the request's `luck` level. Omission keeps the average-use
plan. This works independently of trap comparison. It counts whole
catches on Hunting level goals. The starting bill uses the larger of
the expected requirement and the joint stock target for the planned
catches. Paid supplies follow the same bank, source and item rules as
the rest of the goal. The timeline includes the work to get them.
An outside purchase goes on the shopping list and has no modeled
duration. Free items need no order. The hunt spends average amounts
and leaves the rest available to later goals.

A level search compares animals at current rates and can choose again
at a journal change. Direct orders and actual refills include projected
journal bonuses. Crossing a journal level in the same hunt does not
order the same reserve again. A new save can change the next order.
If the extra stock cannot be obtained, an otherwise playable hunt may
still appear with a warning. A stock target applies to the catches in
one hunt. It does not guarantee completion of a whole list or a drop.

Choices cover hunts for ingredients too. Supplies use the goal’s normal
bank, item and source settings. A shared order that hunts for multiple
goals requires matching Hunting options. The plan labels each customized
hunt with its actual method. Following uses the saved trap, bait and
auto-swap flags to replay past activity and the requested choices to
plan the remaining work.

Ordinary hunts advance the animal’s journal, including hunts for
ingredients. The planner uses expected journal XP from tracking,
reattempts and catches. When a catch crosses a level, the next catch
uses the new bonuses. Level 25 caps the bonus. XP continues to accrue.
The same method can span several levels in one displayed step. The
time, products and costs in that step include the rate changes.
Estimates use average consumption. A string of failed catches can
exhaust traps or bait sooner.

For ordinary steps made of whole catches, `stretches[].huntingStock`
checks whether the selected method can finish those catches with the
usable stock at that step. Following reports `huntingStock` for the
current hunt after earlier supplies are ready. Journal tasks keep
their separate tick simulation. Fractional estimates, unsupported
preservation changes and hunts with only free supplies omit the check.

- `animal` and `catches` identify this step. `chance` is the luck
  setting as a fraction. `covered` is the estimated chance that all
  paid traps and bait last with the planned stock. `prepared` uses
  the recommended stock. These are per-step probabilities. An item
  target can still take more or fewer catches.
- Each entry in `items` gives the item, usable whole units `available`,
  units to have `ready` and average `expectedUse`. The two supplies
  share an attempt count. Misses can improve the next attempt. One
  trap must be present on the last try, even if it is preserved.
- `targets` gives absolute item goals for shortages, including protected
  copies and earlier net spending. It replaces the existing top-up for
  those items. Starting an item goal is a separate action. The original
  route uses average consumption and only orders extra stock when requested.

### Planner for Agility techniques

Send `{"mode":"technique","technique":"MelvorBase:Climbing","targetLevel":30}`.
Choose the ID and cap from the Agility calculator’s `progress` entries of
type `AgilityTechnique`. The optional skill is `agility`. The target must be
a whole level from 1 through that technique’s cap. A completed goal takes
zero time and preserves the existing tracker.

The result and Following use `production.technique` for `id`, `level`,
`targetLevel` and `cap`. The outer `production.done` and `production.target`
measure absolute XP in this technique. They include saved progress even
with `fromScratch`, which sets aside the starting items. A course awards
technique XP on completion. The timeline counts whole runs and reports
each technique’s full gain in `production.techniqueCredit`. Agility levels
and XP per hour on that row refer to the skill. Paths are priced again as
techniques level up, including changes in the cost of auto-eat food.

### Planner for checklist lines

Use `{"mode":"sequence","sequence":[{"mode":"note","text":"Equip the pickaxe"}]}`
for a single reminder. A line can also go anywhere in a longer list. Enter
only nonblank `text`. The result’s `parts` and Following’s `sequence.goals`
include the trimmed text in `note`. The estimate assumes no changes to
the account and adds zero time for a reminder. Shared preparation can
group work before the first reminder. Later work stays in order.

When a line becomes active, `GET /api/world/track` reports `status` of
`checklist`, the reminder in `next` and a fresh `noteId`. Saves update
progress without checking off the line. To mark it done, send an empty
`POST /api/world/track/note/{id}` using that ID. The next goal uses the
latest available save. The response is the updated tracking report.
A repeated or stale confirmation returns HTTP 409. Refresh the tracking
report to see the current step. Running the plan again starts a fresh
checklist, even when two reminders have identical text.

### Planner for a bank sale

Use a `sell` entry in a sequence, including for a single sale. This
example collects a new combat drop and sells one copy in the bank.

```json
{
  "mode": "sequence",
  "protectLocked": true,
  "sequence": [
    { "mode": "drops", "item": "MelvorBase:BlackstoneGolemCore", "quantity": 1 },
    { "mode": "sell", "item": "MelvorBase:BlackstoneGolemCore", "quantity": 1 }
  ]
}
```

Only the player can sell in the game. The preview spends the requested
whole quantity and credits the proceeds to later goals. A sale takes
zero action time and appears as a manual step. It needs enough
unlocked, unreserved copies in the bank and a positive GP price. It
cannot sell equipment, use an excluded item or assume free copies.
The game's Sell button stays disabled for locked stacks even with
`protectLocked` off. A sale also respects the requested `keep` quantity
when earlier steps have added copies. An insufficient stack blocks the
whole sale. Put an item or drop goal before it to collect the shortfall.
Grouping shared supplies stops before a sale or a checklist line.

On an evaluated sale, `production.sale` gives `unitGp`, `available` and
`locked`. The item and target quantity are in `production.item` and
`production.target`. Read `gold.earned` for the expected credit.
Following checks the game's `BankItemSold` counter for each item from
the start of the list. Single and bulk sales count. Matching entries
receive credit in order. A later goal can already be satisfied.
`production.done` gives the number credited to that goal. The status is
`ready to sell` or `waiting for sale` until the target is met. A new
save updates the price, locks and balance for the remaining copies.
Later goals use the real wallet on handoff.

### Planner for an ordered goal list

Send an array of goals in `sequence`. For example, collect 20 more Coal,
check that you still have 10, smelt Steel Bars three times and train Mining.

```json
{
  "mode": "sequence",
  "protectLocked": true,
  "sequence": [
    { "mode": "item", "item": "MelvorBase:Coal", "quantity": 20, "fromScratch": true },
    { "mode": "item", "item": "MelvorBase:Coal", "quantity": 10 },
    { "mode": "actions", "skill": "smithing", "rows": ["MelvorBase:SteelBar"], "count": 3 },
    { "mode": "goal", "skill": "mining", "targetLevel": 95 }
  ]
}
```

Each entry specifies one objective. The outer request sets luck, bank
reserves, item lists and combat equipment for every goal. It also sets
defaults for [item sources](#different-item-sources-in-an-ordered-list)
and [fight supplies](#shopping-in-the-planner).
`fromScratch` sets aside the available stock at that goal’s start. The next
goal regains access to it. XP, purchases, earned supplies and costs carry
forward. A `technique` entry can benefit from secondary technique XP on
an earlier path. The legacy `goal` plus `then` form accepts skill levels only.

The world model prices each part's `baselineHours` using its default
route from the projected start of that goal. The list adds those times
when all parts have a baseline. The UI calls this the default route.
The original Planner can count fractional actions. In Planner v2, item and technique goals and
level goals for Artisan skills, Cooking, Herblore and Firemaking finish
whole actions. The last craft can carry XP past the target. A supplier
in the same skill also advances that level.

For recipe skills, the default search compares the time to the next
level or goal, including the time to supply the missing ingredients.
It also tries using banked stacks first before the upgrade search. If
both routes finish, it keeps the stock-first route when it saves more
than the minimum gain (normally one minute) per additional timed step,
with a minimum of one such gain. This comparison adds no time to the
forecast. A short stack can be topped up before crafting to avoid an
extra switch. If the full order is out of reach, the planner can still
use smaller batches. **Rank by XP/h** skips these comparisons.

A recipe needs its full discounted ingredient quantities before its
preservation roll, even when every craft preserves them. For two crafts
that need ten ore each and spend nine on average, have 19 ore ready.
The timeline counts 18 spent and leaves one for later goals. Supplies
come from spendable stock after locks and reserves. A free input skips
both the availability check and the payment.

When preservation changes the quantity needed, a step's
`production.requiredIngredients` lists the non-free recipe inputs
to have ready, rounded up to whole items. Merged steps count the
largest requirement after earlier spending, so a level change does
not add the same reserve twice. `production.supplies` still reports
expected use. Never add those lists together. This is a forecast.
Actual preservation rolls may leave more or fewer items.

Steps, Tree and Materials display whole stacks under **Have ready**.
For repeated batches, take the largest sum of prior expected spending
and the next step's stack, rounding up. This includes supplies made
along the way. The Tree traces the whole stack to its sources and
debits only expected spending. The ledger keeps full precision for
stock changes and balances. The UI marks rounded forecasts with ≈.

A manual enemy goal and a combat drop can also appear in order.

```json
{
  "mode": "sequence",
  "sequence": [
    { "mode": "kills", "enemy": "MelvorBase:Golbin", "measure": "damage", "count": 134 },
    { "mode": "drops", "item": "MelvorBase:MagicCowhide", "quantity": 2 }
  ]
}
```

A `kills` entry accepts the same `enemy`, `enemies`, `measure`, `count`, `minHit`,
`style` and `stance` as a standalone enemy goal. Any manual hit threshold, style or stance
makes the whole list estimate-only and preserves the previous tracker.
A `drops` entry always counts new combat finds, including ones spent
before the next save. A pinned source for that item must be an enemy.
Use a standalone pair with `secondFight` to let one fight count toward
both targets. Ordered entries start fresh counters in turn.

The result’s `parts` follow request order. Each part gives its own start and
duration. An enemy part reports `combat` and a drop part reports `quantity`.
The optional `production` holds item counts, sale counts, action counts or technique XP.
Timeline entries carry a one-based `goalNumber`. Expand
`production` for materials, including inputs and outputs from level training.
Time estimates
add each goal’s selected percentile. The timeline carries forward one
example inventory, so its clock can differ from the estimated total.

Following reports `sequence.position` and `sequence.goals`. The current
position is one-based. Timing refers to the active goal. When a save
finishes it, the tracker skips consecutive skill levels, technique levels and
stock targets already met, then plans the next goal from that save. Counts
of actions, kills, damage, evades and new finds start at the handoff.
Enemy goals report `combat.measure`, `combat.target` and `combat.done`.
For combat drops read `targetDrops` and `dropsDone`. A blocked later item can report
`waiting for source` with no ETA. Each save can satisfy the goal, unlock
a route or advance the count while the source stays blocked. A blocked
first goal or a fully satisfied list leaves any previous tracker alone.

### Shared supplies for a goal list

Set `mergeShared` to true with at least two goals to compare making common
ingredients first against gathering them as needed. It defaults to false.
The first run measures the actual supply work for each goal, including
conversions, net output, leftover batches and protected stock. Explicit
item targets, outside purchases and goals starting from scratch stay
separate. Each comparison starts from the same save and puts ingredients
before the items that need them. If grouping the entire chain fails the
comparison, the planner can also try just the raw ingredients. Each order
targets whole copies in the bank. The full run still pays for any remaining
shortfall.

The optional `merge` result has `applied`, `originalHours`, `groupedHours`
and a `reason` when keeping the original order. A time is absent if that
search was unnecessary or blocked. Grouping must finish every goal, take
at most the original time and require no extra outside items. A shared
order must respect its consumers’ choices for the ordered item and the
ingredients used to make it. Different choices for unrelated items
still allow grouping.

When grouping wins, `parts` starts with the shared orders. Each one's
`sharedFor` lists the original one-based goal numbers. `goalNumber` in
the timeline and `sequence.position` in Following count all parts including
these orders. Even a level list submitted as `goal` plus `then` becomes a
`sequence` when shared orders are added. Following keeps `sharedFor` on
the corresponding entries. If a new save already satisfies the goals
that used the ingredients, the tracker can skip obsolete orders and plan
from current stock. Such entries have `skipped` set to true and retain
the actual count seen at that point.

### Planner for actions and items

Send `{"mode":"actions","skill":"mining","rows":["MelvorBase:Stone"],"count":1000}`
to break 1,000 rocks. Use row IDs from the skill calculator. Multiple IDs share
one count. Every completion of a selected action counts, even when it supplies
another selected action. Other activities can supply materials. Mining counts
broken rocks, Fishing counts casts including junk, and a multi-stage Thieving
target counts once on completion.

Send `{"mode":"item","item":"MelvorBase:Stone","quantity":1000}` to have 1,000
Stone. Owned stock includes consumables on toolbelts and worn ammunition.
An already met target takes zero time and leaves any existing tracker alone.
The search compares skilling sources, purchases, opening containers and item
upgrades. Set `combatSuppliers` to include direct combat and supply fights.
Use `mode: "drops"` for additional drops specifically from combat.

Both modes accept `fromScratch`. This reserves the starting item stacks across
saves. The plan can still use currency and equipped tools, plus any stock above
the starting amounts. An item target then counts new finds even after use or
sale. `freeInputs` skips paying for materials. Purchases still cost currency
and respect limits. Optional upgrades require the items in available stock
when the plan equips or buys them. Each plan uses whole actions and whole conversions. The
plan chooses one primary source and can switch actions within that skill.
Tracking stays with that source. Use `mode: "sequence"` to plan several goals together.

For items and supplies from Thieving, `luck` prices the wait for whole stacks
even with combat off. `lootForecast` and `confidence` describe the selected route. Each
completed job rolls its stages, any other eligible targets in the same area,
and its completion table. Fortune rounds down before doubling. The example
timeline keeps the entire final stack. A supply stop preserves the sampled
wait for the main item. Combat uses the same sampling scheme per kill.
Action speed, other receipts, consumable use and ordinary skilling yields use
average rates. Equipment marked “if found” uses separate rolls for side drops,
an approximation when the tables share events. The plan checks location entry,
equipment and any required consumable. A matching equipped chest key replaces
lockpicks only for its own chest.

Thieving and Agility stretches can include `meal` with the skill key, selected
food, expected `quantity` spent, hit `risk` and `keepOne`. Expected use is
already included in supplies. The food rate uses the whole damage range,
the HP cap and preservation. A fatal hit uses no meal. Risk uses the maximum
possible hit. A bonus can require one unspent serving.
A safe action can also run without the bonus when its recalculated rates
rule out damage. Timings assume survival. A missing food selection or a hit
that can beat auto-eat is flagged as deadly. Replay uses actual stock.

`WorldPlanResult.production` and `WorldTrack.production` give the target, progress,
name and any note about how progress is measured. The tracker uses the bank
or its item-found counter. For actions it uses per-animal and per-constellation
counts where available. Other counters cover an entire skill or course, so it
uses the activity at each save to infer the selected action. Herblore and
Thieving use estimates from XP, with successful stages as a limit for Thieving.
An ambiguous interval can set `uncertain` and leave progress unchanged.
Each non-combat stretch includes `production` with the action count, whether
it contributes directly to the goal, supplies and products. For a Thieving
step, `rolledItem` names the product paid in whole stacks in the example
timeline. A missing entry for it in `products` means zero. A conversion can
take zero time. A fight carries its combat details. The production DTOs
live in `WorldView.Production.cs`.

### Planner and Mastery Guild progress

Send `{"mode":"skilltask","taskId":"MelvorBase:FishingTask10"}` to plan the
remaining catches on Calm Shallows. A task in `GET /api/mastery/{skill}` with
`worldMode` can open that mode in the Planner with its original ID. Importing
individual requirements into goal tabs uses `GET /api/plan/mastery-task`.

- `GET /api/world/skill-tasks` lists unfinished tasks from the active skilling
  Guilds, Farming, Ranching, combat levels, Slayer assignments, Prayer loot, equipment,
  Astrology nodes and sightings, the Hunting journal and all 25 skill pets.
  Each `WorldSkillTask` gives the skill,
  category, points, label, progress, target (`max`), unit and counting rule.
  For counted activities, `setup` warns that no matching action currently
  earns credit. An upgrade may help. `unavailable` gives a reason the task
  cannot be planned.
- `passiveTraining` identifies level and pet tasks for Farming and Ranching.
  For example, send
  `{"mode":"skilltask","taskId":"MelvorBase:FarmingTask4","protectLocked":true}`
  for Farming 80 or
  `{"mode":"skilltask","taskId":"MelvorBase:RanchingTask141","luck":"Optimistic"}`
  for a 50% chance at Caramel. Farming uses growing crops, saved selections
  and running mill batches. Ranching credits hourly XP, purchases through
  Auto Buy and the first petting of each animal that asks. Later petting
  can improve happiness. These tasks use saved timers, item lists and
  reserves. They reject source or planting choices and ignore
  `freeInputs` and `combatSuppliers`.
- `production.passiveXp` gives the saved XP (`from`), projected XP (`to`),
  target XP (`target`), projected `level` and elapsed `hours`. For pets,
  `petChance` gives the conservative chance from this XP gain.
  `passive[].xp` separates gains by source. A mill earns Farming XP
  even while supplying Grain for Ranching. The timeline shows the
  first 120 steps when `truncated` is true. Totals cover the whole run.
  A partial forecast reports `reached: false`, no `bestHours`, and
  the reason in `outOfReach`. A `stockTargets` entry can give the
  absolute bank goal for another planting. Only a forecast that reaches
  the XP target starts Following. Each new save resets the forecast.
  Completion requires the saved level or pet flag.
- `ranchTask` uses the saved herd. For example, send
  `{"mode":"skilltask","taskId":"MelvorBase:RanchingTask147","protectLocked":true}`.
  If `animal` is set, the task counts `animal hours`. Each animal of that
  kind adds a minute at every enclosure tick through its final minute.
  Children count too. For `animals petted`, only requests for attention
  earn credit. The plan alternates `wait` and `manual` steps and reports
  the count in `passive[].taskProgress`. Pet animals individually to
  leave other cooldowns alone. Both kinds use saved timers, items,
  reserves and Auto Buy. They reject source or planting choices.
  Following uses the keyed time statistic or saved linked petting counter.
- `ranchTask` with `herdSize` needs that many animals together in one
  enclosure. `largestHerd` is the current highest count for the species.
  The saved trigger flag alone sets `progress` to 1 of 1, even after the
  herd shrinks. For example, `MelvorBase:RanchingTask202` needs 11
  chickens together. The server checks land, enclosure and animal
  requirements, other occupants and available stock. It may skip
  intermediate upgrade tiers. A funded order reports the purchases as
  `manual` steps with item and GP costs. Following returns
  `ready to set up`, `check the herd` or `complete`.
  A blocked order can give `stockTargets` for the missing material
  types. These are absolute bank goals including the reserved quantities.
  The UI opens a separate item plan so the player can choose sources.
  Rerun the Guild task after gathering to recheck the herd and costs.
- `passiveItem` names a Farming or Ranching task's product. Send
  `{"mode":"skilltask","taskId":"MelvorBase:FarmingTask92","gatherPlanting":true}`
  to harvest Willow Trees. The saved Guild counter includes linked tiers.
  Each successful harvest of the named recipe, including a regrowth,
  adds one. Logs from cutting trees for seeds give no harvest credit.
  For `unit: "items"`, progress comes from the skill's saved
  `ItemGained` statistic. Every item gained through that skill counts,
  including doubling and items that the player later uses.
- For `passiveItem`, the server restricts that item's source to
  `farm:choose` or `farm:saved` for Farming and `ranch:saved` for Ranching.
  Other sources return a validation error. Omitting the choice uses
  available matching or empty plots without another order, or the
  saved herd. The result reports the applied choices in `sources`.
  Ingredients still use their own sources, shopping list and reserves.
  `passive[].taskProgress` gives the expected gain from whole batches.
  A manual harvest also reports `production.taskProgress` in the
  timeline. Following checks actual saved progress, capped at the
  task's target. A blocked or completed rerun preserves an active plan.
- `combat` distinguishes the combat subset. A Slayer assignment task fixes
  its `master` and uses the lifetime number of assignments completed for that
  master. For instance, `MelvorBase:SlayerTask10` targets 20 for Kuren. With
  13 completed, plan seven more. Slayer level and pet tasks accept an optional
  `masterId`. By default it uses the open assignment with the fewest kills left.
  If an assignment is needed, the result says so and leaves Following intact.
  A Slayer forecast gives a sampled success chance and one possible route.
  `assignment.draws` includes the chance of rolling a locked enemy.
- Prayer loot tasks set `combatItem`. For example, with 2,810 Blessed Logs
  gained from combat, `MelvorBase:PrayerTask113` requests 190 more. The
  response keeps `mode: "skilltask"` and reports the absolute goal in
  `production.guild`. The item, `quantity` still needed, `lootForecast` and
  each stretch's `loot` use the combat drop planner. `targetDrops` and
  `dropsDone` count from the start of this plan. Following uses the saved
  lifetime combat statistic to update Guild progress. Combat loot keeps
  counting if sold or used. Hunting, opening bank chests and prior stock
  cannot substitute for combat drops. The job checks enemy access when run.
- Equipment tasks set `equipItem` for the required combat or toolbelt
  item. The UI shows them in **Guild task → Equipment**. Check this field
  before using `combat` to group tasks. For example, `MelvorBase:ThievingTask92`
  needs the Thug Chest Key in the Thieving toolbelt. `setup` tells the player
  how to equip an available item. `unavailable` explains a missing skill level
  or locked slot. A Slayer equipment task never takes a master.
- When the item is missing, plan to get one copy as for `mode: "item"`.
  `combatSuppliers` also allows a direct combat drop. `bestHours` covers
  acquisition. A reachable plan ends with a zero-duration `equip` stretch
  whose `rowId` is the item and whose `name` gives the full instruction.
  A stored loadout may require switching, removing and re-equipping.
  `reached` means a route exists. Once a copy is available the tracker
  reports `ready to equip` with zero time left. Only the saved Guild flag
  changes `production.guild.progress` from zero to one and completes the
  task. A later sale or use leaves the flag set.
- `nodeTask: true` identifies an Astrology node condition. For example,
  `MelvorBase:AstrologyTask25` needs ten minor unlocks in Deedree.
  The unit is `minor nodes` or `major nodes`. Read the IDs of unlocked
  nodes in the named constellation or across all constellations. Earned
  points alone give no credit. `unavailable` explains other skill levels
  that limit the number of eligible nodes. A reachable plan can include
  training Astrology on another constellation to meet a level requirement.
- A study step reports `production.actions` and cumulative
  `production.knowledge.{from,to}` for its constellation. An unlock is a
  zero-duration `get` step with `rowId` of the form `astrology:<node id>`.
  The ID is an eligible example. For a first step of this kind,
  `next.kind` is `unlock` and Following reports `ready to unlock`.
  Recalculate from each save, including different choices and studies
  that continued past a point. `bestHours` can be zero while a point
  still needs to be spent. These plans omit a baseline and use no
  consumables. Each study takes a whole number of game ticks. Supply
  and luck settings have no effect.
- `observationTask: true` identifies an Astrology sighting condition.
  For example, `MelvorBase:AstrologyTask127` requires ten Golden Starfalls.
  The unit is `sightings`. Progress comes from `AstrologyTimesEventObserved`
  keyed by event ID. A single event counts once regardless of the size of
  its item stack. Constellation-specific events require the right study and
  the corresponding weighted roll. Training can precede the wait.
- Each eligible stretch reports `production.observationChance` per whole
  study. The value is absent during prerequisite training. The forecast
  uses the first study count with at least the requested `luck` probability.
  `confidence` gives the median and cumulative probabilities at several
  times. `baselineHours` is absent. Only the equipped doses that improve
  the time estimate are budgeted. They appear in `production.supplies`.
  `freeInputs` and `combatSuppliers` have no effect. The estimate holds
  the Guild rank fixed during the wait and omits extra doses from
  preservation. Following reports `waiting for sightings` until the
  saved count reaches the target. Each save updates the estimate even
  after the original time has elapsed.
- `journalTask: true` identifies Hunting journal conditions. The units are
  `journals` for animals at or above a required journal level, `species` for
  distinct rare species, `collectables` for unique finds or `catches` for
  a named species. For example, `MelvorBase:HuntingTask23` needs a Tame
  Caribou. Read journal XP and the saved statistics for each species or
  collectable. Selling an item leaves the discovery intact.
- The job reports phase `hunting` with `done` and `total` routes. The model
  compares the expected time to the next credit, then simulates surveys,
  tracking, retries, catches, rewards and spending. Use the best trap owned
  at the start or the basic trap, and consider trapless when unlocked.
  Keep starting modifiers and use no bait or timed bonuses. With paid
  inputs, obtain supplies for each hunt. A route may first train Hunting
  to open a new animal or Crafting to make a necessary trap.
- A hunt reports catches in `production.actions`, even zero when tracking
  earns the last XP. `production.hunt` carries journal XP (`fromXp`, `toXp`),
  journal levels (`fromLevel`, `toLevel`), `tracks`, `attempts`, the chosen
  `trap` if any, `requiredTraps` including a possible final preserved trap,
  the example discovery `found` if any, and `training` for a prerequisite.
  `production.supplies` and `products` are the actual example amounts.
  The outer levels and XP rate refer to the skill.
- `lootForecast.samples` counts whole journal routes. Use 1,024 for named
  species, 128 or 256 for journal levels and 256 or 512 for other finds.
  `confidence` reports the chosen percentile, median and empirical chances.
  The example includes one possible supply order and sequence of finds.
  `baselineHours` is absent. Following reports `following journal`, checks
  the new counters and replans from the current save.
- A task with `pet` uses `unit: "unlock"`. For example,
  `{"mode":"skilltask","taskId":"MelvorBase:MiningPetTask1"}` plans
  the XP for a chance at Stanley. `production.guild.pet` describes the
  pet and `done` is zero until the saved unlock. While planning a wait,
  `production.pet` gives the requested `chance`, the fresh `additionalXp`
  and the trigger's `scaleFactor`. For Practical, the target is 23,886,657
  additional XP for at least 84% by that XP. The bound assumes independent
  rolls for positive XP gains. It applies to XP earned. Time estimates,
  confidence and assignment samples refer to earning that XP.
- A pet has no `targetLevel`. XP can keep increasing above virtual level
  120. Stop on the unlock even in the middle of a step. Following reports
  `waiting for pet`, replans a full budget after a miss and drops the
  forecast when the saved pet unlocks. Slayer accepts a master and returns
  `slayer.status.measure: "xp"` with the additional XP in `target`.
  On paid Slayer, Ranged, Magic and Hitpoints pet goals, `paidLoadout`
  recommends prayers off and reusable combat tools only. An explicit
  `loadout` overrides that recommendation. `production.pet.loadout`
  reports the restrictions used for the search.
- The server derives the goal, skill, eligible rows and amount from the ID and
  the current save. The request accepts `freeInputs`, `combatSuppliers` and
  `luck`. A conflicting goal or count is an error. Reopening a completed task
  reports zero time. An unsupported, blocked or already completed task
  leaves the previous tracker intact.
- Both the result and Following include `production.guild`. The top-level
  production `target` and `done` use the task's absolute units. Each save
  reads the game's linked Guild counter, keyed statistic, skill XP or Agility
  technique XP, including gains made offline. An item statistic counts only
  gains in the required skill, even if a different skill supplies the same item.
- Hunting replay uses the active animal's trap, bait switch and trapless mode.
  A bait task plans preferred bait. Replay still checks the saved switch, bait
  stock and automatic trap replacement. Thieving and Agility replay also spend
  the selected food until it runs out, including when there is no timed bonus.
- A stretch's `production.taskProgress` estimates credit. For levels this is XP.
  For a group of techniques, `techniqueCredit` splits useful XP between the
  techniques trained on that path, capped at each target. Extra XP still accrues
  in the simulation. A shop or crafting conversion can supply materials without
  advancing the task. Expected event rates cover catches, preservation, extra
  products and other random bonuses. Whole-drop forecasts apply to eligible
  loot as described above.

### Planner item lists

`whitelist` and `blacklist` are optional arrays of qualified Item IDs.
The server only uses the lists sent in the request. Goal tabs send the saved
lists. One-off questions can copy those lists without changing them. The host rejects unknown items and overlapping
lists before replacing a running job. Named plans retain both lists.

For example, `{"mode":"actions","skill":"smithing","rows":["MelvorBase:SteelBar"],"count":10,"whitelist":["MelvorBase:Coal"]}`
uses free Coal and still pays for Iron Ore. Material totals include the free
quantities. Actions and ordinary recipes leave that stock untouched. An
explicit target still needs actual production or inventory. Equipment orders
still require the gear and any parts used to assemble it. Currency, shop
limits and unlocks still apply.

An exclusion rules out actions spending the item and skilling rows whose
largest output is that item. Incidental drops remain possible. Exclusions
also restrict recipes, food, combat gear searches and upgrades, even with
`freeInputs`. Fixed combat sources use the saved setup and are unavailable
if they consume an excluded input. A Hunting journal plan can use a
different trap or hunt trapless when unlocked. Following carries the
lists through later goals, while replay uses the actual saved activities,
inventory and food.

### Planner item sources

`GET /api/world/sources?item=MelvorBase%3ACoal` lists the activities,
recipes and non-dungeon enemies that produce Coal, plus an option to
get the shortfall outside the plan. Each entry has a
`key`, `name`, `kind`, `available` and an optional `reason` if locked.
The picker reuses calculator rows from this save. The job still checks
stock, gear, area access and actual yield.

`sources` on a plan request maps qualified Item IDs to picker keys.
For example, `{"mode":"actions","skill":"smithing","rows":["MelvorBase:SteelBar"],"count":10,"sources":{"MelvorBase:Coal":"row:mining/MelvorBase:DenseCoal"}}`
uses Dense Coal when the plan needs to get Coal. Row keys identify the
activity, so its variants with or without consumables remain available.
Treat the key as opaque. An Agility route can contain several slashes.
Other keys include `open:MelvorBase:Geode`, `upgrade:MelvorBase:BankChestKey`,
`shop:MelvorBase:TanLeather` and `enemy:MelvorBase:MagicCow`.

Each choice applies to direct targets and nested supplies. The plan
still credits bank stock and incidental products of other work. It
keeps item list, reserve and combat rules in force. A combat drop goal
needs an enemy. The search applies that choice before comparing owned
gear and shortlisting enemies. A missing item or unknown key fails
validation before replacing a running plan. If the chosen source cannot
supply an item, the plan reports the obstacle. Clear the entry for
automatic selection. The result echoes the chosen entries in `sources`
with `itemName` for display. Named plans keep the keys and reruns
recheck their availability.

Automatic selection can combine whole conversions that the bank and
wallet can pay for now. Each conversion appears separately in the
timeline. The `inventory:combine` alternative describes the result
and cannot be pinned as a source. The planner compares amounts left for
the other ingredients and, for tied instant item routes, later inventory
and sale targets up to the next checklist line. It prefers spending supplies
with less replacement work. An unknown price uses the share of the
available stack at risk. Replacement time only ranks choices. It adds
no waiting time to the plan. Chest results still use expected drops.

### Different item sources in an ordered list

A `sequence` entry can replace individual entries in the plan’s
`sources`. Omit an item to keep the default. Use `"auto"` on a goal to
let the planner choose just for that item. For example, the first goal
below mines ordinary Coal for Steel Bars. The second uses Dense Coal
and the third compares sources. Starting stock and surplus from earlier
steps still count.

```json
{
  "mode": "sequence",
  "sources": { "MelvorBase:Coal": "row:mining/MelvorBase:Coal" },
  "sequence": [
    { "mode": "actions", "skill": "smithing", "rows": ["MelvorBase:SteelBar"], "count": 100 },
    { "mode": "actions", "skill": "smithing", "rows": ["MelvorBase:SteelBar"], "count": 50,
      "sources": { "MelvorBase:Coal": "row:mining/MelvorBase:DenseCoal" } },
    { "mode": "item", "item": "MelvorBase:Coal", "quantity": 300,
      "sources": { "MelvorBase:Coal": "auto" } }
  ]
}
```

A goal that overrides a crop with `farm:choose` supplies its own
`farming` entry for that crop. An inherited crop keeps its assigned
plots and compost. One plot can have different orders in successive
goals. Each individual order must be possible with the other inherited
assignments. A combat drop must still have an enemy source or use
automatic selection. Checklist lines have no sources.

The result’s `sources` holds the plan defaults. Each `parts[i].sources`
contains just that goal’s overrides. A return to automatic selection
has both `kind` and `key` set to `"auto"`. All choices are checked before
starting the job, including those after a blocked goal. Following uses
the same keys when entering or retrying each goal on a new save.
`sequence.sourceOverrides` identifies the active goal’s changes while
following a list. Availability in these labels describes the initial
save. The next step uses current stock and unlocks.

### Saved plots and pastures

The source keys `farm:saved` (kind `farm`), `mill:saved` (kind `mill`) and
`ranch:saved` (kind `ranch`) opt in to the production timers in the save.
For example,
`{"mode":"actions","skill":"cooking","rows":["MelvorBase:Cheese"],"count":12,"sources":{"MelvorBase:Milk":"ranch:saved"}}`
uses available Milk first, then waits for pasture production if needed.
Automatic source selection and stored requests without these keys keep
their existing behavior.

The Grain Mill source uses the time left on the running recipe and only
the ingredients deposited in its storage. Each batch adds the full product
to the bank and grants Farming XP once. The mill stops when any ingredient
runs short. A pasture forecast also runs the mill so animals can eat Grain
in time for their feed tick. Mill events have their own `passive` entry
with `skill: "farming"` and `grainMill: true`. Its `supplies` come from
mill storage, independent of bank reserves, exclusions and free inputs.

Plots use the planted recipe or the selection on an empty unlocked plot.
A ready harvest has its saved quantity. Planting needs the full seed
payment before applying expected preservation. Each automatic harvest,
compost, planting and watering checks its own cost. Sprinklers can water
for free. Automation runs when the plot changes state. Loading a ready
crop leaves any pending manual work to the player. A saved pasture runs
all occupied enclosures on the same clock, including upkeep, growth,
death and affordable automatic replacements. Each product tick floors
the total for each item. Forecasts average doubling and assume bank
space. Saved orders use available supplies after reserves and exclusions.

Farming tool charges follow successful planting, growth (including
regrowth) and harvest. Growth fixes the quantity before spending a
charge. A crop that is already ready skips that trigger. Flower blooms
and Grain Mill deliveries skip it too. Auto Harvest runs after growth.
An immediate Auto Compost and Auto Plant run before the harvest spends
its charge, so the last jar of Fireflies can help preserve those seeds.
Any later manual planting uses the tools left after the harvest.

Pastures share food in the game's configured land order. Every animal
triggers a feeding attempt before the preservation roll. The payment
uses the recipe's full food quantities, even if the stats panel shows
a reduction. The game totals the herd's products before it awards XP
to individual animals. A positive item stack can spend a Repair Kit,
an XP award can spend a potion and a feeding attempt can spend Honeycomb.

For both skills the passive report's optional `toolbelt` lists expected charges as
`PlanQuantity[]` separately from bank `supplies`. The UI rounds up to
whole charges, just as for other supplies. Preservation carries
fractional expected use across ticks. An empty slot loses its bonus
immediately. Following starts each new forecast with saved quantities.

Set `repairPastures: true` to suggest manual enclosure repairs below
75% maintenance. The default is off. For a requested pasture item this
applies to enclosures that produce it. For Ranching levels and pets it
applies to the occupied herd. The game prices each line from the current
enclosure tier. Divide the build quantity by 1,000, discard the fraction,
multiply by the missing maintenance percentage and round up to at least
one. A repair needs all available items and currency together. It restores
safety immediately. The next save determines whether it took place.
Offline replay leaves repairs to the player. A broken enclosure can
return `stockTargets` for missing repair materials.

Set `gatherUpkeep: true` to gather missing feed for a requested pasture
product. Enable `repairPastures` as well to gather missing repair materials.
Both settings default to off. This works for item and ingredient orders,
including Ranching Guild product tasks and ordered lists. Free action
inputs disable gathering. Passive levels, pets and herd management tasks
still draw upkeep from saved stock.

The `ranch:saved` source menu can include `feed` for the next feeding
through the last animal producing this item and `repairs` for eligible
enclosures below 75%. Both are `PlanQuantity[]` before subtracting stock.
The result omits these menu details. The plan reserves the requested bank
stock, checks exclusions and credits only funded mill batches due by
feeding time, including ties. It secures the next feeding before working
on a larger order. Earlier animals can eat the same feed. Later animals
can use leftovers. The lane debits actual costs once.

Each missing item can use a chosen source. For example, setting
`"MelvorBase:Grain": "buy"` in `sources` adds shortfalls to the shopping
list. Repairs still need enough currency. A long gathering run can miss
a meal or change a repair price. Following recalculates from the next save.

`next` and `stretches` can have kind `manual` for a planting or harvest
at a specific plot and `wait` for time other work cannot cover. A manual
step can start and finish at the same instant. Following still requires
the next save to confirm the new stock or find count. It reports
`waitHours` when the first instruction is a wait.

The optional `passive` array groups actual events on the example route
by `skill` and, for ordered lists, one-based `goalNumber`. Each entry
reports `batches` producing a selected item, `manual` steps, the first
such yield in hours from the start (`firstHours`, when present), idle
`waitHours`, and `supplies` and `products` as `PlanQuantity[]`. Production
and payments include incidental outputs and upkeep. The tracking report
covers the remaining work of the active goal on the latest save.

### Choosing plots in the Planner

`farm:choose` (kind `farm`) selects specific plots for a harvestable item.
The item selects the recipe. A request can apply this to a goal, a supply
or both. For example, to grow 12 more Corn on Allotment 2, use

```json
{
  "mode": "item", "item": "MelvorBase:Corn", "quantity": 12, "fromScratch": true,
  "gatherPlanting": true,
  "sources": { "MelvorBase:Corn": "farm:choose" },
  "farming": {
    "MelvorBase:Corn": {
      "plots": ["MelvorBase:Allotment2"],
      "compost": "MelvorBase:Fertiliser"
    }
  }
}
```

In the sources menu, `farm` on this option gives the `recipe`, required
Farming `level`, compatible unlocked `plots` and `composts` with bank
quantities. Each plot gives `id`, `name`, `available`, a readable `state`
and optional names for the `applied` and `selected` compost. Choose at
least one plot per item. Each plot can appear only once across a request.
An occupied plot stays unavailable for a different crop until freed.

Omit `compost` to use each saved selection when available. Use `"none"`
to skip fresh applications or an item ID to require that compost.
Omit the field for a category without compost. Compost already applied
stays in place for the current planting, even when the new choice differs.
The plan can include a `manual` step to change the selection or turn off
conflicting automation before a harvest. Auto Compost spends the automation
cost before attempting to take the item. The result names the chosen plots
and compost in `sources`. Farming summaries flag `chosenPlots`. Following
reuses the order and checks current plot states on every new save.

### Planting supplies

The `farm:saved` and `farm:choose` menu options include `planting` when
a plot is unlocked. This is a `PlanQuantity[]` of recipe ingredients
for one planting before preservation. Compost is separate. The result
omits menu details. Set `gatherPlanting` to `true` to let the plan
source missing ingredients and required compost, including when a crop
supplies another activity. New plans enable it by default. The player can turn it off. Omitted or false keeps existing plans limited to available
stock. Free action inputs disable the search for planting materials.
Wine still comes from stock. Pasture upkeep has its own setting.

Existing reserves, item lists and per-item source choices apply. For
example, adding `"MelvorBase:CornSeed": "buy"` to `sources` puts only
the missing seeds on the shopping list. Following updates the amount
on each save. A second plot can make compost during the first crop.
The forecast checks available crops and regrowth before preparing
another planting. Plot events spend the materials once and record them
in `passive`. The time and products of active suppliers are already in
`stretches`. Gathering seeds may itself complete a stock target, as
when Woodcutting produces enough logs before the next tree seed drops.

### Gold in the Planner

The optional `gold` object on a plan, list part or Following report
gives the example wallet’s `start`, `earned`, `spent` and `end` in GP.
It includes expected direct earnings, whole conversions, explicit bank
sales and completed upgrades, herd purchases and repairs. A blocked
order can show payments made before the block.
An unfinished upgrade has no charge. The list total combines the selected
parts and Following reports the active goal only.

On `fight` and `loot` steps, `directGp` is the expected GP paid by
combat, including eligible dungeon rewards. It is included once in
`gold.earned` and available to later orders. Selling items requires a
separate sale. Following checks a single enemy’s earnings against the
combat currency statistic, so other purchases or sales can change the
wallet without hiding the fight’s income.

`method` and `gpPerHour` identify the best net Money making activity
on the starting save. The same rate values replacement supplies across
alternatives and list parts. `replacementHours` is the time to earn
the GP spent at that rate. It does not change plan time or make an
unaffordable purchase possible. The rate and replacement estimate
are absent when there is no profitable method or when income alone
needs no price comparison. If a later order needs a quote, earlier
parts with income share it too. A comparison can use prices even when
the chosen route spends no GP.

### Shopping in the Planner

The explicit source key `buy` has kind `outside`. For example,
`{"mode":"actions","skill":"smithing","rows":["MelvorBase:SteelBar"],"count":100,"sources":{"MelvorBase:Coal":"buy"}}`
uses available Coal and adds any shortage to the shopping list.
The player obtains those whole copies separately. This choice applies
to item targets and ingredients. Automatic planning still reports a
blocked route if no source can provide the item. A `shop:…` source
is a specific in-game purchase that costs currency or ingredients.

By default `fightSupplies` is true. The plan makes or gathers missing
combat supplies. Set it to false to put missing consumables on the shopping
list for any fight, including a fight that supplies a skilling activity.
The plan uses available stock first, respecting `protectLocked` and
`keep`. For a non-dungeon kill count, including a choice of eligible
enemies or a single Guild task, it checks the selected chance of having
all supplies together through the remaining kills or the end of the
current assignment. The smaller amount of ammo with manual reloads
stays optional. The fight spends expected quantities and keeps the
remaining stock for later goals.

With `fightSupplies` enabled, the times for each tested fight include
gathering and crafting the extra stock. These steps show whole actions,
inputs and products in `stretches[].production`. Chosen item sources
still apply. If the calculator cannot find an independent supply route
for a safety margin it can still show a playable fight, its lower
coverage and the shortfall. Prayer Points can come from burning or
burial. The wallet-only alternative switches prayers off when the
points run out. With supplies disabled, shopping orders whole items
outside the plan and adds no time. It cannot buy Prayer Points.

Paired objectives, other measures, drops and estimates with an incomplete
stock check continue to budget for expected use on the example route.
Both modes respect free and banned items. `freeInputs` bypasses
restocking. A skilling row that spends the same item follows the usual
source rules. Observed save replay never creates a purchase.

A `sequence` goal can override the plan setting. For example,
`{"mode":"sequence","fightSupplies":false,"sequence":[{"mode":"drops","item":"MelvorBase:Bone","quantity":50},{"mode":"kills","enemy":"MelvorBase:Golbin","count":20,"fightSupplies":true}]}`
uses shopping for the first goal and plans supply steps for the second.
If making a shared ingredient needs combat and its consumers disagree
about fight supplies, the plan keeps the original order and explains why.

The optional `shopping` array uses the Planner’s `PlanShopping` format.
Each row gives the item, quantity, and estimates of `unitHours` and
`hours` from scratch when available, including the time value of GP at
the fixed Money making rate. The route time and wallet exclude
the cost of outside items. Each `get` stretch for an outside item has
an `outside` quantity. Totals cover only the chosen example and include
the whole route even for a shortened Slayer timeline. In an ordered plan,
`parts[i].shopping` gives the share for that goal.

On the tracking endpoint, `shopping` covers the active goal only. The
tracker recalculates it from the latest save. An outside receipt takes
zero simulated time, and Following still waits for the save to show
the required stock or recorded finds. The companion never buys an item
or edits the save.

Following processes one save at a time for the active plan. If several
arrive during a calculation, it next reads the newest one. The report's
`saves` counts processed updates. A superseded worker cannot replace a
new plan or restore a stopped plan.

### Planner bank reserves

`protectLocked` reserves the positive quantities locked in the starting
bank. New goal lists and one-off questions enable this by default.
Existing goal lists keep their previous setting. An omitted flag means off,
so older named plans retain their original bank rules.
`keep` maps qualified Item IDs to positive whole quantities up to
2,147,483,647. For example, `{"mode":"actions","skill":"smithing","rows":["MelvorBase:SteelBar"],"count":10,"protectLocked":true,"keep":{"MelvorBase:Coal":500}}`
leaves the greater of 500 Coal and the locked Coal alone, up to the amount
in the bank when the plan starts.

Supplies, recipes, food and equipment choices use the remaining stock.
Worn and stored equipment are separate. A goal to have an item counts
protected copies too. Starting from scratch still sets aside all initial
supplies. Free inputs keep their usual meaning. The optional
`reservedBank` map in the result and in Following shows the quantities
currently set aside, excluding the additional from-scratch restriction.

Following keeps the original reserve across saves and goal changes. New
copies above that amount can pay for later steps. If stock falls below
the reserve, the plan can use none of it until the balance recovers.
Running a saved plan again reads current quantities and locks. This
setting guides the planner only. The game can use locked supplies for
ordinary activities, so replay accounts for the stock it actually spent.

### Planner and combat level goals

Send `{"mode":"goal","skill":"ranged","targetLevel":75}` to train Ranged. Other keys are
`attack`, `strength`, `defence`, `hitpoints`, `magic`, `prayer` and `slayer`. Append
`"then":[{"skill":"attack","level":76}]` for an ordered list. Each leg starts with the
previous leg's levels, supplies and known assignments. A Slayer leg can exhaust those
assignments. Choose `mode: "slayer"` and a master to include future draws.

Set `loadout` to restrict the search for every combat leg, for example
`{"prayers":"none","imbuement":"none","nonConsumableToolbelt":true}`.
`"search"` permits an unlocked prayer or imbuement, `"none"` excludes it.
The toolbelt switch limits the search to items that are never used up.
These settings apply to a combat goal in a level list or a custom `advance`
window, to fights, paired fights, Slayer and the corresponding Guild tasks.
They also apply to combat loot and supplier fights when `alwaysBestLoadout`
is on or `bestLoadout` lists specific enemies. A Prayer level, Prayer pet or a fight requiring active prayers
rejects `"prayers":"none"`. Named plans keep
explicit restrictions when rerun. Omitting `loadout` selects the recommended
settings for the goal, normally both searches on and any owned tool allowed.

For `kills` and combat Guild tasks where prayers are optional, the paid search
replays leading setups with prayers off. It measures damage, supplies and
task credit again and rejects a replay with more deaths per hour. If the
leading setup would run out of Prayer Points, it can also search for different
gear without prayers on that enemy. This extra search excludes dungeons.
When both kinds of setup earn credit, `bestWays` can include entire routes
using only available Prayer Points or keeping prayers off throughout. These
comparisons apply to a pair when both goals allow it. Following uses the
selected rule. The explicit `"prayers":"none"` setting still excludes prayers
on every fight. Free inputs skip the resupply comparisons.

The search checks enemies, spells, equipment in the bank and saved loadouts, toolbelts
and slot requirements against the projected account. A simulated average equipment drop
does not unlock the item. The first search normally simulates up to six leading enemies.
A Slayer leg includes all eligible current assignments. Each combat level gained, including
a secondary skill level, triggers a new measurement of the shortlisted setups. New equipment
and enemies can trigger another loadout search. After the first five-level boundary,
the search checks equipment for the two leading fights at each training level. It can reuse
a measurement when the combat inputs match, even if a gathering skill has levelled or
the player earned Guild points within the same rank. This bounded search can miss a
better combination.

Job phases `training-screening` and `training-simulating` report `done` out of `total`.
During `training-rechecking`, `done` is the current level. The phases `training-equipment`
and `training-done` can occur more than once in a plan.

`baselineHours` measures the default route with ongoing setup checks. `bestHours` also
considers alternative openings and upgrades. Estimates include gathering time unless
`freeInputs` is true. The policy generally keeps a runnable setup when another change
would save less than a minute. Fight speed, supplies and loot use average rates.
A combat-only level plan omits `confidence`. Each training stretch has a row ID such as
`fight:MelvorBase:Ranged`. Use `stretches[].fight.loadout` to identify the setup. The
fight includes estimated kills, supplies, XP by skill, drops and any Slayer credit.
The client highlights changes from the preceding fight.

`GET /api/world/track` supplies `combatStep` and, while fighting, `combatFight` for the
current plan. Following uses actual saved levels to recognize a recommended switch.
Following starts with the first unfinished level in an ordered list. When a save
reaches the active target it also skips any other goals already reached, including
XP from offline play or another skill’s training. It plans the next one from
the saved inventory with the original free input, combat supply, loadout and
luck settings. A fully completed list leaves any active tracker in place.

For a `goal` plus `then` list, `levelList.position` is one-based and `levelList.goals` contains
`skill`, `skillName`, the current saved `level` and `targetLevel` for every entry.
`planHours`, `expectedHours` and `aheadHours` refer to the current goal. The
clock starts again on a handoff while `saves` and `driftEntries` accumulate
across the list. A blocked later goal can wait for an updated save. Stopping
Following discards the whole list.

### Planner and manual combat goals

Send `{"mode":"kills","enemy":"MelvorBase:MagicCow","measure":"hits","count":10,"minHit":30,"style":"MelvorBase:Melee","stance":"MelvorBase:Slash"}`
to plan ten hits of at least 30 HP against a Magic Cow using Slash. `count` is a positive integer.
The default measure is `kills`. Saved requests with just `enemy` and `kills` still work. Optional
`style` and `stance` use game IDs. `POST /api/combat/setup` with `{}` gives `allStances` with
the stance in `item` and its combat style ID in `sub`. The two filters must agree.

For one counter shared across enemies, send
`{"mode":"kills","enemies":["MelvorBase:Golbin","MelvorBase:MagicCow"],"count":500}`.
Defeating any combination of 500 of these enemies meets the goal. The host combines
`enemy` and `enemies`, removes duplicates and requires at least one known enemy.
An unknown ID rejects the whole request before it can replace the active job.

A group has a stable `enemies:<id>,<id>,...` key with sorted IDs. `skillName` joins
the names with “or”. `combat.enemies` lists the corresponding enemy references.
`combat.searchLimit` caps the number of eligible enemies compared with owned gear
at four, or five for evades. Area access and the requested hit threshold can narrow
the search further. Each fight row still names one actual enemy and loadout.
Following adds the changes in **all** selected counters, even for an enemy that
was outside the gear comparison. It starts fresh at each ordered goal.

| `measure` | Progress | Save counter per selected enemy |
|---|---|---|
| `kills` | Defeats | `CombatEnemyKilled` |
| `damage` | Actual HP removed by the player, including lost HP healed and removed again | `CombatDamageDealtToEnemy` |
| `hits` | Each player damage event removing at least `minHit` HP. This positive integer is required only here | None at a threshold |
| `evades` | Enemy attacks that missed the player | `CombatEvadedEnemy` |

The result's `combat` gives `measure`, `count`, optional `minHit`, and the display names for
the chosen style and stance. A single enemy keeps the key `enemy:<id>`. Each `stretches[].fight`
has expected `progress` in the requested units, `kills`, `loadout`, `supplies`, `xp` by skill
and `drops`. XP per hour and levels on the stretch refer to Hitpoints. Combat uses average
rates, so `confidence` is absent. Neither ward damage nor overkill contributes to HP damage.
The search keeps the Planner's gear choice and compares measured progress on other loadouts
from the seeded simulations. Evade goals also test setups that leave more time for incoming
attacks between spawns. A faster measured alternative must win fights and have no higher
simulated death rate than the usual winner for that search. The final comparison includes
time to obtain supplies. It can switch gear or make a scarce input.

The next step and alternatives name the stance, weapon (or Unarmed), spell and ammunition when applicable.
Each `fight` or `loot` includes the average `deathsPerHour` for the setup, even when using
saved gear without a loadout search. A positive value prompts a warning even when the
risky fight comes later. See also `slayer.risk` for the highest rate across the full route.

For a setup with observed deaths, `deathPenalty` describes what could be lost **if the
player dies**. `protected` means the setup prevents the roll. Otherwise the game picks one
of `slots` configured equipment slots uniformly. Each entry in `items` gives the slot ID,
item reference and a `stack` flag. Empty slots and slots occupied by other gear still
count in the denominator. The chance of any loss per death is `items.length / slots`.
The game takes the whole item or, for a stack, 10% of the quantity equipped at death
rounded down with a minimum of one. Estimates keep the gear intact and exclude the time
to restart or replace lost items. The same fields appear in Following.

`combatRisk` on a result gives the first-death estimate over the selected example.
Following rechecks its next combat step using current HP at each save. The game saves one
HP value shared with Agility and Thieving in the first region of Combat / Player. `savedHp`
is that value and `startHp` caps it at the first setup's `maxHp`. Each subsequent encounter
starts with the HP remaining after the last one, capped at its own maximum. Assume the
planned supplies are available and no healing or damage outside combat. When the
plan picks a different meal, replay the new food and its bonuses. The long-run
rates still come from the original setup.

For a route of whole kill targets or sampled loot fights, `kills` gives the total number
of kills replayed. A loot plan uses the example's kill count, so this is conditional
on the selected route. If a fight has a fractional kill or uses another measure, `kills`
is absent. Replay each fight for its displayed duration in that case, stopping before
the next tick beyond each boundary. `steps` counts combat stretches. `deaths` of `samples`
trials died at least once. `deathChance` is their proportion. `lossChance` averages the
slot odds on the first fatal setup across **all** trials, with zero for survivors.
A long or low-HP replay can expose a death and its `deathPenalty` even with a zero hourly
rate. A sample with zero deaths cannot establish safety.

The check uses 16–256 seeded trials, selected from the estimated work before sampling.
Missing health or setup data, a truncated route or exhausting the 200,000 event or 1,024
encounter budget omits the estimate. The replay leaves the rate tables unchanged.

When a fight's rate sample loses HP without reaching Auto Eat, a
longer order can still need food. The supply estimate projects that
net loss from starting HP to the Auto Eat threshold. It charges for
meals reached by the example, including across rank changes. A
shorter draw can finish before the first meal. The health replay
still simulates individual hits and healing independently.

If all completed health replays die and no separate check shows a
surviving finish, a proposed route returns `combatStopped: true`,
`reached: false`, `tracking: false` and an explanation in `outOfReach`.
It has no next action or ETA. A single encounter can still qualify
if it finishes in a separate timing trial, including an early drop.
The result is a sampling precaution. It cannot prove a fight is impossible.
A missing replay, some deaths or a supply shortage alone cannot trigger
this stop. When the whole route cannot be measured, a complete replay
of an immediate opening fight can still stop it. In this case the
message and `combatRisk` describe only that fight. A blocked proposal
leaves the current tracker in place.

During Following, the same check applies to the next fight. A new
`MelvorBase:CombatPlayerDeaths` in the saved statistics also stops
a tracked route containing fights, even if HP is now full. In either
case `GET /api/world/track` returns `status: "stopped"`, `tracking: false`
and a reason in `why`. It stays stopped until dismissal or a new plan.
The companion never issues in-game commands or assumes gear was replaced.

`combatStock` checks the **first combat stretch** of the example or the next active
fight in Following. With `drop: {item, quantity}` it runs until that many copies
of the item have dropped. Otherwise it replays the stated `kills` when present,
or the duration when absent.
The check restarts immediately after death with intact gear.
The stock check uses 16–256 complete trials. Allow up to 2,400,000
events for a known kill count or loot target and 600,000 for a duration. Missing HP,
no paid inputs or exceeding the event budget omits the check.
Kill goals use the same check to gather or order supplies. The estimate of combat
time and the chance of finishing a loot goal stay separate.

- `covered` of `samples` trials could pay every cost and retain setup bonuses with the
  stock available at the start. `coveredWithRefills` allows manually equipping ammunition
  dropped earlier in that fight. The game places loot in the bank. Earlier drops can
  fund later casts and auto-eating directly. If `drop` is set, the same drops
  determine both the length and the available stock. A fixed-length replay
  skips credit for the target item since its example used separate rolls.
- For each entry in `items`, `available` is spendable stock at the start, including
  equipment and toolbelt stacks after protecting bank copies. When earlier steps
  change this quantity, `planStart` gives the usable amount before the plan.
  Free items are omitted.
  `ready` is the proposed starting quantity. Equip it when `equip` is true. Optional
  `withRefills` is a smaller ammunition stack that requires reloading from drops.
  `reserve` is included in `ready` to keep bonuses active. It covers one charge for
  each active prayer or one copy of a food or charged item that grants bonuses.
- `prepared` counts trials covered by **all** proposed quantities together. It reaches
  the requested `chance` in the sample. This is a sample estimate. Attacks require
  their ammunition or rune costs even if the preservation roll succeeds. Auto-eating
  checks each entire batch. Stock and luck changes can reuse the same payment traces.
- If coverage falls short, `targets` supplies absolute item goals for **Plan extra
  supplies**. Each adds the shortfall to the quantity already owned, including
  protected copies. Prayer Points stay a separate wallet requirement.

`combatTiming` gives finish times for the first fight of a fixed,
non-dungeon kill goal or for a direct loot goal with a single combat
stretch. Following provides it when the current step is
the fight. The estimate starts at combat, excluding the time to make
or order supplies. It uses saved HP and assumes immediate restarts with
gear intact. A partial kill, a different measure or incomplete trials
omit this estimate. It is separate from route selection and `bestHours`.

- For loot, `drop` supplies the item ID (`item`), display `name`, remaining
  `quantity` and `byKills`. `kills` is the timeline's example. `byKills`
  counts trials that obtained the requested amount by that kill.
  Each replay runs to the actual finishing drop, even if it takes
  longer. The last stack can overshoot. Following counts new combat
  drops since the first save, including copies already spent or sold.
  The health check still uses the example kill count. An incomplete
  sample omits loot timing and allows a stock check of the example.
- `estimateHours` is the timeline duration through its last full tick.
  `medianHours` and `atLuckHours` come from the finish times of all
  `samples` trials for the stated `enemy` and target. For probability
  `p` (0.5 or the chosen `chance`), use one-based rank
  `min(samples, ceil((samples + 1) * p))`.
- `byEstimate` and `byLuck` count trials finishing by those two deadlines,
  including ties. Where paid inputs apply, `suppliedByEstimate` and
  `suppliedByLuck` count trials that also had enough starting stock for
  all costs and bonuses. These use the same `combatStock` replays,
  including its rule for manually reloading ammo. Both counts are out
  of all `samples`. Free inputs need no supply check.
- `uninterrupted.completed` counts replays that finished with the planned
  stock and no death. Death ends combat even with Protect Item. In this
  object, `byEstimate` and `byLuck` count these replays at the two original
  deadlines. To find `uninterrupted.atLuckHours`, sort their finish times
  and use the same rank out of **all** trials. `byFinish` counts uninterrupted
  finishes by that time, including ties. Both fields are absent if too few
  finish uninterrupted. These are first-fight counts. `combatRisk` samples
  the route separately.

For an unrestricted kill, damage or evade goal, `GET /api/world/track` reports
`combat: {measure, target, done}`. Progress uses the change since the first save, including
offline combat and partial fights. Kills retain `targetKills` and `killsDone` for older clients.
For one manual or Guild goal, `combatStep` gives the current instruction and stop
condition. `combatFight` gives the active fight's gear and expected yields. It is absent while
gathering supplies or after completion.
Style, stance and minimum damage cannot be established from the per-enemy counters.
For these estimates `combat.trackingNote` explains why `tracking` is false. Any previous
tracker stays active. Opening a named result also leaves tracking unchanged.

### Planner and Slayer assignments

`GET /api/world/slayer` reads the save for the picker. Each active assignment includes its
master and enemy, progress, length, extension, Auto Slayer, current access, completed count,
other masters sharing this enemy, blocks and the next draw probabilities. Repeated entries
add their probability to the same enemy. An inaccessible enemy can still be drawn.

Send `{"mode":"slayer","masterId":"MelvorBase:Allevia","measure":"tasks","count":2}`
to finish the current assignment and one more at Allevia. Use an active master from the picker.

| Measure | Target in the request | Target in `slayer.status` |
|---|---|---|
| `tasks` (default) | Positive `count` of additional completions, default 1 | Lifetime completions at that master |
| `coins` | Positive `count` for the desired wallet balance | The same balance |
| `level` | `targetLevel` from 1 through 120 | The same level |

The plan accepts one master and one measure. It cannot be combined with a second goal,
`then`, an enemy, or style and stance overrides. Set `freeInputs` to skip restocking.
Otherwise the route spends bank supplies and can gather, make or buy more. The forecast
uses current access, gear and combat rates throughout. It assumes the player follows
each draw and does not buy rerolls, extensions or blocks.

- `bestHours` uses the requested luck percentile. `slayer.samples` is 1 for a known
  assignment with fixed progress. Random cases use at least 128 reproducible samples,
  with equal representation per entry on the first draw. `slayer.reachedChance` is the
  fraction finishing, including blocked paths in the denominator. `medianHours` and
  `bestHours` are absent when the corresponding percentile falls short. If the event
  limit interrupts the calculation, `samples` is 0 and there is no chance estimate.
- `stretches` shows up to 32 steps from a single example at the selected percentile,
  or a successful example when that percentile is unreachable but some paths finish.
  `slayer.moreSteps` indicates a preview. The example's hours, kills, XP, coins, combat
  supplies and highest simulated death rate (`risk`, when positive) cover the full
  example. The example may end early when every route stops. `firstDrawHours`,
  `autoSelected`, `minLength` and `maxLength` describe the first completion when applicable.
- `fight.slayer` and `loot.slayer` report `paidKills`, coins and per-master progress when a
  kill pays. Combat rates can split a kill across two steps. The step that finishes the
  kill receives the credit. Each step's `xp` includes any Slayer XP earned.
  A shared kill pays each eligible master. A double on the last kill pays
  both points. Ordinary combat plans give credit through the current assignments and
  wait for a save to establish the next ones.
- `GET /api/world/track` returns the observed `slayer` status and the current
  `combatStep` and `combatFight`. It reforecasts from actual progress and the wallet
  on each save. Spending coins can increase the time left. A reroll earns no completion.
  A completed draw can give the same enemy again. Already satisfied, incomplete and
  unreachable requests leave the previous tracker in place.

### Planner and combat Mastery Guild tasks

Send `{"mode":"task","taskId":"MelvorBase:StrengthTask78"}` to `POST /api/world/plan`. A named plan
keeps the ID. Each run reads the current save, resolves the target and selects eligible enemies
from the task definition. Supplying manual combat overrides with the task returns HTTP 400.
The picker includes blocked tasks so the client can show `unavailable`. Examples include insufficient unlocked
prayers, an unmet dungeon requirement or no matching enemy in an open area.

For `requiresSlayer` tasks, `openEnemies` and `commonEnemies` include only active assignments
meeting the enemy and area restrictions. The requested combat style still applies. If all
matching assignments finish before the Guild task does, the plan reports the shortfall.
Following uses the actual Guild counter and checks new assignments on each save.

- `guildTask` in the result captures the starting `progress` and `max`. Each linked tier takes
  the greater of its own and the previous tier's progress, capped at its maximum. A completed
  tier contributes its maximum. The job plans `combat.count = max - progress`.
- `openEnemies` counts matching enemies in accessible areas. A qualifying hit requires enough
  enemy HP. For the measures shared with the Planner, the search keeps the Planner's
  first three enemies and adds candidates by measured progress with current gear.
  `searchLimit` caps the owned-gear comparisons at five enemies for evades and four for
  the other measures. The search can miss a faster or more affordable fight.
- `skill` is `task:<taskId>`. Tracking uses the absolute Guild counter for `combat.done` and
  `combat.target`, including offline progress and changes of enemy. Filtered kills and qualifying
  hits are trackable for these tasks. The current stance can prompt a warning but never awards
  progress. A completed rerun reports zero time, `next.kind = "done"`, and no stretches.
  It leaves any active tracker in place.

#### Combat healing, effects and Ward

These five measures belong to Guild tasks. Send the task ID, for example
`{"mode":"task","taskId":"MelvorBase:HitpointsTask99","protectLocked":true}`.
The manual enemy picker still accepts kills, damage, hits and evades.

| `measure` | What earns progress |
|---|---|
| `autoEat` | HP actually restored by Auto Eat, including heals where the food was preserved. |
| `lifesteal` | HP actually restored by stealing life from an enemy with attacks or effects. |
| `bleed` | HP the enemy loses to the player's Bleed before death. |
| `stuns` | Successful applications of Stun in the required player style. Sleep and hits during an existing Stun earn no extra credit. |
| `ward` | Damage prevented by the enemy's Ward on the player's attacks. Each hit counts the whole points prevented after resistance and before armour. Eligibility uses base maximum Ward. |

For `autoEat`, `combatFood` gives the selected combat food. Without a selection the
picker explains the requirement in `unavailable`. The fight needs this food even
at full preservation. A shared fight uses the same supply once for both tasks.
Following reads each saved Guild counter separately.

The search compares enemies using current progress rates and a second estimate
based on incoming damage, kills or enemy HP. It tries owned sources of the effect
and ranks the resulting simulations by task progress per hour. Estimates use
long-run averages. A fight can earn progress before its first kill.

#### Guild dungeon bosses

The picker returns `dungeon` for a guaranteed final boss and `timeLimitMs` when the game sets
a deadline. Send `{"mode":"task","taskId":"MelvorBase:MagicTask128","protectLocked":true}`.
The search checks entry requirements, keeps required toolbelt items equipped and measures
all waves with the chosen combat setup. The timer only covers the boss's own ticks, including
its spawn delay. Equality qualifies. A style restriction still applies to the boss.

- A dungeon fight's `kills` counts whole boss kills. Time, XP, supplies and completion loot
  include the whole run. The planner omits incidental Slayer assignments in dungeons.
- `fight.dungeon` gives `area`, `boss`, the number of simulated boss kills in `samples` and
  a `deadlines` entry for each timed task credited in the step. Each entry gives `goalId`,
  `timeMs`, `inTime` and `targetChance`. The latter follows `luck` separately for each task.
  At least one simulated success is required. With probability `p = inTime / samples`,
  the chance of at least one success in the step is `1 - (1 - p) ** kills`.
  Attempts are treated as independent. Rare successes have greater sampling uncertainty.
- For a timed kill, `progress` and paired credits give the fraction of planned work toward
  the chance target. A pair can share a run while applying two deadlines separately.
  Following checks the active dungeon and reads actual completion from the saved Guild
  counter. A fresh estimate starts at the entrance, even during a partial run.

#### Prayer Points in Guild fights

Send `{"mode":"task","taskId":"MelvorBase:PrayerTask29"}` to plan the remaining base
points against eligible enemies. The style on this task belongs to the **enemy**.
`prayerPoints` is a Guild result measure. The manual enemy picker accepts kills, damage,
hits and evades.

- `minPrayerCost` is the minimum combined base cost of the active prayers. It is 1 for
  spending tasks and 2, 6, 10, 14 or 18 for the restricted damage and evade tasks. A task
  that needs more than the unlocked prayers and slots allow shows the limit in `unavailable`.
- `fight.prayerBaseCost` is the chosen combined base cost. `fight.prayerActivation` is the
  wallet amount the model requires to cover one charge of each prayer with modifiers.
  A player or enemy attack turn can charge different prayers. Spending goals count base
  points even when the charge is preserved. A shared fight must meet both tasks' conditions
  and charges the wallet once.
- `fight.supplies` reports the estimated Prayer Points used after modifiers and preservation.
  World plans spend these from the wallet. They can bury whole items and use Firemaking to
  replenish it. With `freeInputs`, the estimate remains visible and the wallet stays untouched.
  Following reads the Guild counters for progress and the combat consumption statistic for costs,
  so earning points between saves does not hide combat spending.
- For combat level goals, including groups, damaging hits earn XP throughout
  a fight. Only completed kills pay the enemy's armour and ward XP bonus,
  loot, direct GP and Slayer credit. The trained skill leads `fight.xp`,
  followed by side XP. A step can show XP and supplies with zero kills.
  Times, hit XP, spending and amounts per kill are averages. Changing
  equipment or burying an item can continue the same enemy. Changing areas,
  switching enemies or gathering supplies starts a new fight.
- Combat training schedules whole actions for supplies. When stock covers
  less than a minute or one average kill, the plan can gather in advance
  and replenish other inputs for the next decision in the same trip.
  It uses stock first if it covers that decision, no refill is available
  or a different food can take over. Shopping and passive sources keep
  their own timing.
- `fight.firstAttack` and `loot.firstAttack` appear when average
  spending on a step would leave at least one item short of an attack.
  Each lists the paid ammo and runes needed to start. Equip one piece
  of ammo for a weapon that uses it. Keep the full cost of the spell
  and its imbuement in the bank, adding any shared rune costs together.
  The game checks the spell before rolling preservation. A shortfall
  after the cast can end the imbuement's bonuses.
  The planner compares setups and fills orders using the larger of
  this opening amount and expected use per item. It spends only expected
  use. Reserved stock stays protected and free inputs have no opening
  requirement. Later attacks and reloads can still need extra supplies.
  The separate `combatStock` check estimates that risk for the first fight.
- For automatic combat training where prayers are optional, the search
  keeps a measured setup with prayers off if points may run out before
  the next level. When comparing the two, it prices the missing points
  for the batch. One ready burial only pays for the points it gives.
  Pinned setups keep the chosen prayers.
- With `combatSuppliers: true`, a Prayer level goal or a Guild fight that requires
  active prayers can gather items for burial or Firemaking in combat. For a pair,
  both tasks must require active prayers. The supplier always disables prayers,
  including when searching owned gear. It pays for its own food, ammunition
  and runes without another fight. It earns
  no credit toward those prayer requirements. Its `loot` entries use average drop
  rates and omit `chancePerKill`. Leave this option off to use the bank, recipes
  and skilling alone. Training other combat skills can compare a setup without
  prayers when the wallet is low, provided the simulated death rate allows it.

#### Two Guild tasks

Send `{"mode":"task","taskId":"MelvorBase:AttackTask103","secondTaskId":"MelvorBase:DefenceTask120"}`.
Use two distinct combat Guild IDs. Missing, duplicate, unknown or blocked choices and manual
overrides return HTTP 400. A pair with incompatible restrictions is valid and needs separate fights.

- For the second picker, `GET /api/world/combat-tasks?withTaskId=MelvorBase%3AAttackTask103`
  counts accessible enemies common to both tasks after accounting for styles and stances.
  This is a hint before gear, hit thresholds and supplies are checked. If the first task has
  left the picker, the list still refreshes and omits `commonEnemies`.
- `skill` is `task:<taskId>+<secondTaskId>`. Paired results use `guildPair.tasks` in request order
  instead of the single `guildTask` and `combat` fields. `guildPair.canShare` indicates a checked
  loadout that can advance both remaining counters. `guildPair.sharedHours` is the duration of
  fights credited to both in the chosen plan. `savedHours` compares the total time against
  `baselineHours`, the quicker of two orders in which each fight advances just one counter.
  Both orders have the same starting bank and candidate loadouts as the combined search.
- A fight's `guildAdvances` maps each qualifying ID to its expected gain in its own units.
  The scalar `progress` is omitted. Kills, supplies, XP and loot apply once per stretch.
  The timeline breaks when a task finishes, even when the next fight uses the same gear.
- `GET /api/world/track` reports both current absolute counters in `guildTasks`, the latest
  instruction and stop condition in `guildStep`, and the active fight's details in `guildFight`.
  Completion or a depleted supply prompts a fresh choice. Rerunning with one completed task
  plans just the remaining one. If both are already complete or the goal is out of reach, the
  existing tracker stays in place.

#### Two enemy goals or an enemy goal with a Guild task

Both `kills` and `task` accept one additional goal. Use `secondTaskId` for a Guild task or
`secondFight` for an enemy goal. The latter requires `enemy` or `enemies` and a positive integer count
and accepts the same measure, style, stance and hit threshold as the first. For example,

```json
{
  "mode": "kills", "enemy": "MelvorBase:Golbin", "count": 10,
  "secondFight": { "enemies": ["MelvorBase:Golbin", "MelvorBase:MagicCow"], "measure": "damage", "count": 400 }
}
```

- Pairs containing a manual goal use a `pair:` skill key. The two entries in `combatPair.goals`
  stay in request order. Each has an `id`, `name`, `measure`, `max` and `progress`. A Guild entry
  carries `guild` and its saved absolute progress. A manual entry carries `combat`
  with either a sibling `enemy` or a list in `combat.enemies`.
  Its ID is `manual:1` or `manual:2` and its progress starts at zero on each run.
- A fight's `combatAdvances` maps goal IDs to their separate gains. A fight can count for both goals
  when the enemy and setup qualify for both, even when their measures match. Each stops at its own target.
  `canShare`, `sharedHours` and the separate-fights comparison work as for two Guild tasks.
- Tracking returns `combatGoals`, `combatStep` and `combatFight`. It keeps each manual goal's
  original per-enemy counter across saves and replans. If either goal has a `combat.trackingNote`,
  the whole pair is estimate-only. The previous tracker stays in place. Guild counters remain
  usable for filtered measures because the game records progress on those tasks directly.

Across goal types an immediate supply recipe can be `next.kind = "get"`. Its `what` includes the
action and number of uses. A later recipe splits the surrounding fight or activity so the `get`
entry appears before the stretch that consumes those supplies.

### Planner and combat loot

For example, `{"mode":"drops","item":"MelvorBase:MagicCowhide","quantity":5}` asks for five
new Magic Cowhides. The quantity must be a positive integer. The plan uses the Planner's
accessible enemies and defaults to the current combat setup. Expected yield, including the cost of
resupplying, seeds the search. It compares finish times at the requested `luck` level,
including the first fights in the comparison table. The result includes `quantity` and
uses `drop:<item id>` as its `skill`. The tracker subtracts the starting save's
`CombatItemGained` statistic from the current one. Loot from any enemy counts even after a sale or use. Starting inventory
and items obtained through skilling do not count.

Set `combatSuppliers: true` to allow fights to supply missing skilling inputs in level,
action, item and advance plans. The default is off. `freeInputs` bypasses gathering. Combat can supply a
recipe ingredient. Fight supplies come from the bank, recipes or skilling
unless the request puts them on the [shopping list](#shopping-in-the-planner).
Phase `fighting` reports `done` and `total` for the eligible enemies that still need
simulation. Each ordered goal uses the projected levels, owned gear, access, food
and unfinished Slayer assignments available at its start. `fromScratch` keeps owned
equipment eligible while setting aside supplies. Protected bank copies remain
unavailable. The next save updates the search from the actual inventory.

Set `bestLoadout` on the request to compare owned gear for particular
loot enemies throughout the plan. For example, `"bestLoadout":
["MelvorBase:MagicCow","MelvorBase:Golbin"]` checks both enemies for
Bone. A list uses the same IDs for every goal. Each ID must identify an
enemy. Only accessible sources for the item being planned can enter a
search. Duplicate IDs have no effect. Other eligible enemies can still
supply the item with compatible saved gear. To require a particular
enemy, set `sources` for that item.

Set `alwaysBestLoadout: true` to compare owned gear for loot with the
compatible saved setup. This applies to `drops`, combat-item Guild tasks
and any supplier fights enabled by `combatSuppliers`. By default these
fights use the saved setup alone. The automatic search checks up to four accessible
droppers per item, ranked by average yield per kill. If both options are
set, the solver adds the named enemies outside those four. Other enemies still
offer the saved gear if it meets the restrictions. The job reports phase
`loot-gear` while searching. A setup can also have an alternative for
scarce supplies or a faster measured kill. The timing comparison includes
the food, ammo, runes, Prayer Points and other supplies for each setup.

For a searched fight, `stretches[].loot.loadout` carries the same equipment
and stance details as `fight.loadout`. An absent loadout means saved gear.
`loot.prayerBaseCost` and `loot.prayerActivation` describe active prayers.
Following shows `combatStep` and `combatLoot` while the next step is a loot
fight with this option on, a saved-HP estimate or a setup with observed deaths.
New saves update the available gear and stock.
Replay of what the player actually did still uses the saved setup.

When planning whole kills, the current food must cover the next kill. Otherwise the
planner checks other stocked food and then meals it can make. It orders ingredients
up to the next stock or shop limit, checks the cost of the batch and chooses again
when supplies run out. It can switch meals partway through a fight sequence.

On either route a fight for loot has `stretches[].loot`. When `chancePerKill` is present,
`target.quantity` is the actual stack total on this example route, including any excess
from the last kill. `minStack` and `maxStack` bound a positive payment, after doubling.
A fight can consume the target too. The UI shows those costs separately. Direct goals
count gross loot. A skill needs enough left in the bank. `kills` uses average speed and
can include part of a kill at a level or supply boundary. `supplies` (including food),
`xp` by skill and `otherDrops` use average rates. Levels on the stretch refer to Hitpoints.

`lootForecast` describes the selected route. Older saved plans may omit it.

- Outside the Hunting journal, `samples` is 1 for fixed stacks or up to 256 for random loot. Branches with little
  probability can get fewer samples. `approximate` flags a folded branch or a large
  block of kills sampled with a normal approximation.
- `reachedChance` is the estimated probability of finishing with these supplies. It is
  null for a list of goals or a fixed time window. A single goal below the selected
  probability returns `reached: false` and no finish time. Random drops can yield
  `confidence` with median, selected time and chances by time. Fixed drops alone omit it.
- `deathChance` uses `combatRisk.deathChance` when available. Otherwise it estimates at
  least one death over the example’s loot fighting time from full health, using measured
  lifetimes or the average rate. This fallback is null if the simulator observed no deaths.
  Each stretch reports `deathsPerHour`. The time estimate assumes immediate restarts with gear intact.
  Death stops combat in the game and can cost equipment.
- A time or event limit returns `samples: 0`, no ETA or partial timeline for that goal,
  and leaves the existing tracker alone. A window that hits the limit reports a job error.

With `combatSuppliers` in `advance`, a late delivery leaves less time to train. A skill's
`savedHours` measures how much time the plan saves on the reference goals with at least
the selected chance. The example timeline comes from that outcome. Following starts a
separate estimate to the selected skill's reference level. It reviews the plan again
after the requested window.

### Planner and combat references in Advance mode

```json
{"mode":"advance","hours":2,"goals":[{"skill":"ranged","level":75},{"skill":"hitpoints","level":87}]}
```

- Omit `goals` for the generated skilling set. To extend it, send the skill keys and
  levels from `GET /api/world/goals` plus the extra references. Provide just combat
  references to compare those skills alone. Mixed lists also consider skilling
  activities that could help a reference indirectly. The window needs a positive
  number of hours. An explicit list must be nonempty. Use levels from 1 to 120,
  including fractional progress within a level. Repeated skills use the highest
  target once. Farming, Ranching and Agility are unavailable as references.
- Each requested combat skill adds a search for eligible enemies and equipment.
  Training progress includes the optional display name `trainingSkill` on the job.
  Skilling-only plans skip these searches. `combatSuppliers` applies to skilling
  inputs and Prayer replenishment. Prayer supply fights use the same average
  drops and gear restrictions as in a level plan, with prayers off even in Following.
- `bestHours` measures total time saved across the references by the chosen plan.
  `baselineHours` measures the default plan for that same skill. Top-level
  `savedHours` is the difference. Each `referenceGoals[]` entry has its own
  `savedHours` contributing to the total. `hoursNow` is the initial estimate, zero
  for a completed reference and absent or null when no rate is available.
- For combat, `combatXpPerHour` is the fastest eligible simulated rate at the
  starting save. It is zero for a completed or unavailable reference. `creditedXp`
  counts XP in that skill up to the target, including secondary XP from other
  activities. Divide it by the positive starting rate for this reference's
  contribution. One fight can advance several goals, so the sum can exceed the
  window. Skilling also credits faster activities unlocked during the plan.
- The example in `stretches` uses the actual projected setups and rates. A combat
  route stops at its own target or the window, whichever comes first. `reached`
  in this mode means the window makes progress. When no plan makes progress,
  `outOfReach` explains why and Following keeps the previous plan.
- Following works toward the selected reference, even if it takes longer than the
  window. `referenceLevel` gives the effective level to one decimal place and
  `targetLevel` its whole-level ceiling. `combatStep` and `combatFight` give the
  next instruction and setup. A Slayer reference can earn credit from known
  assignments while the next level still needs future tasks. In that case
  `status` is `needs assignments` and `planHours` is absent or null until enough
  tasks are known. Use mode `slayer` and a master for a forecast with future draws.

### Planner and offline progress

Plans assume the player can act on each instruction. Named plans keep their saved answers,
including any historical offline stretches. Opening a plan strips `awayHours` from the saved
question. The planning window in `advance` is still set by `hours`.

Following uses save timestamps and the game's online and offline activity counters. A new
save after the planning window, or a return past the estimated finish, triggers one search
from the actual state if the goal is unfinished. In `advance` this reviews the chosen skill's
reference goal. A fresh request ranks all skills again. `replanned` reports a new search and
`switched` says whether it beat the current route by enough to change it. If the new route
can finish the goal before the pending detour ends, Following can go straight to the activity
even for a small saving. A duplicate save or a completed goal needs no search.

### Planner and watched drops

For level goals, `bestHours`, `baselineHours` and `savedHours` compare both routes at the
requested luck level. Thieving and Hunting can watch a drop that covers the last missing
unit for an upgrade. The winning tree supplies `confidence`, including the probability of
reaching the goal by each quoted time. `stretches` shows one possible timeline, preferring
the route without drops or deaths for skilling alone. With sampled Thieving or combat
supplies, it shows an example near the selected time. Each alternative starts with its
named activity or upgrade and follows the default policy afterwards. The
comparison replays watched drops and combat supplies at the requested luck
level. A faster opening can win after the search budget runs out. Following
then adopts the winning opening and its forecast. For a one-off Thieving
upgrade the arrival rate uses the whole drop table for the chosen activity,
including same-area pickpockets. Offline death risk still uses the simulator.

Skilling level and pet goals gather missing equipment through the same
supply steps as an item goal. `freeInputs` waives activity inputs, including
those of a supplier. Equipment and the recipes that provide it still need
the actual items, currency, shop access and remaining purchases. A gear
order can earn Agility Marks, with technique levels affecting course
rates. Mark drops use their mean yields. Each leg starts with the supplies
and XP left by the preceding leg. The route pays for whole actions while
obtaining gear, credits XP as it goes and stops at the goal even if the
item has yet to drop. The equipment price used to rank candidates adds
no time to the actual steps. Gear alternatives include `equipChance`
from 0 to 1 when gathering is required. This is the chance of equipping
the gear before the plan ends. `detourHours` is absent for these orders.
The timeline exposes the materials through `stretches[].production`,
including when the top-level `production` field is absent. After the gear
arrives, recipe level goals continue in whole actions. Other level
training can show fractional actions at its measured rates.
Following retains the order across saves and checks the updated stock.

For a Mastery Guild rank offered on a skilling level plan, the time
estimate used to compare offers does not add a separate detour.
The route gathers the actual ingredients and works through the selected
tasks in whole actions. Recipes need the full bill before preservation.
XP, bank balances and task counters change along the way. A single batch
can count for several tasks. Item gains count even if spent later.
Cooking tasks count primary output and Fishing tasks count successful
catches. Expected rates can give fractional progress between saves.
Following reads the new counters and inventory from each save.

A qualifying step sets `stretches[].production.guildRank` to the rank
name. Ingredient suppliers have their usual materials display.
Earning the rank adds a zero-duration `get` row labelled “Rank earned”
at the same time as the last activity. Ending the plan earlier leaves
the work unfinished. These rank orders have neither `equipChance` nor
`detourHours`. Other goals can still compare optional Guild ranks
using estimated supply times.

An ordinary skilling activity can earn the same “Rank earned” entry,
including while it supplies another goal. These steps keep their own
activity label. The plan applies the new rank to subsequent actions
and carries the updated counters into the next goal. Progress uses
expected yields, except where the plan has rolled a particular item.
In that case only the simulated drop counts toward item and sale value
tasks. Agility counts a course once per lap, regardless of path.

Fights also count combat skill levels, Prayer loot and completed
Slayer assignments. This includes training and fighting for supplies.
A rolled drop credits the full stack on the kill that pays it,
including any excess. Side loot uses its expected quantity. Spending
the drops later leaves the lifetime count intact. The earning event
can split one fight into two stretches. Following recognises the
planned rank from the next save.

A measured fight advances matching Guild tasks even when the goal
is a different fight, a drop or a level. Each linked tier starts from
its own saved or inherited progress and counts an event once. A kill
counts on defeat. Damage, hits and other events use measured rates.
The last kill of an assignment still qualifies. If the plan substitutes
another meal, it skips the auto-eat healing estimate for that stretch.
A promotion can combine points from several tasks. It appears only
when the projected work and any required rolls have earned it.

Farming counts crops and levels while supplying other goals as well
as during passive training. A crop can earn an item rank before the
harvest awards XP. The stack was fixed at growth, with the expected
doubling applied at harvest. The recipe counts once after automatic
composting and replanting. A paid Grain Mill batch also counts toward
level tasks. Following confirms promotions from the saved rank, even
when that save completes the goal. A projected pet date confers no
unlock or bonus.

A lifetime item requirement can open another selected recipe between
levels. For example, a Herblore level plan can switch potion tiers
on the batch that earns the required number of bottles. The supply
order covers work up to the next recipe decision, including the full
ingredient bill to start the last craft. If a promotion would cut an
order short, the level planner also compares the full order and keeps
it when the time saved justifies any extra steps. When the
plan changes recipes, `next.until` describes the total production
target. Following checks the saved lifetime count, so using the
bottles leaves the unlock intact. A matching skill and earned rank
is a milestone. A different rank that changes rates can trigger a
new search.

Hunting's **Best in bank** checks the usable stock after reserves
at each decision. Spending the last whole trap or acquiring the first
can change the choice, even during one plan. A specific trap selection
still requests that trap when the bank runs out.

Skilling level plans also gather the items for a shop upgrade. The
supplier may only spend currency above the purchase price. Both
balances are checked again before the shop takes payment. A short
wallet cannot be covered by an estimated GP rate. Free action inputs
do not waive the shop bill or the item costs of a supplier's conversions.
The `get` row for a shop upgrade includes `payment`, a list of item
and currency quantities spent together. It is absent from ordinary
supply rows and older plans. A protected copy counts toward the
`next.neededItems` target but cannot pay the shop. If gathering earns
the target XP first, the player keeps the materials and currency and
there is no purchase. An order still gathering stock has neither
`equipChance` nor a separate `detourHours` estimate. Following checks
the current stock and saved purchase count before moving on.

When an initial upgrade is priced as a detour, `next.neededItems` lists the unmet
costs. Each entry has an `item` reference and the full `quantity` to have
in the bank, including any copies set aside for the plan. For missing gear the `get` instruction includes both getting
and equipping it. Equipment in stock keeps the `equip` instruction. The
item shortcut fills the form with `fromScratch` and `freeInputs` off. It
does not start a job or replace Following. A separate item plan can differ
from a detour priced at average rates. When the first activity gathers
gear, the shortcut also lists that gear if the example equips it before
the XP target. The activity and its stop condition stay visible.

`confidence.responses` lists the first conditional actions. Older saved plans may omit it.
Each entry gives the source `activity`, `item`, whether it `dropped`, the window end
`byHours` from the start, whether to act `onReturn`, the action `what` and the probability
`chance` from 0 to 1. These values stay with the original plan.

`GET /api/world/track` returns the current `responses` in the same format, with `byHours`
measured from the latest save. Following checks the activity and item gains, including
items already spent on an upgrade. A miss waits for the decision that closes the window.
One save can settle several decisions. On return, progress includes actual offline play.
Remaining odds and `planHours` use the observed XP, equipment, supplies
and time left. When there is a forecast, `reachedChance` is the probability of reaching
the goal. If it falls below the requested luck level, `planHours` is absent and the
status is `off track`. An outcome can still appear in `responses` if it misses the goal.

A list preview estimates total time by adding the individual times at the chosen luck
level. Each later goal in that preview starts with the example timeline's inventory.

## Adding / changing an endpoint

1. Decide the response shape and add/adjust it in **`ui/src/api/types.ts`**.
2. Add/adjust the matching **DTO record(s)** in `src/Melvor.Host/ApiModels.cs`.
3. Add a route in `ToolHost.Build` and a method on the relevant **View** that builds the DTO from
   Core/Calc data.
4. Add the typed helper to **`ui/src/api/client.ts`**.
5. Verify: `dotnet test`, `ui` typecheck/build (`npm run build`), then `tools/publish.sh` (see
   `AGENTS.md`). If symbols changed, reindex with codebase-memory-mcp.

## Updates

The exe's version comes from the release tag (`MELVOR_VERSION` → `tools/publish.sh` → `-p:Version`); other
builds are `0.0.0-dev` and never check. `Melvor.Host/Updates/UpdateChecker` reads
`/repos/ForestSquirrel/MelvorII-Companion/releases/latest` and only offers an automatic update when the
`MelvorIICompanion.exe` asset has GitHub's `sha256:` digest and a download URL under that repo. "Update
automatically" makes the app copy itself to `%TEMP%\MelvorIICompanionUpdater.exe` and start it with
`--self-update` (`src/Melvor.App/Updater.cs`): a console window that waits for (then kills) the app, downloads to
`<exe>.new`, verifies the SHA-256, renames `<exe>` → `<exe>.old` and `<exe>.new` → `<exe>`, and starts the new
version with `--after-update` (which waits for port 51770 so localStorage survives). Once the new process opens
its window (any version does so only after its host is up) the updater deletes `<exe>.old`; if it exits before
that, or any earlier step fails, the updater rolls back and restarts the old version. As a fallback the app also
deletes `<exe>.old` and stale updater copies at startup.

## Gotchas

- Object IDs cross the wire as full form `MelvorBase:Foo`; the host qualifies bare ids with
  `GameData.Qualify("MelvorBase", id)` and the UI encodes them (`encodeURIComponent`) in paths.
- Icons: data stores `res://` paths without the scheme (e.g. `Assets/Items/CopperOre.png`); the
  host serves them with a `.webp` extension — use `iconUrl()` from `ui/src/api/icons.ts`.
- `204 No Content` (`PUT /api/saves/selected`) deserializes to `undefined` on the client.
