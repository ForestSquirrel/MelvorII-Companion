// SPDX-License-Identifier: MIT
// Exercise the real TypeScript request mapper and route projections without a browser or a save.
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { runnerImport } from "vite";

const load = async path => (await runnerImport(fileURLToPath(new URL("../src/" + path, import.meta.url)))).module;
const { loadoutResults, loadoutDelta } = await load("data/loadoutResults.ts");
{
  assert.deepEqual(loadoutDelta(75, 100), { better: false, change: "−25", percent: "−25%" });
  assert.deepEqual(loadoutDelta(7500, 10000, true), { better: true, change: "−2,500", percent: "−25%" });
  assert.deepEqual(loadoutDelta(0, 12, true), { better: true, change: "−12", percent: "−100%" });
  assert.deepEqual(loadoutDelta(10, 0, true), { better: false, change: "+10", percent: undefined });
  assert.deepEqual(loadoutDelta(101.25, 100), { better: true, change: "+1.25", percent: "+1.25%" });
  assert.equal(loadoutDelta(0.001, 0.002, true).change, "−0.001");
  assert.equal(loadoutDelta(15, 15), undefined);
  assert.equal(loadoutDelta(15, undefined), undefined);
  const pick = (id, rate, extras = {}) => ({
    stance: { id }, prayers: [], equipment: {}, toolbelt: {}, killsPerHour: rate, dungeonsPerHour: 0,
    ammoPerHour: rate, foodPerHour: rate, runesPerHour: 0, consumablesPerHour: rate, prayerPointsPerHour: 0,
    deathsPerHour: 0, ...extras,
  });
  const options = [
    pick("first", 100), pick("second", 95), pick("second", 95), pick("third", 90),
    pick("slower", 80), // fewer supplies per hour, same per kill
    pick("cheap", 75, { ammoPerHour: 0, foodPerHour: 45, consumablesPerHour: 0 }),
    pick("too slow", 74, { foodPerHour: 0 }), pick("unsafe", 80, { deathsPerHour: 1, foodPerHour: 0 }),
  ];
  const choices = loadoutResults(options);
  assert.deepEqual(choices.map(r => r.c.stance.id), ["first", "second", "third", "cheap"]);
  assert.deepEqual(choices[3].savings, ["No ammo", "No consumables", "−40% food"]);
  const noisy = loadoutResults([pick("Powerful", 100, { foodPerHour: 15.63 }),
    pick("Long-Range", 100, { foodPerHour: 14.06 })]);
  assert.deepEqual(noisy[1].savings, []);
  assert.deepEqual(loadoutResults([]), []);
  const dungeon = loadoutResults([pick("a", 100, { dungeonsPerHour: 10, runesPerHour: 100 }),
    pick("b", 50, { dungeonsPerHour: 8, runesPerHour: 60, ammoPerHour: 80, foodPerHour: 80, consumablesPerHour: 80 })]);
  assert.deepEqual(dungeon[1].savings, ["−25% runes"]);
}
const { worldGoal, plannerRequest, defaultRules, resolvePlotChoices } = await load("data/plannerRequest.ts");
const { plannerRoute, materialsOf, readyInputs, timeOf, shoppingOf, xpOf, stepIcon, stepProduct } = await load("screens/plannerRoute.ts");
const { supplyTree } = await load("screens/plannerSupply.ts");
const { planningFrame, followingFrame } = await load("screens/dawnline/frames.ts");
const { HorizonBar } = await load("screens/dawnline/horizon-bar.js");
const { capturePlan, planSignature, recoverPlan, separateGoals } = await load("data/planDocument.ts");

const { nextPlanName } = await load("data/worldPlans.ts");
assert.equal(nextPlanName([]), "Plan 1");
assert.equal(nextPlanName([{ name: "PvM" }, { name: "Training plan 4" }]), "Plan 1");
assert.equal(nextPlanName([{ name: "pLAn 10" }, { name: "Plan 2" }]), "Plan 11");

const item = { id: "ore", type: "Item", name: "Ore" };
const { actionIcon } = await load("api/icons.ts");
const catches = [{ item: { icon: "cod.png" }, perHour: 20 }, { item: { icon: "shrimp.png" }, perHour: 40 }];
assert.equal(actionIcon("Assets/Icons/missing_artwork.png", catches), "shrimp.png");
assert.equal(actionIcon(undefined, [{ item: catches[1].item, quantity: 4 }, { item: catches[0].item, quantity: 2 }]), "shrimp.png");
assert.equal(actionIcon("spot.png", catches), "spot.png");
assert.equal(actionIcon(undefined, []), undefined);

