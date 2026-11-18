import { useEffect, useMemo, useState } from "react";
import { api } from "../api/client";
import type { SimAction, SimChoice, SimFood, SimRequest, SimResult, SimSetup, SimSlot, SimStopKind, SimTarget } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import type { IconOption } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { combatRequestOf, useCombatLoadout } from "../data/combatLoadout";

/** "12 min", "5.2 h", "3 d 4 h". */
function formatDuration(h: number): string {
  if (h < 1) return `${Math.max(1, Math.round(h * 60))} min`;
  if (h < 48) return `${h.toFixed(h < 10 ? 1 : 0)} h`;
  const d = Math.floor(h / 24);
  return `${formatNumber(d)} d ${Math.round(h - d * 24)} h`;
}

function num(v: number): string {
  if (v === 0) return "0";
  if (Math.abs(v) >= 100) return formatNumber(Math.round(v));
  if (Math.abs(v) >= 10) return v.toFixed(1);
  if (Math.abs(v) >= 0.01) return v.toFixed(2);
  return v.toPrecision(2);
}

/** Expected waiting time for something that happens `perHour` times an hour. */
function every(perHour?: number): string {
  if (!perHour || perHour <= 0) return "—";
  return `every ~${formatDuration(1 / perHour)}`;
}

export function SimulatorsScreen({ hostConnected, onEditCombat }: { hostConnected: boolean; onEditCombat?: () => void }) {
  const { version } = useGameData();
  const skills = useFetch(hostConnected ? api.simSkills : null, `sim-skills@${version}`);
  const [skill, setSkill] = useState("thieving");
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Simulators need the tool running</div>
          <div className="empty-state-text">They start from your save's levels, gear and food.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen sim-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Simulators</h1>
          <p className="screen-subtitle">
            Runs the game's own loop tick by tick (60 ticks/s) with its random rolls: rare drops, rare species, observations, stuns, damage and food.
          </p>
        </div>
      </header>
      <div className="tabs calc-tabs" role="tablist">
        {(skills.value ?? []).map((s) => (
          <button
            key={s.key}
            type="button"
            role="tab"
            aria-selected={skill === s.key}
            className={skill === s.key ? "tab tab--active" : "tab"}
            onClick={() => setSkill(s.key)}
          >
            <ItemIcon icon={s.icon} name={s.name} size={16} />
            {s.name}
            <span className="tab-count">{s.level}</span>
          </button>
        ))}
      </div>
      {skill === "combat" ? <CombatSim version={version} onEditCombat={onEditCombat} /> : <SkillSim key={skill} skill={skill} version={version} />}
    </div>
  );
}

function pickDefault(actions: SimAction[]): string | undefined {
  const open = actions.filter((a) => a.unlocked);
  return (open.length ? open : actions).reduce<SimAction | undefined>((best, a) => (!best || a.levelRequired >= best.levelRequired ? a : best), undefined)?.id;
}

