// SPDX-License-Identifier: MIT
import { useRef, useState } from "react";
import { useGameData } from "../data/GameDataContext";
import type { CalcSkill, LuckLevel } from "../api/types";
import { planTabs, saveActivePlan, setPlanName, usePlan, type Draft } from "../data/planStore";
import type { SavedPlan } from "../data/worldPlans";
import { Popover } from "./PlannerTabs";
import { planHours, tabName } from "./plannerLogic";

export function PlanSwitcher({ name, plans, live, skills, luck, saveId, canSave, dirty, activate, create, manage, returnToList }: {
  live?: SavedPlan | Draft; skills: CalcSkill[];
  name: string; plans: SavedPlan[]; luck: LuckLevel; saveId?: string; canSave: boolean; dirty: boolean;
  activate: (entry: SavedPlan | Draft) => void; create: () => void; manage: () => void; returnToList: () => void;
}) {
  const plan = usePlan();
  const saveButton = useRef<HTMLButtonElement>(null);
  const [rename, setRename] = useState<string>();
  const [error, setError] = useState("");
  const { lookup } = useGameData();
  const [filter, setFilter] = useState("");
  const current = plans.find(p => p.name === name);
  const query = filter.trim().toLowerCase();
  const search = plans.length + plan.drafts.length > 6;
  function item(entry: SavedPlan | Draft, choose: (action: () => void) => void) {
    const title = entry.name ?? "Draft";
    const tabs = "editor" in entry && entry.editor ? planTabs(entry.editor.goals, entry.editor.meta) : [];
    const result = "result" in entry ? entry.result : undefined;
    const goals = tabs.map(t => tabName(t, skills, lookup));
    const subtitle = goals.length ? goals.join(" → ") : result?.production?.name ?? result?.skillName ?? "Standalone";
    if (search && query && !(title + " " + subtitle).toLowerCase().includes(query)) return null;
    const active = entry === current && !dirty;
    return <button key={"at" in entry ? entry.at : title} type="button" className="planner-pop-item" data-help="planner.openPlan"
      aria-current={active ? "true" : undefined} onClick={() => choose(() => activate(entry))}>
      <span className="plan-switch-caption"><span>{title}</span><small>{subtitle}</small></span>
      <small>{entry === live ? "Following" : active ? "Current" : result?.bestHours != null && result.mode !== "advance"
        ? planHours(result.bestHours) : tabs.length ? goalCount(tabs.length) : "Standalone"}</small>
    </button>;
  }

  function finishName() {
    const next = rename?.trim() || name;
    setRename(undefined);
    if (next !== name && plans.some(p => p.name === next)) {
      setError("That name is already saved. Pick another name.");
      return;
    }
    return next;
  }

  function commitName() {
    const next = finishName();
    if (next && next !== name) setPlanName(next);
  }

  function save() {
    const next = finishName();
    if (next) setError(saveActivePlan(next, luck, saveId) ? "" : "Couldn’t save. Check local storage space.");
  }

  return <>
    <div className="plan-identity">
      {rename !== undefined ? <input autoFocus className="input plan-name-field" aria-label="Plan name" data-help="planner.planName"
        value={rename} onChange={e => setRename(e.target.value)} onFocus={e => e.currentTarget.select()}
        onKeyDown={e => {
          if (e.key === "Escape") setRename(undefined);
          if (e.key === "Enter") e.currentTarget.blur();
        }}
        onBlur={event => {
          // Keep the field in place until the adjacent Save button receives its click.
          if (event.relatedTarget !== saveButton.current) commitName();
        }} /> : <Popover align="left" className="btn plan-switch" buttonId="plan-switcher"
          label={<><strong>{name}</strong><span aria-hidden="true">▾</span></>}
          title={"Switch plan · " + name} data-help="planner.switchPlan" panelClass="plan-switch-list">
          {close => {
            const choose = (action: () => void) => {
              close();
              setFilter("");
              action();
              requestAnimationFrame(() => document.getElementById("plan-switcher")?.focus());
            };
            const drafts = plan.drafts.map(d => item(d, choose)).filter(Boolean);
            const saved = plans.slice().reverse().map(p => item(p, choose)).filter(Boolean);
            return <>
              <div className="planner-card-head"><strong>Switch plan</strong>
                <button type="button" className="planner-link" data-help="planner.plans" onClick={() => choose(manage)}>Manage plans</button>
              </div>
              {search && <input className="input" autoFocus aria-label="Filter plans" placeholder="Find a plan…" data-help="planner.filterPlans"
                value={filter} onChange={e => setFilter(e.target.value)} />}
              {plan.special && <button className="planner-pop-item" type="button" data-help="planner.openPlan"
                onClick={() => choose(returnToList)}>Back to {plan.listName ?? "my goal list"}</button>}
              {drafts.length > 0 && <span className="planner-pop-hint">Unsaved drafts</span>}
              {drafts}
              {saved.length > 0 && <span className="planner-pop-hint">Saved plans</span>}
              {saved}
              {!drafts.length && !saved.length && <span className="planner-pop-hint">
                {query ? "No matching plans." : "Save your first plan or start another to switch between them here."}
              </span>}
            </>;
          }}
        </Popover>}
      {rename === undefined && <button type="button" className="btn btn--ghost plan-name-edit" data-help="planner.planName"
        aria-label="Edit plan name" title="Edit plan name" onClick={() => { setError(""); setRename(name); }}>
        <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path d="M4 16 17 3l4 4L8 20l-5 1zM14 6l4 4" />
        </svg>
      </button>}
    </div>
    <button ref={saveButton} type="button" className="btn" data-help="next.save" disabled={!canSave}
      onBlur={() => { if (rename !== undefined) commitName(); }} onClick={save}>Save plan</button>
    <button type="button" className="btn btn--ghost" data-help="planner.newPlan" onClick={create}>+ New plan</button>
    {error ? <span role="alert" className="planner-error">{error}</span>
      : canSave && <span role="status" className="planner-hint">{dirty ? "Unsaved" : "Saved"}</span>}
  </>;
}

function goalCount(n: number) {
  return n + (n === 1 ? " goal" : " goals");
}
