// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import { api } from "../api/client";
import type {
  MasteryPart,
  MasteryRequirement,
  MasterySkill,
  MasteryTask,
} from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { MasteryEnemiesPopup } from "../components/MasteryEnemiesPopup";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { useNavigation } from "../data/Navigation";

const SKILL_KEY = "live.masterySkill";
const HIDE_KEY = "live.masteryHideCompleted";
const COLLAPSED_KEY = "live.masteryCollapsed";
const DEFAULT_SKILL = "MelvorBase:Woodcutting";

/** Collapsed guild categories, by name (Novice, Easy…): shared by every skill. */
function loadCollapsed(): Set<string> {
  try {
    const raw = localStorage.getItem(COLLAPSED_KEY);
    return new Set(raw ? (JSON.parse(raw) as string[]) : []);
  } catch {
    return new Set();
  }
}

/** Lower-case, with every dash (‐ ‑ ‒ – — ― − ﹣ －) as a plain "-", so "1–9" matches "1-9". */
function normalize(text: string): string {
  return text
    .toLowerCase()
    .replace(/[\u2010-\u2015\u2212\uFE58\uFE63\uFF0D]/g, "-");
}

/** Every bit of text a task shows: its name, requirements, refs, extras and conditions. */
function taskText(t: MasteryTask): string {
  const parts: (string | null | undefined)[] = [t.name];
  const piece = (p: MasteryPart) =>
    parts.push(p.label, p.before, p.after, p.ref?.name);
  for (const r of t.requirements) {
    parts.push(r.label, r.before, r.after, r.ref?.name);
    r.extras.forEach(piece);
    r.conditions.forEach(piece);
  }
  return normalize(parts.filter(Boolean).join(" "));
}

function loadHideCompleted(): boolean {
  try {
    return localStorage.getItem(HIDE_KEY) !== "0";
  } catch {
    return true;
  }
}

function loadSkill(): string {
  try {
    return localStorage.getItem(SKILL_KEY) ?? DEFAULT_SKILL;
  } catch {
    return DEFAULT_SKILL;
  }
}