function SkillSim({ skill, version }: { skill: string; version: string }) {
  const setupFetch = useFetch(() => api.simSetup(skill), `${skill}@${version}`);
  const setup = setupFetch.value;
  const [actionId, setActionId] = useState<string>();
  const action = setup?.actions.find((a) => a.id === actionId);
  useEffect(() => {
    if (setup && !actionId) setActionId(pickDefault(setup.actions));
  }, [setup, actionId]);

  const [trap, setTrap] = useState<string>();
  const [trapless, setTrapless] = useState(false);
  const [bait, setBait] = useState(false);
  const [toolbelt, setToolbelt] = useState<Record<string, string | null>>({});
  const [food, setFood] = useState(""); // "" = as in game, "none", or an item id
  const [foodCount, setFoodCount] = useState<string>("");
  const [unlimited, setUnlimited] = useState(false);
  const [stopKind, setStopKind] = useState<SimStopKind>("hours");
  const [stopValue, setStopValue] = useState<Record<SimStopKind, string>>({ hours: "24", level: "", supplies: "", event: "1" });
  const [stopTarget, setStopTarget] = useState<string>();
  const [result, setResult] = useState<SimResult>();
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<string>();

  const targets = useFetch(actionId ? () => api.simTargets(skill, actionId) : null, `${skill}|${actionId}|${version}`);
  // Reset per-action choices when the action changes.
  useEffect(() => {
    setTrap(undefined);
    setTrapless(false);
    setStopTarget(undefined);
    setResult(undefined);
  }, [actionId]);

  if (!setup) return <p className="empty-inline calc-body">{setupFetch.error ?? "Loading…"}</p>;
  const levelDefault = String(Math.min(setup.level + 1, 120));
  const chosenFood: SimFood | undefined =
    food === "none" ? undefined : setup.foods.find((f) => f.item.id === (food || setup.savedFood?.id));

  const run = async () => {
    if (!actionId) return;
    setRunning(true);
    setError(undefined);
    const req: SimRequest = {
      action: actionId,
      toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
      food: food || undefined,
      foodCount: foodCount ? Number(foodCount) : food && food !== "none" && chosenFood && chosenFood.owned === 0 ? 1000 : undefined,
      trap: trap ?? action?.defaultTrap,
      trapless,
      bait,
      unlimited,
      stopKind,
      stopValue: Number(stopKind === "level" ? stopValue.level || levelDefault : stopValue[stopKind]) || 0,
      stopTarget: stopKind === "event" ? (stopTarget ?? targets.value?.[0]?.id) : undefined,
    };
    try {
      setResult(await api.simRun(skill, req));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Simulation failed");
    } finally {
      setRunning(false);
    }
  };

  return (
    <div className="calc-body sim-body">
      <aside className="sim-setup">
        <ActionPicker setup={setup} value={actionId} onChange={setActionId} />

        {action?.traps && action.traps.length > 0 ? (
          <section className="sim-section">
            <h4 className="skill-title">Trap & bait</h4>
            <IconPicker
              value={trap ?? action.defaultTrap}
              options={action.traps.map(choiceOption)}
              onChange={(id) => id && setTrap(id)}
              disabled={trapless}
              title={trapless ? "Trapless: no trap used" : undefined}
            />
            {action.trapless ? (
              <label className="toggle">
                <input type="checkbox" checked={trapless} onChange={(e) => setTrapless(e.target.checked)} />
                Trapless (if unlocked)
              </label>
            ) : null}
            {action.bait ? (
              <label className="toggle">
                <input type="checkbox" checked={bait} onChange={(e) => setBait(e.target.checked)} />
                Use {action.bait.name}
              </label>
            ) : null}
          </section>
        ) : null}

        <section className="sim-section">
          <h4 className="skill-title">
            Toolbelt{" "}
            {Object.keys(toolbelt).length ? (
              <button type="button" className="btn btn--ghost btn--small" onClick={() => setToolbelt({})}>
                reset to save
              </button>
            ) : null}
          </h4>
          <ToolbeltGrid slots={setup.toolbelt} overrides={toolbelt} onChange={setToolbelt} />
          <p className="sim-hint">Shop upgrades, pets, astrology, guild ranks and other skill bonuses come from your save.</p>
        </section>

        {setup.takesDamage ? (
          <section className="sim-section">
            <h4 className="skill-title">Food</h4>
            <IconPicker
              value={food === "none" ? undefined : (food || setup.savedFood?.id)}
              options={setup.foods.map((f) => foodOption(f, setup.savedFood?.id))}
              noneLabel="No food"
              onChange={(id) => setFood(id === undefined ? "none" : id === setup.savedFood?.id ? "" : id)}
              changed={food !== "" && food !== setup.savedFood?.id}
              title="Auto-eat food"
            />
            {food !== "none" ? (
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
          </section>
        ) : null}

        <section className="sim-section">
          <h4 className="skill-title">Run until</h4>
          <StopRow kind="hours" current={stopKind} onPick={setStopKind}>
            <input className="input sim-number" type="number" min={0.1} step="any" value={stopValue.hours}
              onChange={(e) => setStopValue((v) => ({ ...v, hours: e.target.value }))} /> hours
          </StopRow>
          <StopRow kind="level" current={stopKind} onPick={setStopKind}>
            level <input className="input sim-number" type="number" min={2} max={120} placeholder={levelDefault} value={stopValue.level}
              onChange={(e) => setStopValue((v) => ({ ...v, level: e.target.value }))} />
          </StopRow>
          {skill !== "astrology" ? (
            <StopRow kind="supplies" current={stopKind} onPick={setStopKind}>
              {skill === "thieving" ? "the food runs out" : "traps or bait run out"}
            </StopRow>
          ) : null}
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
          <label className="toggle" title="Ignore how many traps, bait or food you own">
            <input type="checkbox" checked={unlimited} onChange={(e) => setUnlimited(e.target.checked)} />
            Unlimited supplies
          </label>
          <button type="button" className="btn btn--primary sim-run" disabled={running || !actionId} onClick={run}>
            {running ? "Simulating…" : "Simulate"}
          </button>
          {error ? <p className="sim-error">{error}</p> : null}
        </section>
      </aside>

      <div className="sim-results">
        {result ? <Results result={result} /> : <p className="empty-inline">Pick an action and press Simulate.</p>}
        <Targets targets={result?.targets ?? targets.value ?? []} ran={!!result} />
      </div>
    </div>
  );
}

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

/**
 * Combat: one enemy fought again and again with the Combat tab's gear and fighting setup, tick by
 * tick, with food running out, deaths, level-ups and every drop rolled.
 */
function CombatSim({ version, onEditCombat }: { version: string; onEditCombat?: () => void }) {
  const setupFetch = useFetch(() => api.simSetup("combat"), `combat@${version}`);
  const setup = setupFetch.value;
  const loadout = useCombatLoadout();
  const creq = combatRequestOf(loadout);
  const creqKey = JSON.stringify(creq);
  const fighting = useFetch(() => api.combatSetup(creq), `fight|${creqKey}|${version}`);
  const equipment = useFetch(api.equipment, `equipment@${version}`);
  const [actionId, setActionId] = useState<string>();
  const [toolbelt, setToolbelt] = useState<Record<string, string | null>>({});
  const [food, setFood] = useState(""); // "" = the Combat tab's (else the save's), "none", or an item id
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
    if (setup && !actionId) setActionId(setup.actions[0]?.id);
  }, [setup, actionId]);
  useEffect(() => {
    setStopTarget(undefined);
    setResult(undefined);
  }, [actionId]);

  if (!setup) return <p className="empty-inline calc-body">{setupFetch.error ?? "Loading…"}</p>;
  const fs = fighting.value;
  const tabFood = loadout.setup.food && loadout.setup.food !== "none" ? loadout.setup.food : undefined;
  const effectiveFood = food === "none" ? undefined : food || (loadout.setup.food === "none" ? undefined : tabFood ?? setup.savedFood?.id);
  const chosenFood = setup.foods.find((f) => f.item.id === effectiveFood);
  const byId = new Map((equipment.value?.equippable ?? []).map((e) => [e.item.id, e.item]));
  const worn = loadout.equipment
    ? Object.values(loadout.equipment).map((id) => byId.get(id)).filter((x) => x !== undefined)
    : (equipment.value?.equipped ?? []).filter((e) => !e.occupied).map((e) => e.item);
  const nameIn = (list: { item: { id: string; name: string } }[] | undefined, id?: string) => list?.find((c) => c.item.id === id)?.item.name;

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
    <div className="calc-body sim-body">
      <aside className="sim-setup">
        <ActionPicker setup={setup} value={actionId} onChange={setActionId} title="Enemy" levelLabel="combat lvl" />

        <section className="sim-section">
          <h4 className="skill-title">
            Loadout · from the Combat tab{" "}
            {onEditCombat ? (
              <button type="button" className="btn btn--ghost btn--small" onClick={onEditCombat}>
                edit
              </button>
            ) : null}
          </h4>
          <div className="sim-gear">
            {worn.map((it) => (
              <span key={it.id} title={it.name}>
                <ItemIcon icon={it.icon} name={it.name} size={28} />
              </span>
            ))}
          </div>
          {fs ? (
            <p className="sim-hint">
              {loadout.dirty ? "Edited gear" : loadout.source} · {fs.stances.find((x) => x.id === fs.stance)?.name ?? "—"}
              {nameIn(fs.spells, fs.spell) ? ` · ${nameIn(fs.spells, fs.spell)}` : ""}
              {nameIn(fs.imbuements, fs.imbuement) ? ` · ${nameIn(fs.imbuements, fs.imbuement)}` : ""}
              {fs.prayers.length ? ` · ${fs.prayers.map((p) => nameIn(fs.prayerChoices, p) ?? p).join(", ")}` : " · no prayers"}
            </p>
          ) : null}
        </section>

        <section className="sim-section">
          <h4 className="skill-title">
            Combat toolbelt{" "}
            {Object.keys(toolbelt).length ? (
              <button type="button" className="btn btn--ghost btn--small" onClick={() => setToolbelt({})}>
                reset to save
              </button>
            ) : null}
          </h4>
          <ToolbeltGrid slots={setup.toolbelt} overrides={toolbelt} onChange={setToolbelt} />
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
            the food runs out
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
          <label className="toggle" title="Ignore how much food you own">
            <input type="checkbox" checked={unlimited} onChange={(e) => setUnlimited(e.target.checked)} />
            Unlimited food
          </label>
          <button type="button" className="btn btn--primary sim-run" disabled={running || !actionId || (stopKind === "level" && !stopValue.level)} onClick={run}>
            {running ? "Simulating…" : "Simulate"}
          </button>
          {error ? <p className="sim-error">{error}</p> : null}
          <p className="sim-hint">
            Runes, ammo and prayer points are counted, not limited. After a death the fight restarts (the game would stop and take an item).
          </p>
        </section>
      </aside>

      <div className="sim-results">
        {result ? <Results result={result} /> : <p className="empty-inline">Pick an enemy and press Simulate.</p>}
        <Targets targets={result?.targets ?? targets.value ?? []} ran={!!result} />
      </div>
    </div>
  );
}