const goals = [
  { id: "a", group: "group", kind: "item", item: "bars", quantity: 3, useBank: false, sources: { ore: "buy" } },
  { id: "b", group: "group", kind: "action", rowId: "bars", skill: "smithing", count: 4 },
  { id: "c", kind: "note", text: "  Equip the axe " },
];
const plan = { rules: defaultRules, mergeShared: true, loadout: { prayers: "none", imbuement: "none" } };
const req = plannerRequest(goals, plan, "Practical");
assert.deepEqual(req.sequence.map(p => p.mode), ["item", "actions", "note"]);
assert.equal(req.sequence[0].fromScratch, true);
assert.equal(req.sequence[0].sources.ore, "buy");
assert.deepEqual(req.sequence[1].rows, ["bars"]);
assert.equal(req.sequence[2].text, "Equip the axe");
assert.equal(req.protectLocked, true);
assert.equal(req.loadout, undefined);
assert.equal(plannerRequest([{ kind: "item" }], plan, "Practical"), undefined);
assert.equal(worldGoal({ kind: "level", skill: "mining", target: 75, method: "fastest" }).fastestXp, true);
assert.equal(worldGoal({ kind: "technique", technique: "sprint", target: 8 }).mode, "technique");
assert.equal(worldGoal({ kind: "kill", enemies: ["cow"], measure: "hits", count: 2, minHit: 10 }).minHit, 10);
const combat = { kind: "combat", skills: ["MelvorBase:Attack", "MelvorBase:Prayer"], target: 70,
  spot: { enemy: { id: "cow" }, best: { stance: { id: "stab" }, equipment: {}, prayers: [{ id: "prayer" }] } } };
const trained = plannerRequest([combat], plan, "Cautious");
assert.deepEqual(trained.sequence[0].trainWith, ["prayer"]);
assert.equal(trained.sequence[0].trainAt.enemy, "cow");
assert.equal(trained.loadout.prayers, "search");
assert.equal(plan.loadout.prayers, "none");

// Named plans retain tab identity and settings, even when a completed
// tab was left out of the world model request.
const meta = { group: { name: "Bars", color: "red", fightSupplies: false }, c: { done: true } };
const document = capturePlan({ ...plan, goals, meta, tab: "group", result: { trackingId: 12 } }, "Practical");
assert.deepEqual(document.meta, meta);
assert.deepEqual(document.goals, goals);
assert.equal(document.tab, "group");
assert.equal(document.luck, "Practical");
assert.ok(!("result" in document));
const split = separateGoals(document);
assert.equal(split.tab, "a");
assert.equal(split.meta.b.name, "Bars 2");
assert.equal(split.meta.a.fightSupplies, false);
assert.equal(split.meta.b.color, "red");
assert.equal(split.meta.c.done, true);
assert.equal(planSignature(split), planSignature(document));
assert.equal(separateGoals(split), split);
assert.equal(req.quickPlan, true);
assert.equal(plannerRequest(goals, { ...plan, rules: { ...defaultRules, quickPlan: false } }, "Practical").quickPlan, false);
let n = 0;
const nextId = () => String(++n);
const legacy = recoverPlan(req, nextId);
assert.equal(planSignature(legacy), planSignature(capturePlan({ ...legacy, tab: "overview" }, legacy.luck)));
assert.notEqual(planSignature(legacy), planSignature({ ...legacy, luck: "Cautious" }));
assert.deepEqual(legacy.goals.map(g => g.id), ["1", "2", "3"]);
assert.deepEqual(plannerRequest(legacy.goals, legacy, legacy.luck).sequence, req.sequence);
const fixed = recoverPlan(trained, nextId);
const fletching = { kind: "level", skill: "fletching", target: 73, method: "selfsufficient", openingRow: "MelvorBase:RuneJavelin" };
const opening = plannerRequest([fletching], plan, "Practical");
assert.equal(opening.sequence[0].openingRow, fletching.openingRow);
assert.equal(opening.sequence[0].rows, undefined);
assert.deepEqual(worldGoal(recoverPlan(opening, nextId).goals[0]), opening.sequence[0]);
const allowed = [fletching.openingRow, "MelvorBase:AdamantSpear"];
assert.deepEqual(worldGoal({ ...fletching, method: "chosen", rows: allowed }).rows, allowed);
assert.deepEqual(worldGoal(fixed.goals[0]), trained.sequence[0]);
assert.deepEqual(recoverPlan({ mode: "kills", enemy: "cow", kills: 12 }, nextId).goals[0].enemies, ["cow"]);
const trades = [{ mode: "drops", item: "bone", quantity: 3 }, { mode: "sell", item: "bone", quantity: 2 }];
const trading = recoverPlan({ mode: "sequence", sequence: trades }, nextId);
assert.deepEqual(JSON.parse(JSON.stringify(trading.goals.map(worldGoal))), trades);
assert.equal(recoverPlan({ mode: "task", taskId: "guild" }, nextId), undefined);
assert.equal(recoverPlan({ mode: "kills", secondFight: { enemy: "cow" } }, nextId), undefined);

