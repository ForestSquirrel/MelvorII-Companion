// SPDX-License-Identifier: MIT
import { PlannerDeleteDialog } from "./PlannerDeleteDialog";
import { DiagnosticButton } from "../shell/Diagnostics";
import type { QuickQuestion } from "./NextStepsScreen";
import { huntingSummary } from "../data/worldPlans";
import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { LoadoutOptions } from "../components/combat/LoadoutOptions";
import type { CalcSkill, PlanGoal } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import {
  clearPlan,
  moveTab,
  selectTab,
  setAlwaysBestLoadout,
  setFightSupplies,
  setGoalMeta,
  setMergeShared,
  setPlanLoadout,
  setRules,
  usePlan,
  type PlanTab,
} from "../data/planStore";
import { setPlannerLayout, usePlannerLayout, type PlannerView } from "../data/plannerLayout";
import { GOAL_KINDS, newGoal, planHours, tabName, type TabStats } from "./plannerLogic";
import { Select } from "../components/Select";

// ---- popover ------------------------------------------------------------------------------------------------------

/**
 * A button with a panel under it; a click outside or Escape closes it. `children` gets `close` for items that act.
 */
export function Popover({
  label,
  className = "btn",
  align = "right",
  "data-help": help,
  buttonId,
  title,
  panelClass,
  children,
}: {
  label: ReactNode;
  className?: string;
  align?: "left" | "right";
  "data-help"?: string;
  title?: string;
  buttonId?: string;
  panelClass?: string;
  children: (close: () => void) => ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLSpanElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = panel.current;
    if (!open || !el) return;
    const resize = () => {
      const rect = el.getBoundingClientRect();
      const scale = rect.height / el.offsetHeight || 1;
      el.style.maxHeight = Math.min(520, Math.max(80, (window.innerHeight - rect.top - 10) / scale)) + "px";
    };
    resize();
    window.addEventListener("resize", resize);
    return () => window.removeEventListener("resize", resize);
  }, [open]);
  useEffect(() => {
    if (!open) return;
    // Floating lists rendered elsewhere (an item picker's results) mark themselves data-popover-keep: still "inside".
    const down = (e: MouseEvent) =>
      ref.current && !ref.current.contains(e.target as Node) && !(e.target as Element).closest?.("[data-popover-keep]") && setOpen(false);
    const key = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        setOpen(false);
        ref.current?.querySelector("button")?.focus();
      }
    };
    document.addEventListener("mousedown", down);
    window.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("mousedown", down);
      window.removeEventListener("keydown", key);
    };
  }, [open]);
  return (
    <span className="planner-pop" ref={ref}>
      <button type="button" id={buttonId} className={className} data-help={help} title={title} aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {label}
      </button>
      {open ? (
        <div ref={panel} className={`planner-pop-panel planner-pop-panel--${align}${panelClass ? ` ${panelClass}` : ""}`} role="menu">
          {children(() => setOpen(false))}
        </div>
      ) : null}
    </span>
  );
}

// ---- plan options -------------------------------------------------------------------------------------------------

export function PlanSearchOptions({ onBest }: { onBest: () => void }) {
  const plan = usePlan();
  return <div className="plan-search-options">
    <label className="planner-pop-check" data-help="planner.alwaysBest" title="Search owned gear for each fight. This can add several minutes.">
      <input type="checkbox" checked={plan.alwaysBestLoadout}
        onChange={e => e.target.checked ? onBest() : setAlwaysBestLoadout(false)} />
      Always use best loadout
    </label>
    <label className="planner-pop-check" data-help="planner.upgrades" title="Compare gear, shop, Astrology and Guild upgrades. This can add several minutes.">
      <input type="checkbox" checked={!plan.rules.quickPlan} onChange={e => setRules({ quickPlan: !e.target.checked })} />
      Compare skilling upgrades
    </label>
  </div>;
}