function choiceOption(c: SimChoice): IconOption {
  return {
    id: c.item.id,
    name: c.item.name,
    icon: c.item.icon,
    sub: c.owned === undefined ? undefined : `${formatNumber(c.owned)} in bank`,
    dim: c.owned === 0,
  };
}

function foodOption(f: SimFood, saved?: string): IconOption {
  return {
    id: f.item.id,
    name: `${f.item.name}${f.item.id === saved ? " · in game" : ""}`,
    icon: f.item.icon,
    sub: [`heals ${f.healing}`, `${formatNumber(f.owned)} owned`, f.bonus].filter(Boolean).join(" · "),
    dim: f.owned === 0,
  };
}

/** The skill's toolbelt in the game's grid (empty rows dropped); click a slot to swap its item. */
function ToolbeltGrid({
  slots,
  overrides,
  onChange,
}: {
  slots: SimSlot[];
  overrides: Record<string, string | null>;
  onChange: (next: Record<string, string | null>) => void;
}) {
  const rows = [...new Set(slots.map((s) => s.y))].sort((a, b) => a - b);
  return (
    <div className="toolbelt-grid">
      {slots.map((slot) => {
        const changed = slot.id in overrides;
        const value = changed ? (overrides[slot.id] ?? undefined) : slot.current?.id;
        const options = slot.choices.map(choiceOption);
        if (slot.current && !options.some((o) => o.id === slot.current!.id))
          options.unshift({ id: slot.current.id, name: slot.current.name, icon: slot.current.icon });
        return (
          <div key={slot.id} style={{ gridColumn: slot.x + 1, gridRow: rows.indexOf(slot.y) + 1 }}>
            <IconPicker
              variant="tile"
              label={slot.name.replace(/^(Thieving|Hunting|Astrology) /, "")}
              value={value}
              options={options.map((o) => (o.id === slot.current?.id ? { ...o, name: `${o.name} · equipped` } : o))}
              noneLabel="Empty"
              changed={changed}
              disabled={options.length === 0}
              onChange={(id) => {
                const next = { ...overrides };
                if ((id ?? null) === (slot.current?.id ?? null)) delete next[slot.id];
                else next[slot.id] = id ?? null;
                onChange(next);
              }}
            />
          </div>
        );
      })}
    </div>
  );
}