const older = { sequence: [{ sources: { melon: "farm:melon#bare", milk: "ranch:cow" } }] };
const resolved = await resolvePlotChoices(older, { plots: { allotment: 1 } }, async () => [{ farm: {
  recipe: "melon", category: "allotment", composts: [{}], plots: [{ id: "busy" }, { id: "a", available: true }, { id: "b", available: true }],
} }]);
assert.deepEqual(resolved.sequence[0].farming.melon, { plots: ["a"], compost: "none" });
assert.equal(resolved.sequence[0].sources.milk, "ranch:saved");
assert.equal(older.sequence[0].sources.melon, "farm:melon#bare");

const qty = quantity => ({ item, quantity });
const mat = (start, made, used, outside = 0, setAside = 0) => ({
  item, start, made, used, outside, change: made + outside - used, setAside,
});
const ledger = (hours, material) => ({ hours, materials: [material], techniques: [],
  skills: [{ skill: { id: "mining" }, xpGained: hours, fromLevel: 1, toLevel: 1 }] });
const part = (hours, material) => ({ hours, skillName: "Smithing", reached: true, ledger: ledger(hours, material) });
const supply = { goalNumber: 1, kind: "run", rowId: "mine", work: { outputs: [qty(7)] } };
// A step can make several products. Render its action, then its intended product on old results.
const sprite = { ...supply, work: { supplyItem: item.id, outputs: [
  { item: { id: "gem", icon: "gem.png" }, quantity: 1 }, { item: { ...item, icon: "ore.png" }, quantity: 7 },
] } };
const noIcon = () => undefined;
assert.equal(stepProduct(sprite).id, item.id);
assert.equal(stepIcon(sprite, noIcon), "ore.png");
assert.equal(stepIcon({ ...sprite, actionIcon: "rock.png" }, noIcon), "rock.png");
assert.equal(stepIcon({ ...sprite, work: { ...sprite.work, enemy: { icon: "enemy.png" } } }, noIcon), "enemy.png");
assert.equal(stepIcon({ kind: "equip", rowId: "hat" }, id => id + ".png"), "hat.png");
assert.equal(stepIcon({ kind: "idle" }, noIcon), undefined);
const result = {
  trackingId: "latest",
  parts: [{ ...part(2, mat(0, 7, 0)), sharedFor: [1, 2] }, part(1, mat(7, 0, 3)),
    { ...part(3, mat(4, 0, 5, 1)), shopping: [qty(1)] }, { note: "Equip", hours: 0, reached: true }],
  stretches: [supply, { goalNumber: 2 }, { goalNumber: 3 }, { goalNumber: 3 }],
  // Neither alternative costs nor the top-level summary may enter the bill again.
  upgrades: [{ requirements: [qty(999)] }], shopping: [qty(1)],
};
const now = { tracking: true, status: "on plan", trackingId: "latest", saves: 1, planHours: 1,
  sequence: { position: 3, goals: [] }, remaining: { ledger: ledger(1, mat(2, 0, 2)), stretches: [{ name: "Last craft" }] } };
