import { useId, useState } from "react";
import { api } from "../api/client";
import type { EnemySummary, PlanQuantity, PlanShopping, WorldFarmChoice, WorldFarmMenu, WorldGoalSources, WorldGold, WorldPart, WorldPassive, WorldPlanResult } from "../api/types";
import { IconPicker } from "../components/IconPicker";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { ItemPicker } from "../components/PlannerItemPicker";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import { orderLabel } from "../data/worldPlans";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { Quantities } from "./PlannerCommon";

type Choices = Record<string, string>;
type FarmChoices = Record<string, WorldFarmChoice>;

function PlotPicker({ item, name, menu, farming, onFarming, inheritedPlots }: {
  inheritedPlots?: FarmChoices;
  item: string; name: string; menu: WorldFarmMenu; farming: FarmChoices; onFarming: (value: FarmChoices) => void;
}) {
  const { lookup } = useGameData();
  const choice = farming[item] ?? { plots: [] };
  const update = (patch: Partial<WorldFarmChoice>) => onFarming({ ...farming, [item]: { ...choice, ...patch } });
  const assigned = new Map(Object.entries({ ...inheritedPlots, ...farming }).filter(([id]) => id !== item)
    .flatMap(([id, c]) => c.plots.map(p => [p, lookup(id, "Item")?.name ?? id] as const)));
  const open = menu.plots.filter(p => p.available && !assigned.has(p.id));
  const all = open.length > 0 && open.every(p => choice.plots.includes(p.id));
  return (
    <fieldset className="next-plots" data-help="next.plots">
      <legend>{name} · Farming {menu.level} · {choice.plots.length} selected</legend>
      <div className="next-ask-row">
        <button type="button" className="btn btn--ghost btn--small" data-help="next.allPlots"
          disabled={!open.length && !choice.plots.length}
          onClick={() => update({ plots: all || !open.length ? [] : open.map(p => p.id) })}>
          {all || !open.length ? "Clear plots" : "Use all available"}
        </button>
        {menu.composts.length > 0 && (
          <label data-help="next.plotCompost">New plantings{" "}
            <Select aria-label={`Compost for ${name}`} value={choice.compost ?? ""}
              onChange={v => update({ compost: v ? String(v) : undefined })}>
              <option value="">Saved compost if available</option>
              <option value="none">No new compost</option>
              {menu.composts.map(c => <option key={c.item.id} value={c.item.id}>
                {c.item.name} · {formatNumber(c.quantity)} in bank
              </option>)}
            </Select>
          </label>
        )}
      </div>
      <div className="next-plot-list">
        {menu.plots.map(p => {
          const used = assigned.get(p.id);
          const selected = choice.plots.includes(p.id);
          return (
            <label key={p.id} data-help="next.plot" className="next-plot">
              <input type="checkbox" checked={selected} disabled={!selected && (!p.available || !!used)}
                aria-label={`Use ${p.name} for ${name}`}
                onChange={() => update({ plots: selected ? choice.plots.filter(id => id !== p.id) : [...choice.plots, p.id] })} />
              <span><strong>{p.name}</strong>
                <small>{used ? `Used for ${used}` : p.state}
                  {p.applied && ` · ${p.applied} applied`}
                  {!choice.compost && p.selected && p.selected !== p.applied && ` · ${p.selected} selected`}
                </small>
              </span>
            </label>
          );
        })}
      </div>
      <p className="planner-hint">Current crops and applied compost stay in place. A named compost is required for new plantings.</p>
    </fieldset>
  );
}

function MaterialSources({ items, choose, help, purpose }: {
  items: PlanQuantity[]; choose?: (id: string) => void; help: "next.planting" | "next.upkeep"; purpose: string;
}) {
  return items.map(({ item, quantity }) => choose ?
    <button type="button" className="btn btn--ghost btn--small" data-help={help} key={item.id}
      aria-label={`Choose source for ${item.name} ${purpose}`} onClick={() => choose(item.id)}>
      {formatNumber(quantity)} × {item.name} · Source
    </button> :
    <span key={item.id}>{formatNumber(quantity)} × {item.name}</span>);
}