/** Mastery guild tasks for one skill at a time, grouped by guild category. */
export function MasteriesSection({ skills }: { skills: MasterySkill[] }) {
  const { version } = useGameData();
  const [stored, setStored] = useState(loadSkill);
  const skill = skills.some((s) => s.id === stored)
    ? stored
    : (skills.find((s) => s.id === DEFAULT_SKILL) ?? skills[0])?.id;
  const select = (id: string) => {
    setStored(id);
    try {
      localStorage.setItem(SKILL_KEY, id);
    } catch {
      // per-viewer convenience only
    }
  };
  const [hideCompleted, setHideState] = useState(loadHideCompleted);
  const setHideCompleted = (v: boolean) => {
    setHideState(v);
    try {
      localStorage.setItem(HIDE_KEY, v ? "1" : "0");
    } catch {
      // per-viewer convenience only
    }
  };
  const [collapsed, setCollapsedState] = useState(loadCollapsed);
  const setCollapsed = (next: Set<string>) => {
    setCollapsedState(next);
    try {
      localStorage.setItem(COLLAPSED_KEY, JSON.stringify([...next]));
    } catch {
      // per-viewer convenience only
    }
  };
  const toggleGroup = (name: string) => {
    const next = new Set(collapsed);
    if (!next.delete(name)) next.add(name);
    setCollapsed(next);
  };
  const [query, setQuery] = useState("");
  const terms = normalize(query.trim()).split(/\s+/).filter(Boolean);
  const searching = terms.length > 0;
  const detail = useFetch(
    skill ? () => api.mastery(skill) : null,
    `mastery:${skill ?? "-"}@${version}`,
  );
  const d = detail.value?.id === skill ? detail.value : undefined;

  const groups = useMemo(() => {
    if (!d) return [];
    const byCategory = new Map<string, MasteryTask[]>();
    for (const t of d.tasks)
      byCategory.set(t.category, [...(byCategory.get(t.category) ?? []), t]);
    const ordered = d.categories.map((c) => ({
      category: c,
      tasks: byCategory.get(c.name) ?? [],
    }));
    // Any task whose category isn't listed on the skill still shows up.
    for (const [name, tasks] of byCategory)
      if (!d.categories.some((c) => c.name === name))
        ordered.push({
          category: {
            id: name,
            name: name || "Other",
            basePoints: tasks[0]?.points ?? 0,
            taskCount: tasks.length,
            done: 0,
          },
          tasks,
        });
    return ordered.filter((g) => g.tasks.length > 0);
  }, [d]);
  const texts = useMemo(
    () => new Map(d?.tasks.map((t) => [t.id, taskText(t)]) ?? []),
    [d],
  );
  const matches = (t: MasteryTask) =>
    terms.every((w) => texts.get(t.id)?.includes(w));
  const visible = groups.map((g) => ({
    ...g,
    shown: g.tasks.filter(
      (t) =>
        (!hideCompleted || t.state !== "Complete") &&
        (!searching || matches(t)),
    ),
  }));
  const shownCount = visible.reduce((n, g) => n + g.shown.length, 0);

  const totalDone = skills.reduce((n, s) => n + s.tasksDone, 0);
  const totalTasks = skills.reduce((n, s) => n + s.tasksTotal, 0);
  const pct = totalTasks > 0 ? (totalDone / totalTasks) * 100 : 0;

  return (
    <section className="live-pets">
      <div className="pets-head">
        <h2 className="section-heading">Masteries</h2>
        <div
          className="pets-progress"
          title={`${totalDone} of ${totalTasks} mastery tasks complete across all skills`}
        >
          <div className="pets-progress-bar">
            <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
          </div>
          <span className="pets-progress-label">
            <strong>{formatNumber(totalDone)}</strong> /{" "}
            {formatNumber(totalTasks)}
          </span>
        </div>
        <label className="toggle mastery-hide-toggle">
          <input
            type="checkbox"
            checked={hideCompleted}
            onChange={(e) => setHideCompleted(e.target.checked)}
          />
          Hide completed
        </label>
      </div>

      <div className="mastery-skills" role="tablist" aria-label="Skill">
        {skills.map((s) => {
          const active = s.id === skill;
          const ready = s.tasksReady > 0;
          return (
            <button
              key={s.id}
              type="button"
              role="tab"
              aria-selected={active}
              className={[
                "mastery-skill",
                active ? "mastery-skill--active" : "",
                ready ? "mastery-skill--ready" : "",
              ]
                .filter(Boolean)
                .join(" ")}
              onClick={() => select(s.id)}
              title={
                `${s.name}: ${s.tasksDone} / ${s.tasksTotal} tasks · ${s.points} / ${s.totalPoints} points` +
                (s.rank ? ` · ${s.rank}` : "") +
                (ready ? ` · ${s.tasksReady} can be completed right now` : "")
              }
            >
              <ItemIcon icon={s.icon} name={s.name} size={18} />
              <span className="mastery-skill-name">{s.name}</span>
              <span className="mastery-skill-count">
                {s.tasksDone}/{s.tasksTotal}
              </span>
              {ready ? (
                <span
                  className="mastery-skill-bang"
                  aria-label={`${s.tasksReady} can be completed now`}
                >
                  !
                </span>
              ) : null}
            </button>
          );
        })}
      </div>

      {!d ? (
        <p className="empty-inline">
          {detail.error ?? "Loading mastery tasks…"}
        </p>
      ) : (
        <>
          <div className="mastery-summary">
            <ItemIcon icon={d.icon} name={d.name} size={32} />
            <div className="mastery-summary-body">
              <div className="live-stat">
                {d.name}
                {d.currentRank ? (
                  <span className="live-sub"> · {d.currentRank}</span>
                ) : null}
              </div>
              <div className="live-sub">
                {formatNumber(d.points)}
                {d.pointsMax > d.points
                  ? `–${formatNumber(d.pointsMax)}`
                  : ""}{" "}
                / {formatNumber(d.totalPoints)} points · {d.tasksDone} /{" "}
                {d.tasksTotal} tasks
                {d.nextRank ? ` · next: ${d.nextRank}` : ""}
              </div>
            </div>
            {d.nextRank && d.progressToNext != null ? (
              <div
                className="pets-progress mastery-rank-progress"
                title={`Progress to ${d.nextRank}`}
              >
                <div className="pets-progress-bar">
                  <div
                    className="pets-progress-fill"
                    style={{ width: `${d.progressToNext * 100}%` }}
                  />
                </div>
                <span className="pets-progress-label">
                  {Math.round(d.progressToNext * 100)}%
                </span>
              </div>
            ) : null}
          </div>

          <div className="mastery-toolbar">
            <input
              className="input search-input"
              type="search"
              placeholder="Search tasks (e.g. Shrimp)…"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              data-help="live.masterySearch"
            />
            {searching ? (
              <span className="live-sub">
                {shownCount} matching task{shownCount === 1 ? "" : "s"}
              </span>
            ) : null}
            <div
              className="mastery-toolbar-btns"
              data-help="live.masteryCollapseAll"
            >
              <button
                type="button"
                className="btn btn--ghost"
                onClick={() => setCollapsed(new Set())}
              >
                Expand all
              </button>
              <button
                type="button"
                className="btn btn--ghost"
                onClick={() =>
                  setCollapsed(
                    new Set([
                      ...collapsed,
                      ...groups.map((g) => g.category.name),
                    ]),
                  )
                }
              >
                Collapse all
              </button>
            </div>
          </div>

          {searching && shownCount === 0 ? (
            <p className="empty-inline">
              No {d.name} mastery task matches “{query.trim()}”
              {hideCompleted ? " (completed tasks are hidden)" : ""}.
            </p>
          ) : !searching &&
            hideCompleted &&
            groups.every((g) =>
              g.tasks.every((t) => t.state === "Complete"),
            ) ? (
            <p className="empty-inline">
              Every {d.name} mastery task is complete.
            </p>
          ) : null}
          {visible.map(({ category, tasks, shown }) => {
            const ready = tasks.filter((t) => t.ready).length;
            if (shown.length === 0) return null;
            // A search opens every group that has a match.
            const open = searching || !collapsed.has(category.name);
            return (
              <div key={category.id} className="mastery-group">
                <h3 className="pets-group-title">
                  <button
                    type="button"
                    className="mastery-group-toggle"
                    aria-expanded={open}
                    disabled={searching}
                    onClick={() => toggleGroup(category.name)}
                  >
                    <span
                      className={`mastery-group-caret${open ? " mastery-group-caret--open" : ""}`}
                      aria-hidden
                    >
                      ▸
                    </span>
                    {category.name}
                  </button>
                  <span className="pets-group-count">
                    {tasks.filter((t) => t.state === "Complete").length} /{" "}
                    {tasks.length}
                  </span>
                  <span className="mastery-group-points">
                    {category.basePoints} pt each
                  </span>
                  {searching ? (
                    <span className="mastery-group-points">
                      · {shown.length} match{shown.length === 1 ? "" : "es"}
                    </span>
                  ) : null}
                  {ready > 0 ? (
                    <span className="quest-tag quest-tag--ready">
                      {ready} can complete now
                    </span>
                  ) : null}
                </h3>
                {open ? (
                  <div className="mastery-list">
                    {shown.map((t) => (
                      <TaskRow key={t.id} task={t} />
                    ))}
                  </div>
                ) : null}
              </div>
            );
          })}
        </>
      )}
    </section>
  );
}