const original = plannerRoute(req, result, goals, now, true);
assert.equal(original.parts[1].tabId, "a");
assert.equal(original.parts[2].tabId, "b");
assert.equal(original.parts[2].goal.id, "b");
assert.equal(original.parts[0].number, undefined);
assert.equal(original.parts[2].rows.length, 2);
assert.equal(timeOf(original.parts), 6);
assert.equal(xpOf(original.parts)[0].xpGained, 6);
assert.equal(shoppingOf(original.parts)[0].quantity, 1);
const ore = materialsOf(original, original.parts)[0];
assert.deepEqual([ore.start, ore.used, ore.outside, ore.change], [0, 8, 1, 0]);
assert.deepEqual([...ore.owners], [1, 2]);
const local = materialsOf(original, [original.parts[1]])[0];
assert.deepEqual([...local.owners], [1, 2]);
assert.equal(local.used, 3);
const remaining = plannerRoute(req, result, goals, now);
assert.equal(timeOf(remaining.parts), 1);
assert.equal(remaining.active.rows[0].name, "Last craft");
assert.equal(materialsOf(remaining, remaining.parts)[0].start, 2);
assert.deepEqual(shoppingOf(remaining.parts), []);
const other = plannerRoute(req, result, goals, { ...now, trackingId: "old" });
assert.equal(other.track, undefined);
assert.equal(timeOf(other.parts), 6);
const done = plannerRoute(req, result, goals, { ...now, status: "complete", remaining: undefined });
assert.equal(timeOf(done.parts), 0);

// Dawnline's light spans the whole plan even when viewing the original estimate.
const search = planningFrame({ jobId: "plan", phase: "searching", fraction: .4 });
assert.equal(search.progress, .4);
assert.equal(search.edges.length, 0);
assert.equal(planningFrame({ fraction: NaN }).progress, 0);
const scene = followingFrame(now, original.active, undefined, original.parts);
assert.equal(scene.nodes.find(n => n.id === scene.plan[1]).label, "Last craft");
assert.equal(scene.progress, 5 / 6);
assert.equal(followingFrame(now, remaining.active, undefined, remaining.parts).progress, scene.progress);
const atGoal = (position, planHours, quotes = result.parts) => {
  const saved = { ...now, sequence: { position, goals: quotes.map(() => ({ level: 62 })) }, planHours };
  const route = plannerRoute(req, { ...result, parts: quotes }, goals, saved);
  return followingFrame(saved, route.active, undefined, route.parts);
};
const handoff = atGoal(2, 1);
assert.equal(handoff.progress, 2 / 6);
assert.equal(handoff.goal, scene.goal);
assert.notEqual(handoff.revision, scene.revision);
assert.equal(atGoal(3, 3).progress, .5);
assert.equal(atGoal(3, 9).progress, .5);
assert.equal(atGoal(1, 1.5, [{ ...result.parts[0], fromLevel: 62, targetLevel: 63 }]).progress, .25);
assert.equal(atGoal(2, undefined, [result.parts[3], result.parts[3]]).progress, .5);
assert.ok(atGoal(4, 0).progress < 1);
assert.notEqual(scene.revision, followingFrame({ ...now, saves: 2 }, remaining.active).revision);
// Exercise the renderer's two clocks without constructing a DOM canvas.
const bar = Object.create(HorizonBar.prototype);
bar.sync(scene);
bar.t0 = bar.observedAt = -1;
bar.sync(scene);
assert.equal(bar.observedAt, -1);
bar.sync(followingFrame({ ...now, saves: 2, status: "behind", replanned: true }, remaining.active));
assert.ok(bar.observedAt >= 0);
assert.equal(bar.t0, -1, "A new observation must not replay Dawnline's intro");
bar.sync({ ...scene, goal: "another tracker" });
assert.equal(bar.t0, bar.observedAt);
const sawStep = { name: "Saw logs", rowId: "saw", kind: "run", from: 0, to: .25 };
const choice = { ...original.active, rows: [sawStep, { name: "Make arrows" }], quote: {
  reached: true, bestWays: [{ id: "saw", name: sawStep.name, hours: 2 }, { name: "Buy logs", hours: 3 },
    { name: "Locked", reason: "Level too low" }],
} };
const initialTrack = { ...now, saves: 0, remaining: undefined };
const matching = followingFrame(initialTrack, choice, sawStep.name);
assert.equal(matching.interval, 900);
const timed = { ...choice, quote: { ...choice.quote, hours: 3 } };
assert.equal(followingFrame(initialTrack, timed, sawStep.name, original.parts).stepShare, .25 / 6);
assert.deepEqual(matching.edges, [["now", "step-0"], ["step-0", "step-1"], ["now", "option-0"]]);
assert.equal(matching.nodes.at(-1).label, "Buy logs");
assert.equal(followingFrame(initialTrack, choice, "A different action").interval, 0);
assert.equal(followingFrame({ ...initialTrack, status: "ready to equip" }, choice, sawStep.name).interval, 0);
const corrected = followingFrame({ ...now, responses: [{ what: "Try a different recipe" }] }, choice);
assert.deepEqual(corrected.nodes.slice(2).map(node => node.label), ["Last craft", "Try a different recipe"]);
assert.equal(followingFrame({ ...now, noteId: "note", next: "Equip axe" }, choice, sawStep.name).interval, 0);
assert.equal(followingFrame({ ...now, remaining: undefined, status: "waiting for source" }, choice).edges.length, 0);
const finish = followingFrame(done.track);
assert.equal(finish.progress, 1);
assert.equal(finish.goalX, finish.nodes.find(n => n.id === finish.trail.at(-1)).x);
assert.deepEqual(materialsOf(done, done.parts), []);
assert.equal(timeOf(plannerRoute({ mode: "advance" }, {
  mode: "advance", bestHours: 9, horizonHours: 1, stretches: [],
}, []).parts), 1);