export function SourceRow({ rowId, item, value, onChange, dropsOnly, fight, canClear, saveReadAt, farming, onFarming, addSource, addUpkeep, repairPastures, producer, defaults, inheritedPlots }: {
  rowId?: string;
  defaults?: Choices;
  inheritedPlots?: FarmChoices;
  item: string; value?: string; onChange: (choice: string) => void;
  farming: FarmChoices; onFarming: (value: FarmChoices) => void;
  addSource?: (id: string) => void;
  addUpkeep?: (id: string) => void;
  repairPastures: boolean;
  producer?: "farm" | "ranch";
  dropsOnly: boolean; fight: boolean; canClear: boolean; saveReadAt?: string;
}) {
  const { lookup } = useGameData();
  const name = lookup(item, "Item")?.name ?? item;
  const { value: data, loading, error } = useFetch(() => api.worldSources(item), `world-sources-${item}-${saveReadAt}`);
  const options = (data ?? []).filter((s) => producer ? s.kind === producer : !dropsOnly || s.kind === "enemy");
  const selected = options.find((s) => s.key === value);
  const compost = selected?.farm?.composts.find(c => c.item.id === farming[item]?.compost);
  const automatic = !value && producer === "farm" ? options.find(s => s.farm) : undefined;
  const materials = [...(selected?.planting ?? automatic?.planting ?? []), ...(compost ? [{ item: compost.item, quantity: 1 }] : [])];
  const herd = selected ?? (!value && producer === "ranch" ? options.find(s => s.kind === "ranch") : undefined);
  const allowEnemies = dropsOnly || fight;
  const fromPlan = defaults?.[item];
  const inherited = data?.find(s => s.key === fromPlan);
  const automaticChoice = value === "auto";
  const unavailable = !loading && (!!value && !automaticChoice
    ? !selected?.available || (selected.kind === "enemy" && !allowEnemies)
    : !value && !!fromPlan && dropsOnly && inherited?.kind !== "enemy");
  return (
    <div className="next-source-row" id={rowId} tabIndex={-1}>
      <span>{name}</span>
      <Select data-help="next.source" aria-label={`Source of ${name}`} value={value ?? ""}
        disabled={loading || (!options.length && !value)} onChange={(v) => onChange(String(v))}>
        <option value="">{loading ? "Looking up sources…" : defaults
          ? `Plan · ${inherited?.name ?? fromPlan ?? "Automatic"}`
          : options.length || value ? "Automatic" : "No known source"}</option>
        {(fromPlan || automaticChoice) && <option value="auto">Automatic for this goal</option>}
        {value && !automaticChoice && !selected && <option value={value} disabled>Source unavailable</option>}
        {options.map((s) => {
          const off = s.kind === "enemy" && !allowEnemies;
          return <option key={s.key} value={s.key} disabled={!s.available || off}>
            {s.name}{!s.available ? ` · ${s.reason ?? "Locked"}` : off ? " · Combat off" : ""}
          </option>;
        })}
      </Select>
      <button type="button" className="btn btn--ghost btn--small" data-help="next.removeSource" disabled={!canClear}
        aria-label={`Clear source of ${name}`} onClick={() => onChange("")}>Clear</button>
      {error || unavailable ? <span className="sim-error">{error ?? "Review this source or switch to Automatic."}</span> : null}
      {selected?.farm && <PlotPicker item={item} name={name} menu={selected.farm} farming={farming} onFarming={onFarming} inheritedPlots={inheritedPlots} />}
      {materials.length > 0 && (
        <div className="next-ask-row next-planting" data-help="next.planting">
          <span>Per new planting</span>
          <MaterialSources items={materials} choose={addSource} help="next.planting" purpose={`to plant ${name}`} />
        </div>
      )}
      {herd?.kind === "ranch" && ([
        ["Next feeding", herd.feed],
        ["Repairs due now", repairPastures ? herd.repairs : undefined],
      ] as const).map(([label, lines]) => !!lines?.length && (
        <div key={label} className="next-ask-row next-planting" data-help="next.upkeep">
          <span>{label}</span>
          <MaterialSources items={lines} choose={addUpkeep} help="next.upkeep" purpose={`for ${name}`} />
        </div>
      ))}
      {selected?.available && !selected.farm && (selected.kind === "farm" || selected.kind === "ranch" || selected.kind === "mill") && (
        <span className="planner-hint" data-help="next.passive">
          {selected.kind === "farm" ? "Uses planted crops and the selected seeds. Check the timeline for manual work."
            : selected.kind === "mill" ? "Uses only ingredients already loaded in the Grain Mill."
            : "Uses the herd, feed and automatic replacements on this save."}
        </span>
      )}
    </div>
  );
}

