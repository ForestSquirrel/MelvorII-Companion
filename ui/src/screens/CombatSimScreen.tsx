import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { CombatChoice, EquipmentState, SimAction, OptimizeCandidate, OptimizeRequest, OptimizeResult, SimRequest, SimResult, SimSlot, SimStopKind } from "../api/types";
import { FightSetup } from "../components/combat/FightSetup";
import { GearEditor } from "../components/combat/GearEditor";
import { IconPicker } from "../components/IconPicker";
import type { IconOption } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { combatRequestOf, getCombatLoadout, setCombatLoadout, useCombatLoadout } from "../data/combatLoadout";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { foodOption, Results, StopRow, Targets, ToolbeltGrid } from "./SimulatorsScreen";

const COMBAT_SKILLS: [string, string][] = [
  ["", "stance's main skill"],
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Prayer", "Prayer"],
];

const STYLES: [string, string][] = [
  ["", "Any style"],
  ["MelvorBase:Melee", "Melee"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
];

/** Enemies grouped by area (lowest level first), dungeons first. */
function pickerOptions(actions: SimAction[]): IconOption[] {
  const groups = new Map<string, SimAction[]>();
  for (const a of actions) groups.set(a.group ?? "", [...(groups.get(a.group ?? "") ?? []), a]);
  const ordered = [...groups.entries()].sort(
    (x, y) => Number(!x[0].startsWith("Dungeons")) - Number(!y[0].startsWith("Dungeons")) || Math.min(...x[1].map((a) => a.levelRequired)) - Math.min(...y[1].map((a) => a.levelRequired)),
  );
  return ordered.flatMap(([g, list]) =>
    [...list]
      .sort((a, b) => a.levelRequired - b.levelRequired)
      .map((a) => ({ id: a.id, name: a.name, icon: a.icon, group: g, sub: `combat lvl ${a.levelRequired}${a.unlocked ? "" : " · locked"}`, dim: !a.unlocked })),
  );
}

function n(v: number): string {
  return v >= 100 ? formatNumber(Math.round(v)) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
}

/**
 * Combat simulator: the editable combat loadout on the left (shared with the Combat tab), an enemy or a
 * full dungeon run on the right, simulated tick by tick until a stop condition or the first death, and a
 * loadout finder for the chosen fight.
 */
export function CombatSimScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const equipment = useFetch<EquipmentState>(hostConnected ? api.equipment : null, `equipment@${version}`);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">The combat simulator needs the tool running</div>
          <div className="empty-state-text">It starts from your save's levels, gear and food.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Combat simulator</h1>
          <p className="screen-subtitle">
            Fights one enemy again and again, or a dungeon wave after wave (its chest on completion), tick by tick with every effect.
            The run ends at the first death, as combat does in game. The loadout is the same as on the Combat tab.
          </p>
        </div>
      </header>
      {equipment.value ? <CombatSimBody equipment={equipment.value} version={version} /> : <p className="empty-inline">{equipment.error ?? "Loading gear…"}</p>}
    </div>
  );
}