const first = { ...part(1, mat(0, 7, 5, 0, 12)), quote: {},
  rows: [supply, { work: { inputs: [qty(3)] } }, { work: { inputs: [qty(2)] } }] };
const tree = supplyTree(first, req);
assert.deepEqual(tree.roots, [1, 2]);
assert.deepEqual(tree.costs.slice(1).map(a => a[0].lots[0].quantity), [3, 2]);
assert.equal(materialsOf(original, [first])[0].start, 0);
assert.equal(materialsOf(original, [first, original.parts[1]])[0].start, 12);

// Two batches can reuse the preserved copy. Trace the full stack needed
// at each step, while only spending nine of the ten copies each time.
const craft = (spent, ready) => ({ production: { products: [], supplies: spent ? [qty(spent)] : [],
  requiredIngredients: ready ? [qty(ready)] : undefined } });
const crafts = [craft(9, 10), craft(9, 10)];
const saved = { ...part(1, mat(19, 0, 18)), rows: crafts };
const [oreBill] = materialsOf(original, [saved]);
assert.deepEqual([oreBill.ready, oreBill.used, oreBill.start + oreBill.change], [19, 18, 1]);
assert.deepEqual(supplyTree(saved, req).costs.map(([q]) => [q.quantity, q.bank, q.other]), [[10, 10, 0], [10, 10, 0]]);
const produced = { ...part(1, mat(0, 19, 18)), rows: [{ work: { outputs: [qty(19)] } }, ...crafts] };
assert.deepEqual(supplyTree(produced, req).costs.slice(1).map(([q]) => q.lots[0].quantity), [10, 10]);
const oneBatch = { ...part(1, mat(19, 0, 9)), rows: [crafts[0]] };
assert.equal(materialsOf(original, [oneBatch, oneBatch])[0].ready, 19);
assert.equal(readyInputs(craft(499.55, 500))[0].quantity, 500);
assert.equal(readyInputs(craft(2490.96, 2492))[0].quantity, 2492);
assert.equal(readyInputs({ production: { supplies: [qty(2)], hunt: { trap: qty(1).item, requiredTraps: 3 } } })[0].quantity, 3);
assert.equal(readyInputs(craft(499.55))[0].quantity, 500);
assert.equal(readyInputs(craft(0, 4))[0].quantity, 4);
assert.equal(materialsOf(original, [{ rows: [craft(0, 4), craft(0, 4)] }])[0].ready, 4);

// Keep protected copies in inventory goals, out of craft bills and out
// of the spendable balance. Only new finds count on from-scratch reruns.
const production = { name: "Ore", item: "ore", target: 12, done: 5 };
const partial = { ...part(1, mat(2, 7, 0)), production, trackingId: "latest",
  reservedBank: { ore: 3 }, stretches: [supply] };
