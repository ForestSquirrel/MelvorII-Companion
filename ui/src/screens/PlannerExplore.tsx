import { useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { WorldPlanRequest, WorldPlanResult } from "../api/types";
import { Select } from "../components/Select";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useFetch } from "../data/useFetch";
import { LUCK_LEVELS } from "../data/worldPlans";
import type { RouteTools } from "./PlannerMaterials";
import { count, planHours } from "./plannerLogic";
import { forecastAt, previewDelta, withoutSupplyCombat } from "./plannerForecast";
import { activity, shoppingOf, plannerRoute, type PlannerRoute } from "./plannerRoute";

function delta(n: number) {
  return Math.abs(n) < 1e-8 ? "0" : (n < 0 ? "−" : "+") + count(Math.abs(n));
}

export function FutureBank({ route, openPart }: { route: PlannerRoute; openPart: RouteTools["openPart"] }) {
  const { parts, result } = route;
  const [through, setThrough] = useState(parts.length);
  const [item, setItem] = useState("");
  const [filter, setFilter] = useState("");
  const stage = Math.min(through, parts.length);
  const forecast = useMemo(() => forecastAt(parts, stage), [parts, stage]);
  const shown = forecast.items.filter(m => m.item.name.toLowerCase().includes(filter.trim().toLowerCase()));
  const selected = shown.find(m => m.item.id === item) ?? shown[0];
  const label = stage === 0 ? "Start" : "After " + parts[stage - 1].title;
  return <div className="wm-stack">
    <section className="planner-card" data-help="planner.future">
      <div className="planner-card-head"><h3>Future bank</h3><span className="planner-hint">Original simulation · {new Date(result.snapshotTime).toLocaleString()}</span></div>
      <div className="journey-scrub">
        <button type="button" className="btn btn--small" aria-label="Previous checkpoint" data-help="planner.checkpoint"
          disabled={!stage} onClick={() => setThrough(stage - 1)}>←</button>
        <input type="range" min={0} max={parts.length} value={stage} aria-label="Forecast checkpoint" aria-valuetext={label}
          data-help="planner.checkpoint" onChange={e => setThrough(e.target.valueAsNumber)} />
        <button type="button" className="btn btn--small" aria-label="Next checkpoint" data-help="planner.checkpoint"
          disabled={stage === parts.length} onClick={() => setThrough(stage + 1)}>→</button>
      </div>
      <div aria-live="polite" className="planner-card-head"><b>{stage} / {parts.length} · {label}</b>
        <span>{forecast.incomplete ? "Incomplete ledger" : planHours(forecast.hours) + " elapsed"}</span></div>
      <div className="planner-hint">One possible outcome at each goal and shared batch. Balances exclude protected stock and include returned stock.</div>
      {forecast.incomplete && <p className="next-out">Some steps have no ledger. Only recorded changes are shown.</p>}
      <div className="journey-gains">{forecast.skills.map(x => <span key={x.skill.id}><ObjectRefChip objectRef={x.skill} />
        {x.fromLevel} → {x.toLevel} · +{count(x.xpGained)} XP</span>)}</div>
    </section>
    {forecast.items.length > 0 ? <div className="journey-layout">
      <section className="planner-card">
        <div className="planner-card-head"><h3>Spendable stock</h3>
          <input type="search" className="input wm-search" data-help="planner.bankSearch" placeholder="Find an item" aria-label="Filter forecast"
            value={filter} onChange={e => setFilter(e.target.value)} /></div>
        <div className="wm-table-scroll"><table className="planner-table wm-materials"><thead><tr>
          <th>Item</th><th className="num">Start</th><th className="num">Change</th><th className="num">Balance</th>
        </tr></thead><tbody>{shown.map(m => <tr key={m.item.id} className={selected === m ? "wm-picked" : ""}>
          <td><button className="planner-link" type="button" data-help="planner.trail" aria-pressed={selected === m}
            onClick={() => setItem(m.item.id)}>{m.item.name}</button></td>
          <td className="num">{count(m.start)}</td><td className="num">{delta(m.end - m.start)}</td>
          <td className="num">{count(m.end)}</td></tr>)}</tbody></table></div>
        {!shown.length && <span className="planner-hint">No matching items</span>}
      </section>
      {selected && <section className="planner-card" data-help="planner.trail">
        <ObjectRefChip objectRef={selected.item} />
        <div className="planner-hint">Changes along the whole route</div>
        <ol className="journey-flow">{selected.trail.map(({ part, change, used, made, outside }) =>
          <li key={part.index} className={part.index < stage ? "is-past" : ""}>
            <button type="button" className="planner-link" data-help="planner.checkpoint" aria-pressed={part.index + 1 === stage}
              onClick={() => setThrough(part.index + 1)}>{part.index + 1} · {part.title}</button>
            <b>{delta(change)}</b>
            <small>{[used && count(used) + " used", made && count(made) + " made or found", outside && count(outside) + " from shopping"]
              .filter(Boolean).join(" · ")}</small>
          </li>)}</ol>
        {stage > 0 && <button className="btn btn--small" type="button" data-help="planner.link" onClick={() => openPart(parts[stage - 1])}>Inspect checkpoint →</button>}
      </section>}
    </div> : <p className="planner-hint">No material changes recorded in this example.</p>}
  </div>;
}