export interface GoalSourceChoice extends WorldGoalSources {
  id: string;
  number: number;
  target?: string;
  drop?: string;
  name?: string;
}

export function SourceChoices({ choices: defaults, onChange, target, laterItems = [], drop, laterDrops = [], fight, saveReadAt,
    farming: defaultPlots, gatherPlanting, gatherUpkeep, repairPastures, producer, goals = [] }: {
  choices: Choices; farming: FarmChoices;
  onChange: (number: number, sources: Choices, farming: FarmChoices) => void;
  goals?: GoalSourceChoice[];
  gatherPlanting: boolean; gatherUpkeep: boolean; repairPastures: boolean;
  producer?: "farm" | "ranch";
  target?: string; laterItems?: string[]; drop?: string; laterDrops?: string[]; fight: boolean; saveReadAt?: string;
}) {
  const { lookup } = useGameData();
  const [open, setOpen] = useState(false);
  const [extra, setExtra] = useState<string>();
  const prefix = useId();
  const [scope, setScope] = useState("plan");
  const goal = goals.find(g => g.id === scope);
  const choices = goal ? goal.sources ?? {} : defaults;
  const farming = goal ? goal.farming ?? {} : defaultPlots;
  const inheritedPlots = goal && Object.fromEntries(Object.entries(defaultPlots).filter(([id]) => !choices[id]));
  const picked = Object.keys(choices);
  const overrides = goals.reduce((n, g) => n + Object.keys(g.sources ?? {}).length, 0);
  const fixed = goal ? [goal.target, goal.drop, ...Object.keys(defaults)] : [target, ...laterItems, drop, ...laterDrops];
  const ids = [...new Set([...fixed, ...picked, extra].filter((x): x is string => !!x))];
  const update = (items: Choices, plots: FarmChoices) => onChange(goal?.number ?? 0, items, plots);
  const addSource = (id: string) => {
    if (!ids.includes(id)) setExtra(id);
    requestAnimationFrame(() => {
      const row = document.getElementById(prefix + id);
      row?.focus({ preventScroll: true });
      row?.scrollIntoView({ block: "nearest" });
    });
  };
  const choose = (id: string, key: string) => {
    const next = { ...choices };
    if (key) next[id] = key;
    else delete next[id];
    const plots = { ...farming };
    if (key !== "farm:choose") delete plots[id];
    if (extra === id) setExtra(undefined);
    update(next, plots);
  };
  const count = Object.keys(defaults).length;
  return (
    <details className="next-source-choices" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary data-help="next.sources">Item sources · {count ? `${count} chosen` : "automatic"}
        {overrides > 0 && ` · ${overrides} goal ${overrides === 1 ? "override" : "overrides"}`}</summary>
      {open && <div className="next-source-body">
        {goals.length > 0 && (
          <label className="field field--inline" data-help="next.sourceGoal">
            <span className="field-label">Edit sources for</span>
            <Select aria-label="Edit sources for" value={goal?.id ?? "plan"}
              onChange={v => { setScope(String(v)); setExtra(undefined); }}>
              <option value="plan">Plan defaults</option>
              {goals.map(g => {
                const id = g.drop ?? g.target;
                const name = id ? lookup(id, "Item")?.name : g.name;
                const n = Object.keys(g.sources ?? {}).length;
                return <option key={g.id} value={g.id}>Goal {g.number}{name && ` · ${name}`}{n > 0 && ` (${n} chosen)`}</option>;
              })}
            </Select>
          </label>
        )}
        <p className="planner-hint">{goal ? "Clear a choice to follow the plan default. Automatic compares sources for this goal alone."
          : producer === "farm" ? "Only Farming earns Guild credit. Automatic uses empty plots and matching crops. Choose plots to set a different order or compost."
          : producer === "ranch" ? "Only Ranching earns Guild credit. Automatic uses your saved pastures, animals and supplies."
          : "Bank stock and incidental drops still count. Choose “Get outside the plan” to list the shortfall separately."}</p>
        {ids.map((id) => <SourceRow key={id} rowId={prefix + id} item={id} value={choices[id]} onChange={(v) => choose(id, v)}
          defaults={goal && defaults} inheritedPlots={inheritedPlots}
          producer={id === target ? producer : undefined}
          farming={farming} onFarming={plots => update(choices, plots)} addSource={gatherPlanting ? addSource : undefined}
          addUpkeep={gatherUpkeep ? addSource : undefined} repairPastures={repairPastures}
          dropsOnly={goal ? id === goal.drop : goals.length ? goals.some(g => g.drop === id && !g.sources?.[id])
            : id === drop || laterDrops.includes(id)} fight={fight}
          canClear={!!choices[id] || !fixed.includes(id)} saveReadAt={saveReadAt} />)}
        <div className="next-ask-row">
          <label data-help="next.addSource">Choose another item{" "}
            <ItemPicker key={`${goal?.number ?? 0}-${extra}`} label="Choose an item source" autoFocus={false} onChange={setExtra} />
          </label>
          <button type="button" data-help="next.clearSources" className="btn btn--ghost btn--small" disabled={!picked.length}
            onClick={() => { update({}, {}); setExtra(undefined); }}>{goal ? "Reset goal sources" : "Reset sources"}</button>
        </div>
      </div>}
    </details>
  );
}

