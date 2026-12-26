import { useState } from "react";
import { api } from "../api/client";
import type { PlanShopping, WorldPart, WorldPassive, WorldPlanResult } from "../api/types";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { ItemPicker } from "../components/PlannerItemPicker";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import { orderLabel } from "../data/worldPlans";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { Quantities } from "./PlannerCommon";

type Choices = Record<string, string>;

function SourceRow({ item, value, onChange, dropsOnly, fight, canClear, saveReadAt }: {
  item: string; value?: string; onChange: (choice: string) => void;
  dropsOnly: boolean; fight: boolean; canClear: boolean; saveReadAt?: string;
}) {
  const { lookup } = useGameData();
  const name = lookup(item, "Item")?.name ?? item;
  const { value: data, loading, error } = useFetch(() => api.worldSources(item), `world-sources-${item}-${saveReadAt}`);
  const options = (data ?? []).filter((s) => !dropsOnly || s.kind === "enemy");
  const selected = options.find((s) => s.key === value);
  const allowEnemies = dropsOnly || fight;
  const unavailable = !!value && !loading && (!selected?.available || (selected.kind === "enemy" && !allowEnemies));
  return (
    <div className="next-source-row">
      <span>{name}</span>
      <Select data-help="next.source" aria-label={`Source of ${name}`} value={value ?? ""}
        disabled={loading || (!options.length && !value)} onChange={(v) => onChange(String(v))}>
        <option value="">{loading ? "Looking up sources…" : options.length || value ? "Automatic" : "No known source"}</option>
        {value && !selected && <option value={value} disabled>Source unavailable</option>}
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
      {selected?.available && (selected.kind === "farm" || selected.kind === "ranch") && (
        <span className="planner-hint" data-help="next.passive">
          {selected.kind === "farm" ? "Uses planted crops and the selected seeds. Check the timeline for manual work."
            : "Uses the herd, feed and automatic replacements on this save."}
        </span>
      )}
    </div>
  );
}

export function SourceChoices({ choices, onChange, target, laterItems = [], drop, fight, saveReadAt }: {
  choices: Choices; onChange: (choices: Choices) => void;
  target?: string; laterItems?: string[]; drop?: string; fight: boolean; saveReadAt?: string;
}) {
  const [open, setOpen] = useState(false);
  const [extra, setExtra] = useState<string>();
  const picked = Object.keys(choices);
  const ids = [...new Set([target, ...laterItems, drop, ...picked, extra].filter((x): x is string => !!x))];
  const choose = (id: string, key: string) => {
    const next = { ...choices };
    if (key) next[id] = key;
    else delete next[id];
    if (extra === id) setExtra(undefined);
    onChange(next);
  };
  return (
    <details className="next-source-choices" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary data-help="next.sources">Item sources · {picked.length ? `${picked.length} chosen` : "automatic"}</summary>
      {open && <div className="next-source-body">
        <p className="planner-hint">Bank stock and incidental drops still count. Choose “Get outside the plan” to list the shortfall separately.</p>
        {ids.map((id) => <SourceRow key={id} item={id} value={choices[id]} onChange={(v) => choose(id, v)}
          dropsOnly={id === drop} fight={fight} canClear={!!choices[id] || (id !== drop && id !== target && !laterItems.includes(id))} saveReadAt={saveReadAt} />)}
        <div className="next-ask-row">
          <label data-help="next.addSource">Choose another item{" "}
            <ItemPicker key={extra} label="Choose an item source" autoFocus={false} onChange={setExtra} />
          </label>
          <button type="button" data-help="next.clearSources" className="btn btn--ghost btn--small" disabled={!picked.length}
            onClick={() => { onChange({}); setExtra(undefined); }}>Reset sources</button>
        </div>
      </div>}
    </details>
  );
}

export function AppliedSources({ sources }: { sources: WorldPlanResult["sources"] }) {
  const { lookup } = useGameData();
  if (!sources) return null;
  return (
    <div className="planner-hint next-applied-lists" data-help="next.sources">
      {Object.entries(sources).map(([id, choice]) => (
        <div key={id}>Source of {choice.itemName ?? lookup(id, "Item")?.name ?? id} · {choice.name}</div>
      ))}
    </div>
  );
}

export function PassiveReport({ lines, shared, duration, following }: {
  lines?: WorldPassive[]; shared: number; duration: (hours?: number) => string; following?: boolean;
}) {
  if (!lines?.length) return null;
  return (
    <div className="next-passive" data-help="next.passive">
      {lines.map((p) => (
        <details key={`${p.goalNumber ?? 0}-${p.skill}`} className="next-loot">
          <summary>
            {p.goalNumber != null && `${orderLabel(p.goalNumber, shared)} · `}
            <strong>{p.skill === "farming" ? "Saved plots" : "Saved pastures"}</strong>
            {following && " · remaining"}
            {p.firstHours != null && ` · first yield ${p.firstHours === 0 ? "now" : "at " + duration(p.firstHours)}`}
            {p.waitHours > 0 ? ` · ${duration(p.waitHours)} waiting` : " · no extra wait"}
            {p.manual > 0 && ` · ${p.manual} manual ${p.manual === 1 ? "step" : "steps"}`}
          </summary>
          {!!p.supplies.length && <div><strong>Uses</strong> <Quantities list={p.supplies} /></div>}
          {!!p.products.length && <div><strong>Expected output</strong> <Quantities list={p.products} /></div>}
          <div className="planner-hint">
            {p.batches > 0 && `${p.batches} ${p.batches === 1 ? "batch" : "batches"} for the selected items. `}
            {p.skill === "ranching" ? "Totals include other products and upkeep for all occupied pastures." :
              "Manual steps assume you plant and harvest at the times shown."}
          </div>
        </details>
      ))}
    </div>
  );
}

/** Show the total for the displayed route, including the split by goal.
 * The live card has only the current goal's remaining list. */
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