export function PlanOptions({ onLists, onFarming, onHunting }: {
  onLists: () => void;
  onFarming: () => void;
  onHunting: () => void;
}) {
  const plan = usePlan();
  const { lookup } = useGameData();
  const [clearing, setClearing] = useState(false);
  return (<>
    {clearing && <PlannerDeleteDialog action="Clear all goals" cancel={() => setClearing(false)}
      confirm={() => { clearPlan(); setClearing(false); }}>
      Remove every goal from the open plan? Saved copies stay available.
    </PlannerDeleteDialog>}
    <Popover label="Plan options ▾" data-help="planner.options" panelClass="planner-options">
      {(close) => (
        <>
          <p className="planner-pop-hint">Defaults for every goal in the plan.</p>
          {plan.rules.freeInputs != null && <label className="planner-pop-check" data-help="next.free">
            <input type="checkbox" checked={plan.rules.freeInputs} onChange={e => setRules({ freeInputs: e.target.checked })} />
            Unlimited training supplies
          </label>}
          <label className="planner-pop-check" data-help="planner.protect">
            <input type="checkbox" checked={plan.rules.protectLocked} onChange={e => setRules({ protectLocked: e.target.checked })} />
            Protect locked bank items
          </label>
          <label className="planner-pop-check" data-help="planner.combatSources">
            <input type="checkbox" checked={plan.rules.combatSuppliers} onChange={e => setRules({ combatSuppliers: e.target.checked })} />
            Fight for missing materials
          </label>
          <label className="planner-pop-check" data-help="planner.fightSupplies" title="Food, ammo, runes and potions a fight uses: made or bought as steps">
            <input type="checkbox" checked={plan.fightSupplies} onChange={(e) => setFightSupplies(e.target.checked)} />
            Plan fight supplies
          </label>
          <label className="planner-pop-check" data-help="planner.mergeShared" title="Items several goals make: planned once, up front, for all of them">
            <input type="checkbox" checked={plan.mergeShared} onChange={(e) => setMergeShared(e.target.checked)} />
            Run shared steps first
          </label>
          <div className="planner-pop-sep" />
          <p className="planner-pop-hint" data-help="planner.loadout">Loadout searches (items you own)</p>
          <LoadoutOptions value={plan.loadout} onChange={setPlanLoadout} />
          <div className="planner-pop-sep" />
          <LayoutOptions />
          <div className="planner-pop-sep" />
          <button type="button" className="planner-pop-item" data-help="planner.lists" onClick={() => (close(), onLists())}>
            Item lists
            <span className="planner-hint">
              {plan.whitelist.length} free · {plan.blacklist.length} ignored
            </span>
          </button>
          <button type="button" className="planner-pop-item" data-help="next.hunting" onClick={() => (close(), onHunting())}>
            Hunting setup
            <span className="planner-hint">{plan.hunting ? huntingSummary(plan.hunting, id => lookup(id, "Item")?.name ?? id) : "Automatic"}</span>
          </button>
          <button type="button" className="planner-pop-item" data-help="planner.farming" onClick={() => (close(), onFarming())}>
            Farming &amp; ranching
          </button>
          <DiagnosticButton close={close} />
          {plan.goals.length ? (
            <button
              type="button"
              className="planner-pop-item planner-pop-item--bad"
              data-help="planner.clear"
              onClick={() => {
                close();
                setClearing(true);
              }}
            >
              Clear all goals
            </button>
          ) : null}
        </>
      )}
    </Popover>
  </>);
}

/** How the Planner looks (saved for you): default view, the tab it opens on, phases, compact rows. */
function LayoutOptions() {
  const l = usePlannerLayout();
  return (
    <div className="planner-layout-opts" data-help="planner.layout">
      <p className="planner-pop-hint">Layout</p>
      <label className="planner-pop-row">
        New goals open in
        <Select className="select" value={l.defaultView} onChange={(v) => setPlannerLayout({ defaultView: v as PlannerView })}>
          <option value="steps">Steps</option>
          <option value="tree">Tree</option>
          <option value="materials">Materials</option>
        </Select>
      </label>
      <label className="planner-pop-row">
        Open the Planner on
        <Select className="select" value={l.openOn} onChange={(v) => setPlannerLayout({ openOn: v === "overview" ? "overview" : "last" })}>
          <option value="last">the goal viewed last</option>
          <option value="overview">the Overview</option>
        </Select>
      </label>
      <label className="planner-pop-check">
        <input type="checkbox" checked={l.phases} onChange={(e) => setPlannerLayout({ phases: e.target.checked })} />
        Group steps in phases
      </label>
      <label className="planner-pop-check">
        <input type="checkbox" checked={l.compact} onChange={(e) => setPlannerLayout({ compact: e.target.checked })} />
        Compact rows
      </label>
      <label className="planner-pop-row" data-help="planner.dawnline">
        Dawnline
        <Select value={l.dawnline} aria-label="Dawnline" onChange={v =>
          setPlannerLayout({ dawnline: v === "plan" || v === "off" ? v : "topbar" })}>
          <option value="topbar">Behind the cat</option>
          <option value="plan">In the plan</option>
          <option value="off">Off</option>
        </Select>
      </label>
    </div>
  );
}

// ---- add a goal ---------------------------------------------------------------------------------------------------

