import { useState } from "react";
import { api } from "../api/client";
import type { WorldPlanResult } from "../api/types";
import { ItemPicker } from "../components/PlannerItemPicker";
import { Select } from "../components/Select";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";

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
        <p className="planner-hint">Choose how to get an item when the plan needs more. Bank stock and incidental drops still count.</p>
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