const STATE_LABEL: Record<MasteryTask["state"], string> = {
  Complete: "Complete",
  InProgress: "In progress",
  NotStarted: "Not started",
  Unknown: "Can't check yet",
};

function TaskRow({ task: t }: { task: MasteryTask }) {
  const nav = useNavigation();
  const done = t.state === "Complete";
  // Holding the item but not able to wear it yet: no "!", a bag mark and what it needs instead.
  const held = !done && !t.ready && !!t.equipNeeds;
  const cls = [
    "mastery-task",
    done ? "mastery-task--done" : "",
    t.ready ? "mastery-task--ready" : "",
    held ? "mastery-task--held" : "",
  ]
    .filter(Boolean)
    .join(" ");
  const showProgress = !done && t.max != null && t.max > 1;
  const owned = t.requirements.find(
    (r) => r.kind === "trigger" && r.owned,
  )?.owned;
  const conditions = t.requirements.flatMap((r) => r.conditions);
  const [enemiesOpen, setEnemiesOpen] = useState(false);
  // Green "!" when an eligible enemy drops something never found (only while the task is still to do).
  const unfound = !done && t.enemiesWithUnfound > 0;
  return (
    <div className={cls}>
      <span
        className="mastery-task-check"
        aria-label={
          held ? "Item in your bank, can't equip it yet" : STATE_LABEL[t.state]
        }
        title={
          held
            ? `In your bank; equip it once you have ${t.equipNeeds}`
            : STATE_LABEL[t.state]
        }
      >
        {done ? "✓" : t.ready ? "!" : held ? "◔" : ""}
      </span>
      <div className="mastery-task-body">
        <div className="mastery-reqs">
          {t.requirements.length === 0 ? (
            <span className="quest-part-text">{t.name}</span>
          ) : null}
          {t.requirements.map((r, i) => (
            <span key={i} className="quest-part-item">
              {i > 0 ? <span className="quest-part-join">and</span> : null}
              <Requirement r={r} />
            </span>
          ))}
        </div>
        {conditions.length > 0 || t.hasEnemies ? (
          <div className="mastery-conds">
            {conditions.map((c, i) => (
              <span key={i} className="mastery-cond">
                <Piece p={c} />
              </span>
            ))}
            {t.hasEnemies ? (
              <button
                type="button"
                className="btn btn--ghost mastery-enemies-btn"
                onClick={() => setEnemiesOpen(true)}
                title={
                  unfound
                    ? `${t.enemiesWithUnfound} eligible enem${t.enemiesWithUnfound === 1 ? "y drops" : "ies drop"} loot you have never found`
                    : "Enemies this task can be done on"
                }
              >
                ☠ Eligible enemies
                {unfound ? (
                  <span
                    className="mastery-skill-bang"
                    aria-label={`${t.enemiesWithUnfound} with unfound loot`}
                  >
                    !
                  </span>
                ) : null}
              </button>
            ) : null}
          </div>
        ) : null}
        {enemiesOpen ? (
          <MasteryEnemiesPopup task={t} onClose={() => setEnemiesOpen(false)} />
        ) : null}
        {t.ready ? (
          <span className="mastery-task-hint">
            In your bank{owned ? ` (×${formatNumber(owned)})` : ""} — equip it
            to complete
          </span>
        ) : held ? (
          <span
            className="mastery-task-hint mastery-task-hint--held"
            data-help="live.masteryHeld"
          >
            In your bank{owned ? ` (×${formatNumber(owned)})` : ""} — equip it
            once you have {t.equipNeeds}
          </span>
        ) : null}
      </div>
      {showProgress ? (
        <div
          className="mastery-task-progress"
          title={`${formatNumber(t.progress ?? 0)} / ${formatNumber(t.max!)}`}
        >
          <div className="pet-tile-luck-bar">
            <div
              className="pet-tile-luck-fill"
              style={{
                width: `${Math.min(100, ((t.progress ?? 0) / t.max!) * 100)}%`,
              }}
            />
          </div>
          <span className="pet-tile-luck-label">
            {formatNumber(t.progress ?? 0)} / {formatNumber(t.max!)}
          </span>
        </div>
      ) : (
        <span className="mastery-task-state">
          {t.ready ? "Can complete now" : STATE_LABEL[t.state]}
        </span>
      )}
      <span className="mastery-task-plan">
        {!done && t.worldMode && (
          <button type="button" className="btn btn--ghost btn--small" data-help="live.masteryNext"
            onClick={() => t.worldMode && nav.openGuildTask({ mode: t.worldMode, id: t.id })}>
            Plan task in v2
          </button>
        )}
        {done ? null : (
          <AddToPlanButton
            title="Add this task's unfinished requirements to the Planner"
            goals={async () => (await api.planMasteryTask(t.id)).goals}
          />
        )}
      </span>
      <span
        className="mastery-task-points"
        title={`${t.points} mastery points`}
      >
        +{t.points}
      </span>
    </div>
  );
}

/**
 * "Craft [Stone Gear] [Melee Weapons] ×500", "Pickpocket [NPCs] at [Lowtown District] ×300":
 * text, the main jumpable chip, inline extras, then any trailing text.
 */
function Requirement({ r }: { r: MasteryRequirement }) {
  if (!r.ref && r.extras.length === 0)
    return <span className="quest-part-text">{r.label}</span>;
  return (
    <span className="quest-part">
      {r.before ? <span className="quest-part-text">{r.before}</span> : null}
      {r.ref ? <ObjectRefChip objectRef={r.ref} jump={r.jump} /> : null}
      {r.extras.map((e, i) => (
        <Piece key={i} p={e} />
      ))}
      {r.after ? <span className="quest-part-text">{r.after}</span> : null}
    </span>
  );
}

/** One "before [ref] after" piece (an extra or a goal condition). */
function Piece({ p }: { p: MasteryPart }) {
  if (!p.ref) return <span className="quest-part-text">{p.label}</span>;
  return (
    <>
      {p.before ? <span className="quest-part-text">{p.before}</span> : null}
      <ObjectRefChip objectRef={p.ref} jump={p.jump} />
      {p.after ? <span className="quest-part-text">{p.after}</span> : null}
    </>
  );
}