export function LootEnemies({ enemies, selected, onChange, item, automatic, saveReadAt }: {
  enemies: EnemySummary[]; selected: string[]; onChange: (ids: string[]) => void;
  item?: string; automatic: boolean; saveReadAt?: string;
}) {
  const [open, setOpen] = useState(false);
  const { lookup } = useGameData();
  const target = open ? item : undefined;
  const sources = useFetch(target ? () => api.worldSources(target) : null, target ? `loot-${target}-${saveReadAt}` : "");
  const direct = new Set(target && !sources.loading && !sources.error
    ? sources.value?.filter(s => s.kind === "enemy" && s.available).map(s => s.key) : []);
  const name = (id: string) => enemies.find(e => e.id === id)?.name ?? id;
  const options = open ? enemies.filter(e => (e.dropCount > 0 || direct.has("enemy:" + e.id)) && !selected.includes(e.id))
    .map(e => ({
      id: e.id, name: e.name, icon: e.icon, sub: `Combat level ${e.combatLevel}`,
      group: target && direct.size
        ? direct.has("enemy:" + e.id) ? `Drops ${lookup(target)?.name ?? "this item"}` : "Other enemies"
        : undefined,
    })).sort((a, b) => (a.group ?? "").localeCompare(b.group ?? "") || a.name.localeCompare(b.name)) : [];
  return (
    <details className="next-loadout" onToggle={e => setOpen(e.currentTarget.open)}>
      <summary data-help="next.lootEnemies">
        Compare gear for specific enemies{selected.length > 0 && " · " + selected.map(name).join(", ")}
      </summary>
      {open && <>
        <p className="planner-hint">
          {automatic ? "Also check these enemies alongside the top four per item." : "Search owned gear only for these enemies."}
          {" "}Other sources stay eligible. To require a particular enemy, use Item sources.
        </p>
        <div className="next-chosen" data-help="next.lootEnemies">
          <IconPicker options={options} disabled={!options.length || (!!target && sources.loading)}
            placeholder="Add an enemy" onChange={id => { if (id) onChange([...selected, id]); }} portal />
          {selected.map(id => <button key={id} type="button" className="btn btn--ghost btn--small"
            aria-label={`Remove ${name(id)} from gear searches`} onClick={() => onChange(selected.filter(e => e !== id))}>
            {name(id)} ×
          </button>)}
        </div>
      </>}
    </details>
  );
}