function ActionPicker({ setup, value, onChange, title = "What to do", levelLabel = "lvl" }: { setup: SimSetup; value?: string; onChange: (id: string) => void; title?: string; levelLabel?: string }) {
  const groups = useMemo(() => {
    const map = new Map<string, SimAction[]>();
    for (const a of [...setup.actions].sort((x, y) => x.levelRequired - y.levelRequired)) {
      const g = a.group ?? setup.name;
      map.set(g, [...(map.get(g) ?? []), a]);
    }
    return [...map.entries()];
  }, [setup]);
  const action = setup.actions.find((a) => a.id === value);
  return (
    <section className="sim-section">
      <h4 className="skill-title">{title}</h4>
      <div className="sim-action">
        {action ? <ItemIcon icon={action.icon} name={action.name} size={32} /> : null}
        <select className="select" value={value ?? ""} onChange={(e) => onChange(e.target.value)}>
          {groups.map(([g, list]) => (
            <optgroup key={g} label={g}>
              {list.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.unlocked ? "" : "🔒 "}
                  {a.name} ({levelLabel} {a.levelRequired})
                </option>
              ))}
            </optgroup>
          ))}
        </select>
      </div>
      {action && !action.unlocked ? <p className="sim-hint sim-hint--warn">You can't do this yet; the simulation shows what it would be like.</p> : null}
    </section>
  );
}