function CombatSimBody({ equipment, version }: { equipment: EquipmentState; version: string }) {
  const setupFetch = useFetch(() => api.simSetup("combat"), `combat@${version}`);
  const setup = setupFetch.value;
  const loadout = useCombatLoadout();
  const creq = combatRequestOf(loadout);
  const creqKey = JSON.stringify(creq);
  const fighting = useFetch(() => api.combatSetup(creq), `fight|${creqKey}|${version}`);
  const [actionId, setActionId] = useState<string>();
  const [toolbelt, setToolbelt] = useState<Record<string, string | null>>({});
  const [food, setFood] = useState(""); // "" = the loadout's food, "none", or an item id
  const [foodCount, setFoodCount] = useState("");
  const [unlimited, setUnlimited] = useState(false);
  const [stopKind, setStopKind] = useState<SimStopKind>("hours");
  const [stopValue, setStopValue] = useState<Record<SimStopKind, string>>({ hours: "8", level: "", supplies: "", event: "100" });
  const [levelSkill, setLevelSkill] = useState("");
  const [stopTarget, setStopTarget] = useState<string>();
  const [result, setResult] = useState<SimResult>();
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string>();
  const targets = useFetch(actionId ? () => api.simTargets("combat", actionId) : null, `combat|${actionId}|${version}`);
  useEffect(() => {
    if (setup && !actionId) setActionId(setup.actions.find((a) => !a.group?.startsWith("Dungeons"))?.id ?? setup.actions[0]?.id);
  }, [setup, actionId]);
  useEffect(() => {
    setStopTarget(undefined);
    setResult(undefined);
  }, [actionId]);

  const fs = fighting.value;
  const loadoutFood = loadout.setup.food === "none" ? undefined : (loadout.setup.food ?? fs?.food);
  const effectiveFood = food === "none" ? undefined : food || loadoutFood;
  const chosenFood = setup?.foods.find((f) => f.item.id === effectiveFood);

  const run = async () => {
    if (!actionId) return;
    setRunning(true);
    setError(undefined);
    const req: SimRequest = {
      action: actionId,
      toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
      food: effectiveFood ?? "none",
      foodCount: foodCount ? Number(foodCount) : chosenFood && chosenFood.owned === 0 ? 1000 : undefined,
      trapless: false,
      bait: false,
      unlimited,
      stopKind,
      stopValue: Number(stopValue[stopKind]) || 0,
      stopTarget: stopKind === "event" ? (stopTarget ?? targets.value?.[0]?.id) : stopKind === "level" ? levelSkill || undefined : undefined,
      combat: creq,
    };
    try {
      setResult(await api.simRun("combat", req));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Simulation failed");
    } finally {
      setRunning(false);
    }
  };

  return (
    <div className="combat-layout">
      <aside className="combat-left">
        <GearEditor state={equipment} />
        {fs ? <FightSetup setup={fs} /> : <p className="empty-inline">{fighting.error ?? "Loading…"}</p>}
        {setup ? (
          <section className="loadout-section">
            <h2 className="section-heading">
              Combat toolbelt{" "}
              {Object.keys(toolbelt).length ? (
                <button type="button" className="btn btn--ghost btn--small" onClick={() => setToolbelt({})}>
                  reset to save
                </button>
              ) : null}
            </h2>
            <ToolbeltGrid slots={setup.toolbelt} overrides={toolbelt} onChange={setToolbelt} />
          </section>
        ) : null}
      </aside>

      <div className="combat-right">
        {!setup ? (
          <p className="empty-inline">{setupFetch.error ?? "Loading…"}</p>
        ) : (
          <>
            <div className="csim-controls">
              <section className="sim-section">
                <h4 className="skill-title">Enemy or dungeon</h4>
                <IconPicker
                  value={actionId}
                  options={pickerOptions(setup.actions)}
                  onChange={(id) => id && setActionId(id)}
                  title="Pick an enemy (by area) or a dungeon (shown with its boss)"
                />
                {setup.actions.find((a) => a.id === actionId && !a.unlocked) ? (
                  <p className="sim-hint sim-hint--warn">You haven't unlocked this yet; the simulation shows what it would be like.</p>
                ) : null}
              </section>

              <section className="sim-section">
                <h4 className="skill-title">Food</h4>
                <IconPicker
                  value={effectiveFood}
                  options={setup.foods.map((f) => foodOption(f, setup.savedFood?.id))}
                  noneLabel="No food"
                  onChange={(id) => setFood(id === undefined ? "none" : id)}
                  changed={food !== ""}
                  title="Auto-eat food"
                />
                {effectiveFood ? (
                  <label className="field field--inline">
                    <span className="field-label">How many</span>
                    <input
                      className="input sim-number"
                      type="number"
                      min={0}
                      placeholder={chosenFood ? `${formatNumber(chosenFood.owned || 1000)} ${chosenFood.owned ? "(bank)" : "(assumed)"}` : "bank"}
                      value={foodCount}
                      onChange={(e) => setFoodCount(e.target.value)}
                    />
                  </label>
                ) : null}
                <label className="toggle" title="Ignore how much food, runes and ammo you have">
                  <input type="checkbox" checked={unlimited} onChange={(e) => setUnlimited(e.target.checked)} />
                  Unlimited food, runes and ammo
                </label>
              </section>

              <section className="sim-section">
                <h4 className="skill-title">Run until</h4>
                <StopRow kind="hours" current={stopKind} onPick={setStopKind}>
                  <input className="input sim-number" type="number" min={0.1} step="any" value={stopValue.hours}
                    onChange={(e) => setStopValue((v) => ({ ...v, hours: e.target.value }))} /> hours
                </StopRow>
                <StopRow kind="level" current={stopKind} onPick={setStopKind}>
                  <select className="select sim-target" value={levelSkill} onChange={(e) => setLevelSkill(e.target.value)}>
                    {COMBAT_SKILLS.map(([id, name]) => (
                      <option key={id} value={id}>
                        {name}
                      </option>
                    ))}
                  </select>{" "}
                  level <input className="input sim-number sim-number--small" type="number" min={2} max={120} placeholder="80" value={stopValue.level}
                    onChange={(e) => setStopValue((v) => ({ ...v, level: e.target.value }))} />
                </StopRow>
                <StopRow kind="supplies" current={stopKind} onPick={setStopKind}>
                  food runs out (runs end anyway when runes or ammo run out)
                </StopRow>
                <StopRow kind="event" current={stopKind} onPick={setStopKind}>
                  <input className="input sim-number sim-number--small" type="number" min={1} value={stopValue.event}
                    onChange={(e) => setStopValue((v) => ({ ...v, event: e.target.value }))} /> ×
                  <select className="select sim-target" value={stopTarget ?? targets.value?.[0]?.id ?? ""} onChange={(e) => setStopTarget(e.target.value)}>
                    {(targets.value ?? []).map((t) => (
                      <option key={t.id} value={t.id}>
                        {t.name} ({t.kind})
                      </option>
                    ))}
                  </select>
                </StopRow>
                <button type="button" className="btn btn--primary sim-run" disabled={running || !actionId || (stopKind === "level" && !stopValue.level)} onClick={run}>
                  {running ? "Simulating…" : "Simulate"}
                </button>
                {error ? <p className="sim-error">{error}</p> : null}
              </section>
            </div>

            {actionId ? <BestLoadout
                target={actionId}
                targetName={setup.actions.find((a) => a.id === actionId)?.name ?? ""}
                dungeon={!!setup.actions.find((a) => a.id === actionId)?.group?.startsWith("Dungeons")}
                equipment={equipment}
                stances={fs?.allStances ?? []}
                toolbeltSlots={setup.toolbelt}
                toolbelt={toolbelt}
                onToolbelt={setToolbelt}
              /> : null}

            <div className="sim-results">
              {result ? <Results result={result} /> : <p className="empty-inline">Pick an enemy or a dungeon and press Simulate.</p>}
              <Targets targets={result?.targets ?? targets.value ?? []} ran={!!result} />
            </div>
          </>
        )}
      </div>
    </div>
  );
}

