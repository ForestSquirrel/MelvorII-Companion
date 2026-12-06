# NEXT.md — Planner v2 backlog (branch `planner-v2`)

Work through the sections roughly in order; tick items off as they land. Each item keeps its live-save repro
when there is one: re-run it before and after the change.

## Done

- [x] **Whitelist / blacklist** (`676b3b2`). Whitelist: free and unlimited items (default: every Farming product).
  Blacklist: ignored items (default: Stoner's, Essence Imbued, Infernal, Gemstone pickaxes, damaged + repaired).
  "Item lists" dialog; persisted in localStorage; seeded from `GET /api/plan/lists/defaults`.

## 1. More item sources

Today the planner only knows calculator rows, enemy drops and the manual "buy" choice.

- [ ] **Shop as a source.** Requirement-gated (e.g. Pack of Vials needs the Crafting "Skilled Crafter" mastery
  milestone). **GP is treated as free** (show total spent). Sand Buckets should then resolve to the shop on their own;
  vials to shop or crafting, whichever is faster (either beats thieving).
  Repro: "get 1× Agility Potion P1-A, do not count bank" still takes Bucket of Sand from Thieving (Craftsman).
- [ ] **Openables (geodes, chests…) as a source.** Item X from openable O at expected yield per open; O sourced
  recursively. Opening time ~0. Warn on drops under ~1% (expected values hide variance). The acquisition index
  already knows them (`AcquisitionTree`).
- [ ] **Item upgrades as a source/recipe.** `ItemUpgrade` objects (124 in data) are recipes too: e.g. Plagueheart
  Amulet = kill Plaguewings for the parts, then Crafting → Upgrade.

## 2. Skill-level goals and the bank

- [ ] **Bug: "counting inputs" ignores what the bank holds.** Repro: Smithing → 70, counting inputs, picks Rune
  Daggers although Rune Lanterns are faster, and the bank holds enough inputs for either. Likely cause (unverified):
  `Planner.SelfSufficientScore` prices every input at its from-scratch `UnitHours` and never looks at bank stock.
- [ ] **"Count bank" checkbox for level (and action) goals**, like item goals have. On: inputs the bank holds cost
  nothing in scoring and come from the bank; off: as today.
- [ ] **Show bank-covered vs acquired portions of a step** (UI; only with "count bank" on). E.g. "Craft 200 X with
  bank contents (lasts Y h)" then "Craft 300 X with full path". Needs the planner to split the step (or report the
  point where bank inputs run out).
- [ ] **Potions handled properly.** Judge a path without potions (or with the ones already in the bank) against one
  that includes crafting the potion as a step, and pick the faster in total time. Today toolbelt consumables are
  "used as equipped and not counted as inputs".

## 3. Combat in the planner

- [ ] **Bug: best-loadout search in the planner always uses the live save's potion**, as if the loadout search
  didn't account for it. Check what `SimView.BestLoadout` passes for toolbelt/potions vs the Combat sim's finder.
- [ ] **Combat mastery tasks as plannable goals.** E.g. "Kill enemies using Ranged style ×50 (11 / 50)" + enemy
  requirements: pick an eligible enemy (Live & Stats → Masteries already lists them, `GET /api/mastery-task/enemies`)
  and time the kills with the combat sim engine, as drops and combat training already do. Today they become notes.
- [ ] **Consumables as plan steps.** Potions, other consumables, food and ammo a fight uses become steps (made or
  bought), not free. Needs a toggle or a cutoff/heuristic: trying every combination with timing would make the
  search far too long.
- [ ] **Self-feeding fights** (follows from the item above). A fight's drops are byproducts that can cover its own
  uses: shooting Arrows X at an enemy that drops Arrows X feeds itself. Drops are RNG, so count
  `(Arrows X dropped − 1 SD)` as self-sustained and make the rest.

## 4. Farming as a passive parallel lane

- [ ] Config: plots per category the planner may use, compost/fertiliser choice.
- [ ] Runs alongside the main path (adds no wall time); output capped by plots. Missing seeds become the first
  step. If a step needs produce faster than plots grow it: show a wait, or use another allowed source.
- [ ] Report Farming in its own section instead of inline herb steps (the whitelist covers produce until then).
- Read MI2 farming logic (`Farming.cs`, decompiled game) before designing.

## 5. Ranching — same idea as Farming, bounded by the save

- [ ] Uses **only the pastures and animals the save holds**; reports outputs from that setup only. It cannot
  assume pastures are built or animals bought.
- [ ] May **suggest** a change as a hint (what it would take: cost, building, animal), but each hint changes **at most
  one pasture / one animal type**. Otherwise it would always propose redoing every pasture for whichever animal gives
  the plan's outputs.

## 6. Farming / Ranching skill-level goals on game logic

- [ ] Level goals for Farming and Ranching use calculator rates (a row's XP/h as if it were an active action). Rework
  them to game logic: passive growth/production cycles over plots/pastures, XP per harvest/cycle.