export function AppliedSources({ sources, defaults }: { sources: WorldPlanResult["sources"]; defaults?: boolean }) {
  const { lookup } = useGameData();
  if (!sources) return null;
  return (
    <div className="planner-hint next-applied-lists" data-help="next.sources">
      {Object.entries(sources).map(([id, choice]) => (
        <div key={id}>{defaults ? "Default source" : "Source"} of {choice.itemName ?? lookup(id, "Item")?.name ?? id} · {choice.name}</div>
      ))}
    </div>
  );
}

export function PassiveReport({ lines, shared, duration, following, unit }: {
  lines?: WorldPassive[]; shared: number; duration: (hours?: number) => string; following?: boolean; unit?: string;
}) {
  if (!lines?.length) return null;
  const credit = (n: number) => {
    if (unit === "herd") return " · one enclosure";
    if (unit === "animals petted") return ` · ${formatNumber(n)} ${n === 1 ? "animal" : "animals"} petted for the Guild`;
    const noun = unit === "harvests" ? "harvest" : "item";
    return ` · ${formatNumber(n)} ${noun}${n === 1 ? "" : "s"} for the Guild`;
  };
  return (
    <div className="next-passive" data-help="next.passive">
      {lines.map((p) => (
        <details key={`${p.goalNumber ?? 0}-${p.grainMill ? "mill" : p.skill}`} className="next-loot">
          <summary>
            {p.goalNumber != null && `${orderLabel(p.goalNumber, shared)} · `}
            <strong>{p.grainMill ? "Grain Mill" : unit === "herd" ? "Herd setup" : p.skill === "ranching" ? "Saved pastures" : p.chosenPlots ? "Farming plots" : "Saved plots"}</strong>
            {following && " · remaining"}
            {p.xp != null && ` · ${formatNumber(p.xp)} ${p.skill === "farming" ? "Farming" : "Ranching"} XP`}
            {p.taskProgress != null && credit(p.taskProgress)}
            {p.firstHours != null && ` · first yield ${p.firstHours === 0 ? "now" : "at " + duration(p.firstHours)}`}
            {p.xp == null && (p.waitHours > 0 ? ` · ${duration(p.waitHours)} waiting` : " · no extra wait")}
            {p.manual > 0 && ` · ${p.manual} manual ${p.manual === 1 ? "step" : "steps"}`}
          </summary>
          {!!p.supplies.length && <div><strong>{p.grainMill ? "From mill storage" : "Uses"}</strong> <Quantities list={p.supplies} /></div>}
          {!!p.toolbelt?.length && <div><strong>From toolbelt</strong> <Quantities list={p.toolbelt} /></div>}
          {!!p.products.length && <div><strong>Expected output</strong> <Quantities list={p.products} /></div>}
          <div className="planner-hint">
            {p.batches > 0 && `${p.batches} ${p.batches === 1 ? "batch" : "batches"}${p.grainMill || p.xp != null || unit === "animals petted" || unit === "animal hours" ? "" : " for the selected items"}. `}
            {p.grainMill ? "The running recipe stops when its stored ingredients run out. Output goes to the bank." :
              unit === "herd" ? "Costs include land, construction and animals as needed, plus any treats eaten on purchase." :
              p.skill === "ranching" ? "Totals include other products and upkeep for all occupied pastures." :
              "Follow the manual steps at the times shown, including any changes to automation."}
          </div>
        </details>
      ))}
    </div>
  );
}