const onHand = plannerRoute(req, partial, []);
const stock = supplyTree(onHand.parts[0], req).target;
assert.deepEqual([stock.bank, stock.protected, stock.lots[0].quantity, stock.other], [2, 3, 7, 0]);
assert.equal(materialsOf(onHand, onHand.parts)[0].start, 2);
assert.equal(materialsOf(onHand, onHand.parts)[0].shortage, 7);
const fresh = plannerRoute(req, partial, [], {
  trackingId: "latest", tracking: true, status: "on plan", saves: 1, production: { ...production, fromScratch: true },
  remaining: { ledger: ledger(1, mat(0, 7, 0)), stretches: [supply] },
});
const finds = supplyTree(fresh.parts[0], req).target;
assert.deepEqual([finds.quantity, finds.bank, finds.protected, finds.other], [7, 0, 0, 0]);
const freeRequest = { ...req, freeInputs: true };
const gear = { ...part(1, mat(1, 0, 1)), rows: [{ equipItems: [qty(1)] }] };
const waived = { ...part(1, { ...mat(1, 0, 1), change: 0 }), rows: [{ work: { inputs: [qty(1)] } }] };
assert.equal(supplyTree(gear, freeRequest).costs[0][0].bank, 1);
assert.equal(supplyTree(waived, freeRequest).costs[0][0].free, 1);
assert.equal(materialsOf({ ...original, request: freeRequest }, [gear, waived])[0].free, false);
for (const status of ["waiting for sale", "waiting for source"]) {
  const waiting = plannerRoute(req, partial, [], { trackingId: "latest", tracking: true, saves: 1, status, why: "Locked" });
  assert.equal(waiting.active.waiting, "Locked");
  assert.deepEqual(waiting.active.rows, []);
  assert.equal(waiting.active.ledger, undefined);
  assert.equal(timeOf(waiting.parts), undefined);
}

// A projection must keep the original run intact as live rows are replaced.
const { forecastAt } = await load("screens/plannerForecast.ts");
assert.deepEqual([0, 1, 2, 3, 4].map(n => forecastAt(remaining.parts, n).items[0].end), [0, 7, 4, 0, 0]);
assert.equal(forecastAt(remaining.parts, 2).hours, 3);
assert.equal(forecastAt(remaining.parts, 2).skills[0].xpGained, 3);
const capped = { ...mat(4, 20, 1, 0, 5), change: 2 };
const checkpoint = forecastAt([{ index: 0, quote: part(1, capped) }], 1).items[0];
assert.deepEqual([checkpoint.start, checkpoint.end], [9, 11]);
assert.equal(forecastAt([{ index: 0, quote: {} }], 1).incomplete, true);
// Every eligible target uses the shared setup, even if an old goal had its own.
const hunting = { compareTraps: "on" };
const batch = plannerRequest([
  { ...goals[0], options: { hunting: { bait: "on" } } }, goals[1], goals[2],
  { kind: "sell", item: "bars", quantity: 3, fightSupplies: true },
  { kind: "drops", item: "ore", quantity: 1, sources: { ore: "enemy:cow" } },
  { kind: "level", skill: "mining", target: 75 }, { kind: "technique", technique: "sprint", target: 8 },
], { ...plan, hunting }, "Practical");
assert.deepEqual(batch.sequence.map(x => x.hunting), [hunting, hunting, undefined, undefined, undefined, hunting, hunting]);
assert.deepEqual(batch.sequence[3], { mode: "sell", item: "bars", quantity: 3 });
assert.equal(batch.sequence[4].mode, "drops");
assert.equal(batch.sequence[4].sources.ore, "enemy:cow");
assert.equal(worldGoal({ kind: "sell", quantity: 2 }), undefined);
assert.equal(worldGoal({ kind: "drops", item: "ore", quantity: 0 }), undefined);

const rank = { id: "rank", kind: "guildrank", skill: "woodcutting", rankId: "MelvorBase:ApprenticeWoodcutter" };
assert.equal(worldGoal({ ...rank, rankId: undefined }), undefined);
const ranked = plannerRequest([rank, goals[0]], plan, "Practical");
assert.equal(ranked.sequence[0].rankId, rank.rankId);
const restoredRank = recoverPlan(ranked, () => "restored").goals[0];
assert.deepEqual(worldGoal(restoredRank), worldGoal(rank));
console.log("Planner requests, Guild ranks, migration, shared supplies, alternatives, replay, tree, forecasts and shared hunting passed");

