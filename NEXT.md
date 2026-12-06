# NEXT.md — Planner v2 backlog (branch `planner-v2`)

Agreed order of work; tick items off as they land.

## 1. Whitelist / blacklist (in progress)

- **Whitelist** — items the planner treats as always available and unlimited: no step, no shopping line, zero
  cost in "self-sufficient" scoring; shown as "free inputs used" in the ledger. Prepopulated with **farming
  produce** (everything Farming gives). Global, persisted. Applies with "count bank" on or off.
- **Blacklist** — items the planner treats as nonexistent: a row whose main product or an input is blacklisted is
  ruled out (byproducts don't count — blacklisting a gem must not kill Mining). A goal targeting one gets a note.
  Prepopulated with the pickaxes: **Stoner's, Essence Imbued, Infernal, Gemstone**.
- Repro cases: "get 1× Agility Potion P1-A, do not count bank" (messy herb/vial/sand chain);
  "Smithing → 70, fastest (inputs free)" picks Stoner's pickaxe (needs geode drops).

## 2. Openables and shop as item sources

- Openables (geodes, chests…): item X from openable O at expected yield per open; O sourced recursively. Opening
  time ~0. Warn on drops under ~1% (expected values hide variance). The acquisition index already knows them.
- Shop: requirement-gated (e.g. Pack of Vials needs the Crafting "Skilled Crafter" mastery milestone).
  **GP is treated as free** (show total spent). So Sand Buckets resolve to shop on their own; vials resolve to
  shop or crafting, whichever is faster (either beats thieving).

## 3. Farming as a passive parallel lane

- Config: plots per category the planner may use, compost/fertiliser choice.
- Runs alongside the main path (adds no wall time); throughput capped by plots. Missing seeds become the first
  step. If a step needs produce faster than plots grow it: show a wait, or use another allowed source.
- Report Farming in its own section instead of inline herb steps.
- Read MI2 farming logic (`Farming.cs`, decompiled game) before designing.

## 4. Ranching — same idea as farming, bounded by the save

- Uses **only the pastures and animals the save holds**; reports outputs from that config only. It cannot assume
  pastures are built or animals bought.
- May **suggest** a change as a hint (listing what it would take: cost, building, animal), but the suggestion
  engine is **bounded to one pasture / one animal type** per hint — otherwise it would always propose redoing every
  pasture for whichever animal gives the plan's outputs.

## 5. Farming / Ranching skill-level goals on game logic

- Level goals for Farming and Ranching currently use calculator rates (XP/h of a row as if it were an active
  action). Rework them to game logic: passive growth/production cycles over plots/pastures, XP per harvest/cycle.