/** Show the total for the displayed route, including the split by goal.
 * The live card has only the current goal's remaining list. */
export function GoldReport({ gold, parts, following, duration }: {
  gold?: WorldGold; parts?: WorldPart[]; following?: boolean; duration: (hours?: number) => string;
}) {
  if (!gold) return null;
  const shared = parts?.filter(p => p.sharedFor).length ?? 0;
  const amount = (n: number) => n.toLocaleString(undefined, { maximumFractionDigits: 2 });
  const transfers = (g: WorldGold) => [
    g.earned > 0 && `${amount(g.earned)} earned`,
    g.spent > 0 && `${amount(g.spent)} spent`,
  ].filter(Boolean).join(" · ");
  return (
    <details className="next-level-list" data-help="next.gold">
      <summary>
        {following ? "GP for the active goal" : "GP on this route"} · {transfers(gold) || "Compare supply costs"}
      </summary>
      {(gold.spent > 0 || gold.earned > 0) && (
        <p className="planner-hint">Estimated balance from {amount(gold.start)} to {amount(gold.end)} GP.</p>
      )}
      {parts && (
        <ul>
          {parts.map(({ gold: g }, i) => g && (g.spent > 0 || g.earned > 0)
            ? <li key={i}>{orderLabel(i + 1, shared)} · {transfers(g)}</li> : null)}
        </ul>
      )}
      {gold.method && gold.gpPerHour != null ? (
        <p className="planner-hint">
          At the start of this plan, the best rate after supplies was {formatNumber(Math.round(gold.gpPerHour))} GP/h with {gold.method}.
          {gold.replacementHours != null && ` Replacing the GP spent would take about ${duration(gold.replacementHours)}. This estimate is separate from the plan time.`}
        </p>
      ) : (gold.spent > 0 || !gold.earned) && <p className="planner-hint">No repeatable GP rate was available at the start of the plan.</p>}
    </details>
  );
}

export function ShoppingList({ lines, parts, following, duration }: {
  lines?: PlanShopping[]; parts?: WorldPart[]; following?: boolean; duration: (hours?: number) => string;
}) {
  if (!lines?.length) return null;
  const shared = parts?.filter(p => p.sharedFor).length ?? 0;
  return (
    <div className="next-shopping" data-help="next.shopping">
      <strong>{following ? "Shopping left for this goal" : "Shopping list"}</strong>
      <p className="planner-hint">
        Get these items separately. Plan times exclude the time to get them.
        {!following && " Quantities follow the example shown."}
      </p>
      <table className="planner-table" aria-label={following ? "Remaining shopping" : "Shopping list"}>
        <thead><tr>
          <th>Item</th>
          {parts && <th>Needed by</th>}
          <th className="num">From scratch</th>
        </tr></thead>
        <tbody>
          {lines.map(({ item, quantity, hours }) => (
            <tr key={item.id}>
              <td><ObjectRefChip objectRef={item} quantity={quantity} /></td>
              {parts && <td>{parts.flatMap((part, i) => {
                const line = part.shopping?.find(p => p.item.id === item.id);
                return line ? [`${orderLabel(i + 1, shared)} ×${formatNumber(line.quantity)}`] : [];
              }).join(", ")}</td>}
              <td className="num">{hours == null ? "Unknown" : `≈ ${duration(hours)}`}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