function ComparisonRoute({ result, request, title }: { result: WorldPlanResult; request: WorldPlanRequest; title: string }) {
  const route = plannerRoute(request, result, []);
  const shopping = shoppingOf(route.parts);
  const rows = result.stretches.filter(s => s.kind === "run" || s.kind === "detour");
  return <div>
    <div className="planner-hint">{title}</div>
    <h3>{result.reached ? planHours(result.bestHours) + (result.mode === "advance" ? " saved" : " to finish") : "Blocked"}</h3>
    <p>{result.outOfReach ?? result.next?.what}</p>
    {rows.slice(0, 3).map((s, i) => <div className="journey-step" key={i}><span>{activity(s)}</span>
      <span>{planHours(s.to - s.from)}</span></div>)}
    {rows.length > 3 && <small>+{rows.length - 3} more activities</small>}
    {shopping.length > 0 && <details><summary data-help="planner.compareSupplies">Shopping · {shopping.length}</summary>
      {shopping.map(m => <div key={m.item.id}>{count(m.quantity)} × {m.item.name}</div>)}</details>}
  </div>;
}

type Compared = { base: WorldPlanResult; alt: WorldPlanResult; request: WorldPlanRequest };

export function WhatIf({ route, apply }: { route: PlannerRoute; apply: (request: WorldPlanRequest) => void }) {
  const { request } = route;
  const [draft, setDraft] = useState(request);
  const [running, setRunning] = useState("");
  const [error, setError] = useState("");
  const [pair, setPair] = useState<Compared>();
  const current = useRef<AbortController | null>(null);
  useEffect(() => () => current.current?.abort(), []);
  const compare = async () => {
    current.current?.abort();
    const controller = new AbortController();
    const { signal } = controller;
    current.current = controller;
    setError(""); setPair(undefined);
    async function run(req: WorldPlanRequest, baseline?: string) {
      setRunning(baseline ? "Trying your changes…" : "Checking the original settings…");
      let job = await api.worldPreview(req, baseline);
      const cancel = () => { if (!job.finished) void api.worldPreviewCancel(job.jobId).catch(() => undefined); };
      if (signal.aborted) { cancel(); signal.throwIfAborted(); }
      signal.addEventListener("abort", cancel, { once: true });
      while (!job.finished) {
        await new Promise(resolve => setTimeout(resolve, 300));
        signal.throwIfAborted();
        job = await api.worldPreviewStatus(job.jobId);
      }
      signal.throwIfAborted();
      if (!job.result || job.error) throw new Error(job.error || "No forecast returned.");
      return { result: job.result, id: job.jobId };
    }
    try {
      const base = await run(request);
      const alt = await run(draft, base.id);
      if (!signal.aborted) setPair({ base: base.result, alt: alt.result, request: draft });
    } catch (e) {
      if (!signal.aborted) setError(e instanceof Error ? e.message : "Comparison failed.");
    } finally {
      if (!signal.aborted) setRunning("");
    }
  };
  const change = pair && previewDelta(pair.base, pair.alt);
  const update = (patch: Partial<WorldPlanRequest>) => { setPair(undefined); setError(""); setDraft({ ...draft, ...patch }); };
  const stock = useMemo(() => forecastAt(route.parts, 0).items.filter(m => m.item.type === "Item"), [route.parts]);
  const items = stock.filter(m => m.start > 0 || draft.keep?.[m.item.id]);
  const supplies = stock.filter(m => m.trail.some(line => line.used > 0));
  const [reserve, setReserve] = useState("");
  const [ingredient, setIngredient] = useState("");
  const [labels, setLabels] = useState<Record<string, string>>({});
  const sources = useFetch(ingredient ? () => api.worldSources(ingredient) : null, "preview-" + ingredient);
  const choices = !sources.loading && !sources.error ? sources.value ?? [] : [];
  return <section className="planner-card" data-help="planner.compare">
    <div className="planner-card-head"><h3>What if?</h3><span className="planner-hint">Preview only · Following is unchanged</span></div>
    <p className="planner-hint">Run the full goals twice from the same current save. Action and kill counts start from zero in both examples.</p>
    <fieldset className="journey-options" disabled={!!running}>
      <label data-help="next.luck">Luck <Select value={draft.luck ?? "Practical"} onChange={v => update({ luck: v as WorldPlanRequest["luck"] })}>
        {LUCK_LEVELS.map(l => <option key={l.value} value={l.value}>{l.label}</option>)}</Select></label>
      <label data-help="planner.compareInputs"><input type="checkbox" checked={!!draft.freeInputs}
        onChange={e => update({ freeInputs: e.target.checked })} /> Unlimited inputs</label>
      <label data-help="planner.combatSources"><input type="checkbox" checked={!!draft.combatSuppliers}
        onChange={e => update(e.target.checked ? { combatSuppliers: true, bestLoadout: request.bestLoadout, alwaysBestLoadout: request.alwaysBestLoadout }
          : withoutSupplyCombat(draft))} /> Fight for supplies</label>
      <label data-help="planner.compareSupplies"><input type="checkbox" checked={draft.fightSupplies !== false}
        onChange={e => update({ fightSupplies: e.target.checked })} /> Gather fight supplies</label>
      {(request.sequence?.length ?? 0) > 1 && <label data-help="planner.sharedPrep"><input type="checkbox" checked={!!draft.mergeShared}
        onChange={e => update({ mergeShared: e.target.checked })} /> Group shared supplies</label>}
      {draft.combatSuppliers && <label data-help="planner.bestLoot"><input type="checkbox" checked={!!draft.alwaysBestLoadout}
        onChange={e => update({ alwaysBestLoadout: e.target.checked })} /> Search owned gear for loot</label>}
      {!!supplies.length && !draft.freeInputs && <label data-help="planner.previewSource">Source
        <Select value={ingredient} onChange={setIngredient} aria-label="Ingredient to change">
          <option value="">Choose an ingredient</option>
          {supplies.map(m => <option key={m.item.id} value={m.item.id}>{m.item.name}</option>)}
        </Select>
        {ingredient && <Select value={draft.sources?.[ingredient] ?? ""} aria-label="Alternative ingredient source"
          disabled={sources.loading || !!sources.error}
          onChange={key => {
            const selected = { ...draft.sources };
            if (key) selected[ingredient] = key;
            else delete selected[ingredient];
            setLabels({ ...labels, [ingredient]: choices.find(s => s.key === key)?.name ?? key });
            const farming = { ...draft.farming };
            if (key !== "farm:choose") delete farming[ingredient];
            update({ sources: selected, farming: Object.keys(farming).length ? farming : undefined });
          }}>
          <option value="">Automatic</option>
          {draft.sources?.[ingredient] === "farm:choose" && <option value="farm:choose">Chosen plots</option>}
          {choices.filter(s => s.kind !== "auto" && s.key !== "farm:choose").map(s =>
            <option key={s.key} value={s.key} disabled={!s.available}>{s.name}</option>)}
        </Select>}
        {ingredient && sources.error && <span className="planner-error">{sources.error}</span>}
      </label>}
      {!!items.length && <label data-help="planner.compareReserve">Keep
        <Select value={reserve} onChange={setReserve} aria-label="Stock to reserve">
          <option value="">Choose an item</option>{items.map(m => <option key={m.item.id} value={m.item.id}>{m.item.name}</option>)}
        </Select>
        {reserve && <input className="input" type="number" aria-label="Reserve quantity" min={0} max={2147483647}
          value={draft.keep?.[reserve] ?? 0} onChange={e => {
            const keep = { ...draft.keep };
            if (e.target.valueAsNumber >= 1) keep[reserve] = Math.min(2147483647, Math.floor(e.target.valueAsNumber));
            else delete keep[reserve];
            update({ keep });
          }} />}
      </label>}
    </fieldset>
    {stock.some(m => draft.keep?.[m.item.id] || draft.sources?.[m.item.id]) && <div className="journey-gains">
      {stock.map(({ item }) => {
        const keep = draft.keep?.[item.id];
        const source = draft.sources?.[item.id];
        const label = source && (labels[item.id] ?? route.result.sources?.[item.id]?.name ?? source);
        return (keep || source) ? <span key={item.id}>{item.name}{keep ? " · Keep " + count(keep) : ""}{label && " · " + label}</span> : null;
      })}
    </div>}
    <div className="planner-header-actions">
      {running ? <><span role="status">{running}</span><button type="button" className="btn" data-help="next.cancel"
        onClick={() => { current.current?.abort(); setRunning(""); }}>Cancel</button></> :
        <button type="button" className="btn btn--primary" data-help="planner.compare" onClick={() => void compare()}>Compare routes</button>}
    </div>
    {error && <p className="planner-error" role="alert">{error}</p>}
    {pair && <>
      <div className="planner-hint">Both routes start from {new Date(pair.base.snapshotTime).toLocaleString()}. Activities show one possible outcome.</div>
      <div className="journey-compare">
        <ComparisonRoute title="Original settings" request={request} result={pair.base} />
        <ComparisonRoute title="Your changes" request={pair.request} result={pair.alt} />
      </div>
      {change != null && <strong>{Math.abs(change) < 1 / 7200 ? "Same forecast" : planHours(Math.abs(change)) +
        (request.mode === "advance" ? change > 0 ? " more time saved" : " less time saved" : change > 0 ? " faster" : " slower")}</strong>}
      {pair.alt.reached && !pair.alt.combatStopped && <div className="wm-links">
        <button type="button" className="btn" data-help="planner.usePreview" onClick={() => apply(pair.request)}>Run as one-off plan</button>
        <span className="planner-hint">Starts fresh from the latest save and can replace Following.</span>
      </div>}
    </>}
  </section>;
}
