// SPDX-License-Identifier: MIT
import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { diagnostics } from "../api/client";
import { captureStablePlan, usePlan as useStablePlan } from "../classic/planStore";
import type { DiagnosticPlanner, DiagnosticReview, DiagnosticRunList } from "../api/types";
import { capturePlan } from "../data/planDocument";
import { usePlan } from "../data/planStore";
import { useLuck, useNamedPlans } from "../data/worldPlans";

const OpenDiagnostics = createContext<(() => void) | null>(null);

export function DiagnosticProvider({ enabled, planner, children }: { enabled: boolean; planner: DiagnosticPlanner; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  return (
    <OpenDiagnostics.Provider value={enabled ? () => setOpen(true) : null}>
      {children}
      {open && <DiagnosticDialog initialPlanner={planner} close={() => setOpen(false)} />}
    </OpenDiagnostics.Provider>
  );
}

export function DiagnosticButton({ close }: { close?: () => void }) {
  const open = useContext(OpenDiagnostics);
  return open && (
    <button type="button" className={close ? "planner-pop-item" : "btn btn--small diagnostic-open"}
      data-help="diagnostics.open" onClick={() => { close?.(); open(); }}>Report a bug…</button>
  );
}

const labels: Record<string, string> = {
  "report.md": "GitHub summary", "environment.json": "System & versions", "performance.json": "Timing & memory",
  "request.json": "Calculation inputs", "result.json": "Planner result", "errors.log": "Planner error",
  "plans.json": "Selected plans", "save.bin": "Full character save",
};

function Inspector({ review, name }: { review: DiagnosticReview; name: string }) {
  const [view, setView] = useState("summary");
  const [page, setPage] = useState(0);
  const save = name === "save.bin";
  const text = save && view === "summary" ? review.savePreview! : save && view === "components" ? review.components! : review.files[name];
  const size = 32000;
  const pages = Math.ceil(text.length / size);
  return (
    <section className="diagnostic-file">
      <div className="diagnostic-row">
        <strong>{name}</strong>
        {save && <select aria-label="Save view" data-help="diagnostics.view" value={view}
          onChange={e => { setView(e.target.value); setPage(0); }}>
          <option value="summary">Character &amp; progress</option>
          <option value="components">All components · Base64</option>
          <option value="raw">Original file · Base64</option>
        </select>}
      </div>
      {save && <small>The readable view covers known fields. The full file includes identifiers and additional game data.</small>}
      <pre tabIndex={0} key={view + page}>{text.slice(page * size, (page + 1) * size)}</pre>
      {pages > 1 && <div className="diagnostic-row">
        <button className="btn btn--small" data-help="diagnostics.page" disabled={!page} onClick={() => setPage(page - 1)}>Previous</button>
        <span>Page {page + 1} of {pages}</span>
        <button className="btn btn--small" data-help="diagnostics.page" disabled={page + 1 >= pages} onClick={() => setPage(page + 1)}>Next</button>
      </div>}
    </section>
  );
}

function DiagnosticDialog({ initialPlanner, close }: { initialPlanner: DiagnosticPlanner; close: () => void }) {
  const [planner, setPlanner] = useState(initialPlanner);
  const stable = useStablePlan();
  const isStable = planner === "stable";
  const label = isStable ? "Planner (Stable)" : "Planner v2 (Beta)";
  const dialog = useRef<HTMLDialogElement>(null);
  const plan = usePlan();
  const goalCount = (isStable ? stable : plan).goals.length;
  const named = useNamedPlans();
  const [luck] = useLuck();
  const [options, setOptions] = useState<DiagnosticRunList>();
  const [runId, setRunId] = useState("");
  const [save, setSave] = useState(false);
  const [draft, setDraft] = useState(false);
  const [selected, setSelected] = useState<string[]>([]);
  const [review, setReview] = useState<DiagnosticReview>();
  const [included, setIncluded] = useState<string[]>([]);
  const [active, setActive] = useState("report.md");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");

  useEffect(() => {
    const element = dialog.current!;
    element.showModal();
    let live = true;
    diagnostics.runs().then(list => {
      if (live) { setOptions(list); setRunId(list.runs.find(r => r.planner === initialPlanner)?.id ?? ""); }
    }).catch(e => { if (live) setError(e.message); });
    return () => { live = false; element.close(); };
  }, [initialPlanner]);

  function choosePlanner(next: DiagnosticPlanner) {
    setPlanner(next);
    setRunId(options?.runs.find(r => r.planner === next)?.id ?? "");
    setSave(false);
    setDraft(false);
    setSelected([]);
    setError("");
  }

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setError("");
    setMessage("");
    try { await work(); }
    catch (e) { setError(e instanceof Error ? e.message : "Could not prepare report."); }
    finally { setBusy(false); }
  }

  async function prepare() {
    const snapshot = await diagnostics.review(planner, runId, save);
    const plans = isStable ? [] : named.filter(p => selected.includes(p.name)).map(({ name, editor, request }) => ({ name, editor, request }));
    if (draft || plans.length) snapshot.files["plans.json"] = JSON.stringify({
      planner, current: draft ? (isStable ? captureStablePlan(stable) : capturePlan(plan, luck)) : undefined,
      saved: isStable ? undefined : plans,
    }, null, 2);
    setActive("report.md");
    setReview(snapshot);
    setIncluded(Object.keys(snapshot.files));
  }

  async function exportZip() {
    if (!review) return;
    const files = Object.fromEntries(included.map(name => [name, review.files[name]]));
    const result = await diagnostics.export(planner, files);
    if (result) setMessage(result + " Attach it manually if you want to share it.");
  }

  return (
    <dialog ref={dialog} className="diagnostic" aria-labelledby="diagnostic-title" onCancel={e => { e.preventDefault(); if (!busy) close(); }}>
      <header className="diagnostic-row">
        <div>
          <h2 id="diagnostic-title">{review ? `Review diagnostic files · ${label}` : "Report a bug"}</h2>
          <span>Everything stays on this device until you share the encrypted ZIP yourself.</span>
        </div>
        <button className="btn btn--small" data-help="diagnostics.close" disabled={busy} onClick={close}>Close</button>
      </header>
      {!review ? <div className="diagnostic-choose">
        {!options ? !error && "Loading recent calculations…" : <>
          <label data-help="diagnostics.planner"><strong>Planner</strong>
            <select value={planner} disabled={busy} onChange={e => choosePlanner(e.target.value as DiagnosticPlanner)}>
              <option value="stable">Planner (Stable)</option>
              <option value="beta">Planner v2 (Beta)</option>
            </select>
          </label>
          <label data-help="diagnostics.run"><strong>Calculation</strong>
            <select value={runId} disabled={busy} onChange={e => { setRunId(e.target.value); setSave(false); }}>
              {options.runs.filter(t => t.planner === planner).map(t => <option key={t.id} value={t.id}>
                {new Date(t.startedUtc).toLocaleString()} · {t.preview ? "Preview" : "Plan"} · {t.subject} · {t.state} · {(t.elapsedMs / 1000).toFixed(2)} s
              </option>)}
              <option value="">No calculation · current session</option>
            </select>
          </label>
          <p>{runId ? "Includes inputs, timing and any result or error available when you open the review. Results can reveal inventory and progress."
            : `Includes the app and game versions, system details and a GitHub summary. Run ${label} to capture calculation timings.`}</p>
          <strong>Optional attachments</strong>
          <label data-help="diagnostics.save">
            <input type="checkbox" checked={save} disabled={busy || !options.hasSave} onChange={e => setSave(e.target.checked)} />
            {runId ? "Full save used for this calculation" : "Full current save"}
          </label>
          <p className="diagnostic-warning">The maintainer can read your character name, ID, bank and all other saved data. Include this only if you want to share the entire save.</p>
          {goalCount > 0 && <label data-help="diagnostics.plan">
            <input type="checkbox" checked={draft} disabled={busy} onChange={e => setDraft(e.target.checked)} />Current {label} draft · {goalCount} {goalCount === 1 ? "goal" : "goals"}
          </label>}
          {!isStable && named.map(p => <label key={p.name} data-help="diagnostics.plan">
            <input type="checkbox" disabled={busy} checked={selected.includes(p.name)}
              onChange={e => setSelected(e.target.checked ? [...selected, p.name] : selected.filter(n => n !== p.name))} />
            Saved v2 plan · {p.name}
          </label>)}
        </>}
      </div> : <>
        <p>Click a file to inspect it. Uncheck anything you want to leave out. Only checked files will be encrypted for the maintainer.</p>
        <div className="diagnostic-review">
          <div className="diagnostic-list">
            {Object.keys(review.files).map(name => (
              <div key={name} className={active === name ? "selected" : ""}>
                <input type="checkbox" data-help="diagnostics.include" aria-label={"Include " + name}
                  checked={included.includes(name)} onChange={e => {
                    setMessage("");
                    setIncluded(e.target.checked ? [...included, name] : included.filter(n => n !== name));
                  }} />
                <button data-help="diagnostics.inspect" aria-pressed={active === name} onClick={() => setActive(name)}>
                  {labels[name]}<small>{name}</small>
                </button>
              </div>
            ))}
          </div>
          <Inspector key={active} review={review} name={active} />
        </div>
      </>}
      {message && <div role="status">{message}</div>}
      {error && <div role="alert">{error}</div>}
      <footer className="diagnostic-row">
        {review ? <>
          <button className="btn" data-help="diagnostics.back" disabled={busy}
            onClick={() => { setReview(undefined); setError(""); setMessage(""); }}>Back</button>
          <button className="btn" data-help="diagnostics.copy" disabled={busy} onClick={() => act(async () => {
            await navigator.clipboard.writeText(review.files["report.md"]);
            setMessage("Copied only the GitHub summary. Add your reproduction steps before posting.");
          })}>Copy GitHub summary</button>
          <button className="btn btn--primary" data-help="diagnostics.export" disabled={busy || !included.length}
            onClick={() => act(exportZip)}>Export encrypted ZIP ({included.length})</button>
        </> : <button className="btn btn--primary" data-help="diagnostics.review" disabled={busy || !options}
          onClick={() => act(prepare)}>{busy ? "Preparing…" : "Review files"}</button>}
      </footer>
    </dialog>
  );
}