const standalone: [QuickQuestion, string][] = [
  ["advance", "Make the most of my time"], ["skilltask", "Skilling Guild task"], ["task", "Combat Guild task"],
  ["pets", "Unlock a pet"], ["slayer", "Slayer assignments"],
];
const questionMode = {
  level: "goal", action: "actions", combat: "combat", kill: "kills", technique: "technique",
  item: "item", note: "note", sell: "sell", drops: "drops",
} as const;
type Ask = (mode: QuickQuestion, title: string, standalone: boolean) => void;

export function GoalChoices({ skills, ask, close, create }: {
  skills: CalcSkill[]; create: (goal: PlanGoal) => void; ask?: Ask; close?: () => void;
}) {
  const [preview, setPreview] = useState(false);
  const options = GOAL_KINDS.map(([kind, text]) => preview && kind === "guildrank" ? null : <button key={kind} type="button" className="planner-pop-item" aria-label={text}
    data-help={preview ? "planner.question" : "planner.add"} disabled={!skills.length && (kind === "action" || kind === "level" || kind === "guildrank")} onClick={() => {
      close?.();
      if (preview && ask && kind !== "guildrank") return ask(questionMode[kind], text, false);
      const goal = newGoal(kind, skills);
      create(goal);
    }}>{text}</button>);
  if (!ask) return options;
  return <div className="wm-stack">
    <div className="journey-nav goal-mode" role="group" aria-label="Goal mode">
      <button type="button" data-help="planner.add" aria-pressed={!preview} onClick={() => setPreview(false)}>Add to plan</button>
      <button type="button" data-help="planner.question" aria-pressed={preview} onClick={() => setPreview(true)}>One-off question</button>
    </div>
    <p className="planner-hint">{preview ? "Preview from your save. Your goals and live progress stay in place."
      : "Add a goal to your list or start a separate plan."}</p>
    <div className="journey-goals">
      <div><h3>Goals</h3>{options}</div>
      <div><h3 data-help="planner.standalone">Standalone goals</h3>{standalone.map(([mode, label]) =>
        <button key={mode} type="button" className="planner-pop-item" aria-label={label} data-help={preview ? "planner.question" : "planner.standalone"}
          onClick={() => { close?.(); ask(mode, label, !preview); }}>{label}</button>)}
        {!preview && <p className="planner-pop-hint">These run separately. Starting one switches Following and keeps your goal list.</p>}
      </div>
    </div>
  </div>;
}

export function AddGoalMenu({
  skills, ask, create,
  label = "+ Add goal ▾",
  className = "btn btn--primary",
  align = "right",
  "data-help": help,
}: {
  skills: CalcSkill[]; create: (goal: PlanGoal) => void; ask?: Ask;
  label?: ReactNode;
  className?: string;
  align?: "left" | "right";
  "data-help": string;
}) {
  return (
    <Popover label={label} className={className} align={align} data-help={help} panelClass={ask ? "journey-picker" : undefined}>
      {close => <GoalChoices skills={skills} create={create} ask={ask} close={close} />}
    </Popover>
  );
}

// ---- tab row ------------------------------------------------------------------------------------------------------

export function GoalDot({ color, size = 9 }: { color: string; size?: number }) {
  return <span className="planner-dot" style={{ background: color, width: size, height: size }} aria-hidden="true" />;
}

