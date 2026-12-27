import { useState } from "react";
import { api } from "../api/client";
import { HuntingOptions } from "../components/HuntingOptions";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { huntingSummary } from "../data/worldPlans";

export function HuntingInputs({ value, onChange, next, free, saveReadAt }: {
  value?: Record<string, string>;
  onChange: (v?: Record<string, string>) => void;
  next?: boolean;
  free: boolean;
  saveReadAt?: string;
}) {
  const [open, setOpen] = useState(false);
  const { lookup } = useGameData();
  const table = useFetch(open ? () => api.calc("hunting", {}) : null, open ? `hunt-options-${saveReadAt}` : "closed");
  const compare = value?.compareTraps === "on";
  function toggle(key: "compareTraps" | "stockForLuck", checked: boolean) {
    const setup = { ...value };
    if (checked) setup[key] = "on";
    else delete setup[key];
    onChange(Object.keys(setup).length ? setup : undefined);
  }
  const options = table.value?.options
    .filter(o => o.key === "trapless" || o.key === "bait" || o.key.startsWith("trap:"))
    .map(o => o.toggle ? o : { ...o, noneLabel: compare ? "Compare" : "Automatic" });
  return <details className="next-loadout next-hunting" onToggle={(e) => setOpen(e.currentTarget.open)}>
    <summary data-help="next.hunting">
      {next ? "Hunting setup for next goal" : "Hunting setup"}
      {value && " · " + huntingSummary(value, id => lookup(id, "Item")?.name ?? id)}
    </summary>
    {open && <>
      <p className="planner-hint">Applies to this goal and its supplies. Counts show the whole bank. {compare
        ? "Compare includes the time to get missing traps. Pick a specific trap to keep using it."
        : "Automatic uses the best available trap after reserves, or plans for a basic trap if none are available."}</p>
      <label className="toggle" data-help="next.compareTraps">
        <input type="checkbox" checked={compare} onChange={e => toggle("compareTraps", e.target.checked)} />
        Compare traps and resupply time
      </label>
      <label className="toggle" data-help="next.stockForLuck">
        <input type="checkbox" checked={value?.stockForLuck === "on"} disabled={free}
          onChange={e => toggle("stockForLuck", e.target.checked)} />
        Plan traps and bait at the selected luck level
      </label>
      {value?.stockForLuck === "on" && <p className="planner-hint">{free
        ? "Supplies are free. Extra traps and bait are skipped."
        : "Includes time to get extra supplies for misses. The plan spends the average amount and keeps the rest."}</p>}
      {table.loading && <span className="planner-hint">Loading traps…</span>}
      {table.error && <p className="next-out">{table.error}</p>}
      <div data-help="next.hunting">
        {options && <HuntingOptions options={options} value={value} onChange={onChange} />}
        <button type="button" className="btn btn--ghost btn--small" disabled={!value} onClick={() => onChange(undefined)}
          data-help="next.resetHunting">Reset Hunting setup</button>
      </div>
    </>}
  </details>;
}