// Simulate an existing v2 installation, then edit both stores in the same browser.
const storage = new Map([["planner.plan", JSON.stringify([rank])]]);
globalThis.localStorage = {
  getItem: key => storage.get(key) ?? null,
  setItem: (key, value) => storage.set(key, value),
  removeItem: key => storage.delete(key),
};
globalThis.window = { clearTimeout, setTimeout };
const classic = await load("classic/planStore.ts");
// Bulk list edits are staged separately from persisted settings.
{
  const { editList, listMatches } = await load("classic/itemLists.ts");
  const catches = Array.from({ length: 60 }, (_, i) => ({
    id: String(i), name: "Fish " + i, type: "Item", obtainedFrom: ["Fishing", "Combat"], owned: i,
    sellsFor: { amount: 10, currency: { id: "MelvorBase:GoldPieces" } },
  }));
  const catalog = [...catches, { ...catches[0], type: "Pet" }, { ...catches[0], id: "unsellable", sellsFor: undefined },
    { ...catches[0], id: "bait", obtainedFrom: ["Shop"], tags: ["Fishing"] }];
  const fishing = listMatches(catalog, "sellByDefault", new Set(), "", "Fishing", false, false);
  assert.deepEqual(fishing, catches);
  const original = { sellByDefault: ["bait"], whitelist: ["0"], blacklist: [] };
  const bulk = editList(original, "sellByDefault", fishing.map(i => i.id), true);
  assert.equal(bulk.sellByDefault.length, 61);
  assert.deepEqual(editList(bulk, "sellByDefault", fishing.map(i => i.id), false), original);
  const withoutOne = editList(bulk, "sellByDefault", ["1"], false);
  assert.equal(listMatches(catalog, "sellByDefault", new Set(withoutOne.sellByDefault), " FISH ", "Fishing", true, true).length, 58);
  const ignored = editList(bulk, "blacklist", ["0"], true);
  assert.deepEqual(ignored.whitelist, []);
  assert.deepEqual(ignored.sellByDefault, bulk.sellByDefault);
  assert.deepEqual(editList(ignored, "whitelist", ["0"], true), bulk);
  assert.deepEqual(original.sellByDefault, ["bait"]);
}
const v2 = await load("data/planStore.ts");
const read = key => JSON.parse(storage.get(key));
classic.addGoalTab([goals[0]]);
classic.addTargets("group", [goals[1]]);
classic.setLists({ whitelist: ["ore"] });
classic.setLists({ sellByDefault: ["salmon"] });
classic.setMergeShared(true);
classic.setOvernight(true);
assert.deepEqual(read("planner.plan"), [rank]);
assert.equal(storage.has("planner.lists"), false);
assert.equal(storage.has("planner.mergeShared"), false);
const grouped = read("classic.plan");
assert.equal(grouped.length, 2);
assert.equal(classic.planTabs(grouped, read("classic.goalMeta")).length, 1);
v2.addGoalTab([goals[2]]);
v2.setLists({ blacklist: ["ore"] });
v2.setMergeShared(false);
assert.deepEqual(read("planner.plan"), [rank, goals[2]]);
assert.deepEqual(read("classic.lists").whitelist, ["ore"]);
assert.deepEqual(read("classic.lists").sellByDefault, ["salmon"]);
assert.equal(storage.get("classic.mergeShared"), "1");
assert.deepEqual(read("classic.plan"), grouped);