/** Overview, one tab per goal (drag to reorder), "+ Goal", and the goals marked done. */
export function GoalTabs({
  tabs,
  stats,
  skills,
}: {
  /** Every tab, in plan order (done ones included: they keep their place). */
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  skills: CalcSkill[];
}) {
  const { tab } = usePlan();
  const { lookup } = useGameData();
  const [drag, setDrag] = useState<number | undefined>();
  const [over, setOver] = useState<number | undefined>();
  const done = tabs.filter((t) => t.meta.done);
  const active = tabs.filter((t) => !t.meta.done);

  // Tabs that don't fit the strip go into "More ▾": widths are measured while a tab is shown and remembered.
  const strip = useRef<HTMLDivElement>(null);
  const widths = useRef(new Map<string, number>());
  const [room, setRoom] = useState(0);
  const [fit, setFit] = useState(active.length);
  useLayoutEffect(() => {
    const el = strip.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setRoom(el.clientWidth));
    ro.observe(el);
    setRoom(el.clientWidth);
    return () => ro.disconnect();
  }, []);
  useLayoutEffect(() => {
    const el = strip.current;
    if (!el) return;
    for (const b of el.querySelectorAll<HTMLElement>("[data-tab]")) widths.current.set(b.dataset.tab!, b.offsetWidth + 4);
    const w = (t: PlanTab) => widths.current.get(t.id) ?? 170;
    const list = tabs.filter((t) => !t.meta.done);
    const activeTab = list.find((t) => t.id === tab);
    let used = activeTab ? w(activeTab) : 0;
    let n = 0;
    for (const t of list) {
      if (t === activeTab) {
        n++;
        continue;
      }
      if (used + w(t) > room) break;
      used += w(t);
      n++;
    }
    if (n !== fit) setFit(n);
  }, [room, tab, tabs, stats, fit]);
  // The first tabs that fit; the open goal is always shown (in the last place, when it would be hidden).
  let shown = active.slice(0, fit);
  const open = active.find((t) => t.id === tab);
  if (open && !shown.includes(open)) shown = [...shown.slice(0, Math.max(0, fit - 1)), open];
  const hidden = active.filter((t) => !shown.includes(t));

  return (
    <nav className="planner-tabs" data-help="planner.tabs">
      <button
        type="button"
        className={`planner-tab planner-tab--overview${tab === "overview" ? " is-active" : ""}`}
        onClick={() => selectTab("overview")}
      >
        <span className="planner-tab-name">▦ Overview</span>
      </button>
      <div className="planner-tabs-strip" ref={strip}>
        {shown.map((t) => {
          const i = tabs.indexOf(t);
          const s = stats.get(t.id);
          const name = tabName(t, skills, lookup);
          return (
            <button
              key={t.id}
              type="button"
              draggable
              data-tab={t.id}
              className={`planner-tab${tab === t.id ? " is-active" : ""}${over === i && drag !== undefined && drag !== i ? (drag < i ? " is-drop-after" : " is-drop-before") : ""}${s?.stuck ? " is-stuck" : ""}`}
              title={`${name} — drag to reorder`}
              onClick={() => selectTab(t.id)}
              onDragStart={(e) => {
                setDrag(i);
                e.dataTransfer.effectAllowed = "move";
                e.dataTransfer.setData("text/plain", t.id);
              }}
              onDragOver={(e) => {
                if (drag === undefined) return;
                e.preventDefault();
                setOver(i);
              }}
              onDrop={(e) => {
                e.preventDefault();
                if (drag !== undefined) moveTab(drag, i);
                setDrag(undefined);
                setOver(undefined);
              }}
              onDragEnd={() => {
                setDrag(undefined);
                setOver(undefined);
              }}
            >
              <span className="planner-tab-name">
                <GoalDot color={t.meta.color} />
                <span className="planner-tab-label">{name}</span>
                {s?.now ? <span className="planner-tab-now" title="You're doing this now">▶</span> : null}
                {s?.planned ? <span className="planner-tab-time">{planHours(s.hours)}</span> : null}
              </span>
              <span className="planner-tab-track" aria-hidden="true">
                <span style={{ width: `${((s?.fraction ?? 0) * 100).toFixed(1)}%`, background: t.meta.color }} />
              </span>
            </button>
          );
        })}
      </div>
      <div className="planner-tabs-end">
        {hidden.length ? (
          <Popover label={`More (${hidden.length}) ▾`} className="btn btn--ghost btn--small" align="right" data-help="planner.moreTabs">
            {(close) =>
              hidden.map((t) => {
                const s = stats.get(t.id);
                return (
                  <button
                    key={t.id}
                    type="button"
                    className="planner-pop-item"
                    onClick={() => {
                      close();
                      selectTab(t.id);
                    }}
                  >
                    <span className="planner-more-name">
                      <GoalDot color={t.meta.color} /> {active.indexOf(t) + 1}. {tabName(t, skills, lookup)}
                    </span>
                    {s?.planned ? <span className="planner-hint">{planHours(s.hours)}</span> : null}
                  </button>
                );
              })
            }
          </Popover>
        ) : null}
        <span className="planner-hint">Drag tabs to reorder</span>
        {done.length ? (
          <Popover label={`Done (${done.length}) ▾`} className="btn btn--ghost btn--small" align="right" data-help="planner.done">
            {(close) =>
              done.map((t) => (
                <div key={t.id} className="planner-pop-row">
                  <button
                    type="button"
                    className="planner-pop-item"
                    onClick={() => {
                      close();
                      selectTab(t.id);
                    }}
                  >
                    <GoalDot color={t.meta.color} /> {tabName(t, skills, lookup)}
                  </button>
                  <button type="button" className="btn btn--ghost btn--small" title="Back into the plan" onClick={() => setGoalMeta(t.id, { done: false })}>
                    Undo
                  </button>
                </div>
              ))
            }
          </Popover>
        ) : null}
      </div>
    </nav>
  );
}