function StopRow({ kind, current, onPick, children }: { kind: SimStopKind; current: SimStopKind; onPick: (k: SimStopKind) => void; children: React.ReactNode }) {
  return (
    <label className={current === kind ? "sim-stop sim-stop--on" : "sim-stop"}>
      <input type="radio" name="sim-stop" checked={current === kind} onChange={() => onPick(kind)} />
      <span className="sim-stop-body">{children}</span>
    </label>
  );
}

function Results({ result: r }: { result: SimResult }) {
  const count = (name: string) => r.counters.find((c) => c.name === name);
  const deaths = count("Deaths")?.total ?? 0;
  const xpDiff = r.expectedXpPerHour ? (r.xpPerHour / r.expectedXpPerHour - 1) * 100 : undefined;
  return (
    <div className="sim-result">
      <div className={r.hitCap || deaths > 0 ? "banner banner--warn" : "banner banner--info"}>
        <strong>{r.stopReason}</strong> · {formatDuration(r.hours)} simulated · {formatNumber(r.actions)} timer firings · computed in{" "}
        {r.wallMs < 1000 ? `${Math.round(r.wallMs)} ms` : `${(r.wallMs / 1000).toFixed(1)} s`}
      </div>
      <div className="sim-cards">
        <Card label="Level" value={r.startLevel === r.endLevel ? `${r.endLevel}` : `${r.startLevel} → ${r.endLevel}`} />
        <Card
          label="XP"
          value={formatNumber(Math.round(r.xpGained))}
          sub={`${formatNumber(Math.round(r.xpPerHour))}/h${xpDiff !== undefined ? ` (${xpDiff >= 0 ? "+" : ""}${xpDiff.toFixed(1)}% vs calculator)` : ""}`}
        />
        {r.food || r.foodAtStart !== undefined ? (
          <Card
            label="Food eaten"
            value={formatNumber(count("Food eaten")?.total ?? 0)}
            sub={`${num(count("Food eaten")?.perHour ?? 0)}/h${r.foodAtStart !== undefined ? ` of ${formatNumber(r.foodAtStart)}` : ""}${r.food ? ` · ${r.food.name}` : ""}`}
          />
        ) : null}
        {count("Damage taken") ? (
          <Card label="Damage taken" value={formatNumber(count("Damage taken")!.total)} sub={`${num(count("Damage taken")!.perHour)}/h`} />
        ) : null}
        {count("Stuns") ? <Card label="Stuns" value={formatNumber(count("Stuns")!.total)} sub={`${num(count("Stuns")!.perHour)}/h`} /> : null}
        {deaths ? <Card label="Deaths" value={formatNumber(deaths)} warn /> : null}
      </div>

      <div className="sim-tables">
        <AmountTable title="Gained" rows={r.gained} hours={r.hours} expected />
        {r.spent.length ? <AmountTable title="Spent / lost" rows={r.spent} hours={r.hours} /> : null}
        <table className="calc-table sim-table">
          <thead>
            <tr>
              <th>Counter</th>
              <th>Total</th>
              <th>Per hour</th>
            </tr>
          </thead>
          <tbody>
            {r.counters.map((c) => (
              <tr key={c.name}>
                <td className="sim-text">{c.name}</td>
                <td>{num(c.total)}</td>
                <td>{num(c.perHour)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {r.log.length ? (
        <section className="sim-log">
          <h4 className="skill-title">What happened (first few of each kind, every death and rare species)</h4>
          <ol>
            {r.log.map((l, i) => (
              <li key={i} className={`sim-log-${l.kind}`}>
                <span className="sim-log-time">{formatDuration(l.hours)}</span>
                {l.ref ? <ItemIcon icon={l.ref.icon} name={l.ref.name} size={16} /> : null}
                <span>{l.text}</span>
              </li>
            ))}
          </ol>
        </section>
      ) : null}
    </div>
  );
}

function Card({ label, value, sub, warn }: { label: string; value: string; sub?: string; warn?: boolean }) {
  return (
    <div className={warn ? "sim-card sim-card--warn" : "sim-card"}>
      <span className="sim-card-label">{label}</span>
      <strong className="sim-card-value">{value}</strong>
      {sub ? <span className="sim-card-sub">{sub}</span> : null}
    </div>
  );
}

function AmountTable({ title, rows, hours, expected }: { title: string; rows: SimResult["gained"]; hours: number; expected?: boolean }) {
  return (
    <table className="calc-table sim-table">
      <thead>
        <tr>
          <th>{title}</th>
          <th>Total</th>
          <th>Per hour</th>
          {expected ? <th title="Calculator's expected rate at the starting level">Calculator / h</th> : null}
        </tr>
      </thead>
      <tbody>
        {rows.map((x) => (
          <tr key={x.item.id} className={x.total === 0 ? "calc-row--locked" : ""}>
            <td className="sim-text">
              <ObjectRefChip objectRef={x.item} />
            </td>
            <td>{num(x.total)}</td>
            <td>{hours > 0 ? num(x.perHour) : "—"}</td>
            {expected ? <td>{x.expected !== undefined ? num(x.expected) : "—"}</td> : null}
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** Rare things of the action: expected rate, already seen in the save, and this run. */
function Targets({ targets, ran }: { targets: SimTarget[]; ran: boolean }) {
  if (!targets.length) return null;
  return (
    <section className="sim-section sim-targets">
      <h4 className="skill-title">Rare things here · your save's history</h4>
      <table className="calc-table sim-table">
        <thead>
          <tr>
            <th>Thing</th>
            <th>Kind</th>
            <th>Expected</th>
            <th title="From your save's statistics">In your save</th>
            {ran ? <th>This run</th> : null}
          </tr>
        </thead>
        <tbody>
          {targets.map((t) => (
            <tr key={t.id}>
              <td className="sim-text">
                <span className="calc-name">
                  {t.icon ? <ItemIcon icon={t.icon} name={t.name} size={18} /> : null}
                  {t.name}
                </span>
              </td>
              <td className="sim-text">{t.kind}</td>
              <td title={t.perHour ? `${num(t.perHour)} per hour` : undefined}>{every(t.perHour)}</td>
              <td>{t.found === undefined || t.found === null ? "—" : t.found > 0 ? <strong className="sim-found">✓ {formatNumber(t.found)}</strong> : "not yet"}</td>
              {ran ? <td>{t.inRun ? <strong>{formatNumber(t.inRun)}</strong> : "0"}</td> : null}
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