const calls = [];
globalThis.fetch = async (path, init) => {
  calls.push([path, init.method, init.body && JSON.parse(init.body)]);
  if (init.method === "DELETE") return new Response(null, { status: 204 });
  return Response.json({ jobId: "classic-job", finished: false });
};
await classic.computePlan("save");
// Stable reports attach only editable settings and goals, even during a job with v2 goals in storage.
const draft = classic.captureStablePlan();
assert.deepEqual(JSON.parse(JSON.stringify(draft)).goals, grouped);
assert.deepEqual(draft.whitelist, ["ore"]);
assert.deepEqual(draft.sellByDefault, ["salmon"]);
assert.ok(draft.overnight && draft.mergeShared);
for (const key of ["status", "result", "computedFor", "computedVersion", "error"]) assert.ok(!(key in draft));
classic.cancelPlan();
assert.equal(calls[0][0], "/api/plan");
assert.equal(calls[0][2].overnight, true);
assert.deepEqual(calls[0][2].sellByDefault, ["salmon"]);
assert.deepEqual(calls[0][2].goals.map(goal => goal.id), ["a", "b"]);
assert.deepEqual(calls[1].slice(0, 2), ["/api/plan/classic-job", "DELETE"]);
const { exportGoal } = await load("classic/exportGoal.ts");
const stableTab = classic.planTabs(grouped, draft.meta)[0];
stableTab.meta = { ...stableTab.meta, done: true, fightSupplies: false };
stableTab.goals[0] = { ...stableTab.goals[0], groupLabel: "Smelting", overnight: true };
const originalTargets = structuredClone(stableTab.goals);
const betaWorkspace = { drafts: [] };
const beforeExport = new Map(storage);
const gpTab = { ...stableTab, goals: [{ ...goals[1], goldTarget: 500 }] };
assert.match(exportGoal(gpTab, "Gold", draft, "Cautious", betaWorkspace).error, /Stable/);
const { goldProgress } = await load("classic/plannerLogic.ts");
const gpStep = {
  gold: { start: 200, target: 500, countBank: false },
  sales: [{ item: "salmon", price: 10, stock: 0, sold: 50, keep: 0 }],
  children: [],
};
const gpLive = (wallet, fish) => ({ wallet, bank: () => fish, startBank: { salmon: 20 } });
assert.deepEqual(goldProgress(gpStep, gpLive(200, 70)), { earned: 0, sellable: 500, total: 500 });
assert.deepEqual(goldProgress(gpStep, gpLive(700, 20)), { earned: 500, sellable: 0, total: 500 });
gpStep.gold.countBank = true;
gpStep.sales[0].stock = 15;
gpStep.sales[0].keep = 5;
assert.deepEqual(goldProgress(gpStep, gpLive(200, 20)), { earned: 200, sellable: 150, total: 350 });
const plansKey = "melvor-calc.worldPlans";
const exported = exportGoal(stableTab, "Smelting", draft, "Cautious", betaWorkspace).saved;
assert.deepEqual(stableTab.goals, originalTargets);
assert.equal(exported.name, "[StableExport] Smelting");
assert.equal(exported.result, undefined);
assert.equal(exported.editor.tab, "overview");
assert.equal(exported.editor.luck, "Cautious");
assert.equal(exported.editor.goals.length, 2);
assert.equal(new Set(exported.editor.goals.map(g => g.id)).size, 2);
for (const g of exported.editor.goals) {
  assert.ok(!["a", "b"].includes(g.id));
  for (const key of ["group", "groupLabel", "overnight"]) assert.ok(!(key in g));
  assert.equal(exported.editor.meta[g.id].done, undefined);
  assert.equal(exported.editor.meta[g.id].fightSupplies, false);
}
assert.deepEqual(exported.request.sequence.map(g => g.mode), ["item", "actions"]);
assert.equal(exported.request.sequence[0].fromScratch, true);
assert.equal(exported.request.sequence[0].sources.ore, "buy");
assert.ok(exported.request.sequence.every(g => g.fightSupplies === false));
assert.deepEqual(exported.request.whitelist, ["ore"]);
assert.ok(exported.request.mergeShared);
assert.equal(exported.editor.overnight, undefined);
assert.equal(calls.length, 2);
for (const [k,v] of beforeExport) assert.equal(storage.get(k), v);
exported.editor.goals[0].sources.ore = "changed";
assert.equal(grouped[0].sources.ore, "buy");
assert.equal(exportGoal(stableTab, "Smelting", draft, "Practical", betaWorkspace).saved.name, "[StableExport] Smelting (2)");
assert.equal(exportGoal(stableTab, "Smelting", draft, "Practical", {
  listName: "[StableExport] Smelting (3)", drafts: [{ name: "[StableExport] Smelting (4)" }],
}).saved.name, "[StableExport] Smelting (5)");
const incomplete = { ...stableTab, goals: [grouped[0], { kind: "item", id: "missing" }] };
assert.match(exportGoal(incomplete, "Incomplete", draft, "Practical", betaWorkspace).error, /target 2/);
assert.equal(read(plansKey).length, 3);
const writeLocal = localStorage.setItem;
localStorage.setItem = () => { throw new Error("Quota exceeded"); };
assert.match(exportGoal(stableTab, "Full", draft, "Practical", betaWorkspace).error, /storage/);
localStorage.setItem = writeLocal;
assert.equal(read(plansKey).length, 3);
assert.equal(read(plansKey)[0].editor.goals[0].sources.ore, "buy");
storage.set(plansKey, "unreadable");
assert.match(exportGoal(stableTab, "Unreadable", draft, "Practical", betaWorkspace).error, /storage/);
assert.equal(storage.get(plansKey), "unreadable");
console.log("Stable goal export, independent targets, name collisions, validation and storage failures passed");
classic.clearPlan();
assert.deepEqual(read("planner.plan"), [rank, goals[2]]);
console.log("Planner storage, grouped targets, job routing and cancellation passed");