/** "Find the best loadout" for the chosen fight, with what can't change (pins) and what to count. */
function BestLoadout({ target, targetName, dungeon, equipment, stances, toolbeltSlots, toolbelt, onToolbelt }: {
  target: string;
  targetName: string;
  dungeon: boolean;
  equipment: EquipmentState;
  stances: CombatChoice[];
  toolbeltSlots: SimSlot[];
  toolbelt: Record<string, string | null>;
  onToolbelt: (next: Record<string, string | null>) => void;
}) {
  const loadout = useCombatLoadout();
  const [scope, setScope] = useState<"owned" | "reachable">("owned");
  const [includeRare, setIncludeRare] = useState(false);
  const [pins, setPins] = useState<Record<string, boolean>>({});
  const [style, setStyle] = useState("");
  const [stance, setStance] = useState("");
  const [nonConsumable, setNonConsumable] = useState(false);
  const [prayerMode, setPrayerMode] = useState<"search" | "keep" | "none">("search");
  const [imbMode, setImbMode] = useState<"search" | "keep" | "none">("search");
  const [result, setResult] = useState<OptimizeResult>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  // The gear the finder starts from (and the pinned items).
  const worn: Record<string, string> =
    loadout.equipment ?? Object.fromEntries(equipment.equipped.filter((e) => !e.occupied).map((e) => [e.slot, e.item.id]));
  const byId = new Map(equipment.equippable.map((e) => [e.item.id, e.item]));

  const find = async () => {
    setBusy(true);
    setError(undefined);
    const pinned: Record<string, string | null> = {};
    for (const s of equipment.slots) if (pins[s.id]) pinned[s.id] = worn[s.id] ?? null;
    for (const s of toolbeltSlots) if (pins[`tb:${s.id}`]) pinned[`tb:${s.id}`] = (s.id in toolbelt ? toolbelt[s.id] : s.current?.id) ?? null;
    const req: OptimizeRequest = {
      target,
      combat: combatRequestOf(loadout),
      scope,
      includeRare,
      pinned,
      style: style || undefined,
      stance: stance || undefined,
      nonConsumableToolbelt: nonConsumable,
      prayers: prayerMode,
      imbuement: imbMode,
      toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
    };
    try {
      setResult(await api.combatOptimize(req));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Search failed");
    } finally {
      setBusy(false);
    }
  };

  const use = (c: OptimizeCandidate) => {
    setCombatLoadout({
      dirty: true,
      equipment: c.equipment,
      setup: {
        ...getCombatLoadout().setup,
        stance: c.stance.id,
        spell: c.spell?.id,
        prayers: prayerMode === "search" ? c.prayers.map((p) => p.id) : getCombatLoadout().setup.prayers,
        imbuement: imbMode === "search" ? (c.imbuement?.id ?? "none") : getCombatLoadout().setup.imbuement,
      },
    });
    const tb: Record<string, string | null> = {};
    for (const s of toolbeltSlots) {
      const id = c.toolbelt[s.id] ?? null;
      if (id !== (s.current?.id ?? null)) tb[s.id] = id;
    }
    onToolbelt(tb);
  };

  return (
    <section className="loadout-section csim-best">
      <div className="csim-best-head">
        <h2 className="section-heading">Best loadout for {targetName}</h2>
        <button type="button" className="btn btn--primary" disabled={busy} onClick={find}>
          {busy ? "Searching…" : "Find the best loadout"}
        </button>
      </div>
      <div className="csim-best-scope">
        <label className="toggle">
          <input type="radio" checked={scope === "owned"} onChange={() => setScope("owned")} /> Items I have
        </label>
        <label className="toggle" title="Also items your levels let you get: a recipe you can make, a drop in an area or dungeon you can enter, the shop, a chest">
          <input type="radio" checked={scope === "reachable"} onChange={() => setScope("reachable")} /> If I farm a bit
        </label>
        {scope === "reachable" ? (
          <label className="toggle" title="Off: drops rarer than 1 in 1,000 only count when you own them">
            <input type="checkbox" checked={includeRare} onChange={(e) => setIncludeRare(e.target.checked)} /> include very rare items
          </label>
        ) : null}
      </div>
      {(
        <div className="csim-best-options">
          <div className="csim-pins">
            <span className="field-label">Keep (pin) these slots as they are:</span>
            {equipment.slots.map((s) => {
              const it = worn[s.id] ? byId.get(worn[s.id]) : undefined;
              return (
                <label key={s.id} className={pins[s.id] ? "csim-pin csim-pin--on" : "csim-pin"} title={it?.name ?? "empty"}>
                  <input type="checkbox" checked={!!pins[s.id]} onChange={(e) => setPins((p) => ({ ...p, [s.id]: e.target.checked }))} />
                  {it ? <ItemIcon icon={it.icon} name={it.name} size={20} /> : null}
                  <span>{s.name}</span>
                </label>
              );
            })}
            {toolbeltSlots.map((s) => {
              const key = `tb:${s.id}`;
              const id = s.id in toolbelt ? toolbelt[s.id] : s.current?.id;
              const it = id ? (s.choices.find((c) => c.item.id === id)?.item ?? (s.current?.id === id ? s.current : undefined)) : undefined;
              return (
                <label key={key} className={pins[key] ? "csim-pin csim-pin--on" : "csim-pin"} title={it?.name ?? "empty"}>
                  <input type="checkbox" checked={!!pins[key]} onChange={(e) => setPins((p) => ({ ...p, [key]: e.target.checked }))} />
                  {it ? <ItemIcon icon={it.icon} name={it.name} size={20} /> : null}
                  <span>{s.name}</span>
                </label>
              );
            })}
          </div>
          <div className="csim-best-row">
            <select
              className="select"
              value={style}
              onChange={(e) => {
                setStyle(e.target.value);
                // A stance of another style can't be kept.
                if (e.target.value && stances.find((x) => x.item.id === stance)?.sub !== e.target.value) setStance("");
              }}
            >
              {STYLES.map(([id, name]) => (
                <option key={id} value={id}>
                  {name}
                </option>
              ))}
            </select>
            <select className="select" value={stance} onChange={(e) => setStance(e.target.value)} title="Only this stance (weapons that have it)">
              <option value="">Any stance</option>
              {stances
                .filter((x) => !style || x.sub === style)
                .map((x) => (
                  <option key={x.item.id} value={x.item.id}>
                    {x.item.name}
                  </option>
                ))}
            </select>
            <label className="toggle" title="Only toolbelt items with no use-up trigger (e.g. Bruiser Belt, Tainted Treant Cutting): no potions or charges">
              <input type="checkbox" checked={nonConsumable} onChange={(e) => setNonConsumable(e.target.checked)} /> non-consumable toolbelt items only
            </label>
            <label className="field field--inline">
              <span className="field-label">Prayers</span>
              <select className="select" value={prayerMode} onChange={(e) => setPrayerMode(e.target.value as typeof prayerMode)}>
                <option value="search">find the best</option>
                <option value="keep">keep mine</option>
                <option value="none">none</option>
              </select>
            </label>
            <label className="field field--inline">
              <span className="field-label">Imbuement</span>
              <select className="select" value={imbMode} onChange={(e) => setImbMode(e.target.value as typeof imbMode)}>
                <option value="search">find the best</option>
                <option value="keep">keep mine</option>
                <option value="none">none</option>
              </select>
            </label>
          </div>
          <p className="sim-hint">
            Ranked by {dungeon ? "dungeon runs" : "kills"} per hour, then HP lost per hour, then ammo used per hour; loadouts that die come last.
            Food, runes, ammo, potions and prayer points are assumed not to run out. Prayers and imbuements come from the ones you
            unlocked; "If I farm a bit" also counts items you can get whose ingredients you have or can get.
          </p>
        </div>
      )}
      {error ? <p className="sim-error">{error}</p> : null}
      {result ? (
        <>
          <p className="sim-hint">
            {formatNumber(result.screened)} loadouts screened, {result.simulated} simulated in {(result.ms / 1000).toFixed(1)} s.{" "}
            {result.notes.join(" ")}
          </p>
          {result.best.length === 0 ? <p className="empty-inline">Nothing found for these choices.</p> : null}
          <ol className="csim-candidates">
            {result.best.map((c, i) => (
              <li key={i} className={c.deathsPerHour > 0 ? "csim-candidate csim-candidate--dies" : "csim-candidate"}>
                <div className="csim-candidate-head">
                  <strong>
                    {c.dungeonsPerHour > 0 ? `${n(c.dungeonsPerHour)} runs/h · ` : ""}
                    {n(c.killsPerHour)} kills/h
                  </strong>
                  <span>{formatNumber(Math.round(c.xpPerHour))} XP/h</span>
                  <span>{formatNumber(Math.round(c.damageTakenPerHour))} HP lost/h</span>
                  {c.ammoPerHour > 0 ? <span>{n(c.ammoPerHour)} ammo/h</span> : null}
                  {c.deathsPerHour > 0 ? <span className="risk-text--deadly">dies {n(c.deathsPerHour)}/h</span> : null}
                  <span className="csim-stance">
                    {c.stance.name}
                    {c.spell ? ` · ${c.spell.name}` : ""}
                  </span>
                  <button type="button" className="btn btn--small" onClick={() => use(c)}>
                    Use this
                  </button>
                </div>
                <div className="sim-gear">
                  {[...c.items, ...c.toolbeltItems].map((it, k) => {
                    const missing = c.notOwned.some((m) => m.id === it.id);
                    return (
                      <span key={k} title={missing ? `${it.name} (to get)` : it.name} className={missing ? "csim-missing" : undefined}>
                        <ItemIcon icon={it.icon} name={it.name} size={28} />
                      </span>
                    );
                  })}
                  {c.prayers.map((p) => (
                    <span key={p.id} title={`Prayer: ${p.name}`} className="csim-prayer">
                      <ItemIcon icon={p.icon} name={p.name} size={24} />
                    </span>
                  ))}
                  {c.imbuement ? (
                    <span title={`Imbuement: ${c.imbuement.name}`} className="csim-prayer">
                      <ItemIcon icon={c.imbuement.icon} name={c.imbuement.name} size={24} />
                    </span>
                  ) : null}
                </div>
              </li>
            ))}
          </ol>
        </>
      ) : null}
    </section>
  );
}
