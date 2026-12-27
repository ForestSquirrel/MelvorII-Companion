// SPDX-License-Identifier: MIT
import { useMemo, useState } from "react";
import type { AstroConstellation, AstroNode, AstroPointEta, AstroRequirement } from "../api/types";
import { AstrologyRarePopup } from "../components/AstrologyRarePopup";
import { EffectText } from "../components/EffectText";
import { ItemIcon } from "../components/ItemIcon";
import { formatHours, formatNumber } from "../lib/format";

const CONSTELLATION_KEY = "live.astroConstellation";
const HIDE_KEY = "live.astroHideCompleted";

function load(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function save(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch {
    // per-viewer convenience only
  }
}

/** Astrology: nodes for one constellation at a time, grouped by path (A–D) and major nodes, plus its rare things. */
export function AstrologySection({ constellations }: { constellations: AstroConstellation[] }) {
  const [stored, setStored] = useState(() => load(CONSTELLATION_KEY));
  const fallback = constellations.find((c) => c.ready) ?? constellations.find((c) => c.blocked) ?? constellations[0];
  const selected = constellations.find((c) => c.id === stored) ?? fallback;
  const select = (id: string) => {
    setStored(id);
    save(CONSTELLATION_KEY, id);
  };
  const [hideCompleted, setHideState] = useState(() => load(HIDE_KEY) !== "0");
  const setHideCompleted = (v: boolean) => {
    setHideState(v);
    save(HIDE_KEY, v ? "1" : "0");
  };

  const taken = constellations.reduce((n, c) => n + c.minorTaken + c.majorTaken, 0);
  const total = constellations.reduce((n, c) => n + c.minorTotal + c.majorTotal, 0);
  const pct = total > 0 ? (taken / total) * 100 : 0;

  return (
    <section className="live-pets">
      <div className="pets-head">
        <h2 className="section-heading">Astrology</h2>
        <div className="pets-progress" title={`${taken} of ${total} nodes taken across all constellations`}>
          <div className="pets-progress-bar">
            <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
          </div>
          <span className="pets-progress-label">
            <strong>{taken}</strong> / {total}
          </span>
        </div>
        <label className="toggle mastery-hide-toggle">
          <input type="checkbox" checked={hideCompleted} onChange={(e) => setHideCompleted(e.target.checked)} />
          Hide completed
        </label>
      </div>

      <div className="mastery-skills" role="tablist" aria-label="Constellation">
        {constellations.map((c) => {
          const active = c.id === selected?.id;
          const points = c.minorPoints + c.majorPoints;
          return (
            <button
              key={c.id}
              type="button"
              role="tab"
              aria-selected={active}
              className={[
                "mastery-skill",
                active ? "mastery-skill--active" : "",
                c.ready ? "mastery-skill--ready" : "",
                c.unlocked ? "" : "astro-con--locked",
              ]
                .filter(Boolean)
                .join(" ")}
              onClick={() => select(c.id)}
              title={
                `${c.name}: ${c.minorTaken + c.majorTaken} / ${c.minorTotal + c.majorTotal} nodes` +
                (c.unlocked ? "" : ` · needs Astrology ${c.levelRequired}`) +
                (points > 0 ? ` · ${points} point${points === 1 ? "" : "s"} free` : "") +
                (c.ready ? " · a node can be taken now" : c.blocked ? " · waiting on node requirements" : "")
              }
            >
              <ItemIcon icon={c.icon} name={c.name} size={18} />
              <span className="mastery-skill-name">{c.name}</span>
              <span className="mastery-skill-count">
                {c.minorTaken + c.majorTaken}/{c.minorTotal + c.majorTotal}
              </span>
              {c.ready ? (
                <span className="mastery-skill-bang" aria-label="A node can be taken now">
                  !
                </span>
              ) : c.blocked ? (
                <span className="mastery-skill-bang mastery-skill-bang--dim" aria-label="Node points free, requirements not met">
                  !
                </span>
              ) : null}
            </button>
          );
        })}
      </div>

      {selected ? <ConstellationView c={selected} hideCompleted={hideCompleted} /> : <p className="empty-inline">No constellations.</p>}
    </section>
  );
}

function ConstellationView({ c, hideCompleted }: { c: AstroConstellation; hideCompleted: boolean }) {
  const groups = useMemo(() => {
    const byGroup = new Map<string, AstroNode[]>();
    for (const n of c.nodes) byGroup.set(n.group, [...(byGroup.get(n.group) ?? []), n]);
    return [...byGroup.entries()].sort(([a], [b]) => Number(a === "Major") - Number(b === "Major") || a.localeCompare(b));
  }, [c]);
  const allDone = c.nodes.every((n) => n.taken);
  const [rareOpen, setRareOpen] = useState(false);

  return (
    <>
      <div className="mastery-summary">
        <ItemIcon icon={c.icon} name={c.name} size={32} />
        <div className="mastery-summary-body">
          <div className="live-stat">
            {c.name}
            {!c.unlocked ? <span className="live-sub"> · needs Astrology {c.levelRequired}</span> : null}
          </div>
          <div className="live-sub">
            {formatNumber(Math.round(c.knowledge))} knowledge
            {c.knowledgePerHour > 0 ? ` · ${formatNumber(Math.round(c.knowledgePerHour))} / h` : ""}
            {" · "}
            {c.minorTaken} / {c.minorTotal} minor · {c.majorTaken} / {c.majorTotal} major
          </div>
        </div>
        <button
          type="button"
          className="btn btn--ghost astro-rare-btn"
          onClick={() => setRareOpen(true)}
          title={`Sightings, observations and rare events in ${c.name}: how often they come and how many your save has seen`}
        >
          ✦ Rare things
        </button>
        <div className="astro-points">
          <PointBadge label="Minor" points={c.minorPoints} ready={c.ready} />
          <PointBadge label="Major" points={c.majorPoints} ready={c.ready} />
        </div>
      </div>

      {rareOpen ? <AstrologyRarePopup c={c} onClose={() => setRareOpen(false)} /> : null}

      <UpcomingPoints c={c} />

      {hideCompleted && allDone ? <p className="empty-inline">Every {c.name} node is taken.</p> : null}
      {groups.map(([group, nodes]) => {
        const shown = hideCompleted ? nodes.filter((n) => !n.taken) : nodes;
        if (shown.length === 0) return null;
        const takeable = nodes.filter((n) => canTake(c, n)).length;
        return (
          <div key={group} className="mastery-group">
            <h3 className="pets-group-title">
              {group === "Major" ? "Major nodes" : `Path ${group}`}
              <span className="pets-group-count">
                {nodes.filter((n) => n.taken).length} / {nodes.length}
              </span>
              {takeable > 0 ? <span className="quest-tag quest-tag--ready">{takeable} can take now</span> : null}
            </h3>
            <div className="mastery-list">
              {shown.map((n) => (
                <NodeRow key={n.id} c={c} node={n} />
              ))}
            </div>
          </div>
        );
      })}
    </>
  );
}

function PointBadge({ label, points, ready }: { label: string; points: number; ready: boolean }) {
  const cls = ["astro-point", points > 0 ? (ready ? "astro-point--ready" : "astro-point--blocked") : ""].filter(Boolean).join(" ");
  return (
    <span className={cls} title={`${points} free ${label.toLowerCase()} node point${points === 1 ? "" : "s"}`}>
      <strong>{points}</strong> {label.toLowerCase()} point{points === 1 ? "" : "s"}
    </span>
  );
}

function pointsFor(c: AstroConstellation, n: AstroNode) {
  return n.kind === "Major" ? c.majorPoints : c.minorPoints;
}

function canTake(c: AstroConstellation, n: AstroNode) {
  return !n.taken && n.requirementsMet === true && pointsFor(c, n) > 0;
}

function NodeRow({ c, node: n }: { c: AstroConstellation; node: AstroNode }) {
  const ready = canTake(c, n);
  const pointFree = !n.taken && pointsFor(c, n) > 0;
  const cls = ["mastery-task", "astro-node", n.taken ? "mastery-task--done" : "", ready ? "mastery-task--ready" : ""].filter(Boolean).join(" ");
  const unmet = n.requirements.filter((r) => r.met === false);

  let state: string;
  if (n.taken) state = "Taken";
  else if (ready) state = "Can take now";
  else if (pointFree) state = unmet.length > 0 ? `Point free · needs ${unmet.map((r) => r.label).join(", ")}` : "Point free";
  else if (n.kind === "Major" && n.minorNodesNeeded > 0)
    state =
      `Take ${n.minorNodesNeeded} more minor node${n.minorNodesNeeded === 1 ? "" : "s"}` +
      (n.hoursToPoint != null && n.hoursToPoint > 0 ? ` · knowledge in ${formatHours(n.hoursToPoint)}` : "");
  else if (n.hoursToPoint != null) state = `Point in ${formatHours(n.hoursToPoint)}`;
  else if (!c.unlocked) state = `Needs Astrology ${c.levelRequired}`;
  else state = "No point coming";

  return (
    <div className={cls}>
      <span className="mastery-task-check" aria-label={state} title={state}>
        {n.taken ? "✓" : ready ? "!" : ""}
      </span>
      <div className="mastery-task-body">
        <div className="astro-node-effects">
          {n.effects.map((l, i) => (
            <span key={i} className="quest-part-text">
              <EffectText line={l} />
            </span>
          ))}
          {n.effects.length === 0 && !n.description ? <span className="quest-part-text">{n.name}</span> : null}
        </div>
        {n.description ? <span className="astro-node-desc">{n.description}</span> : null}
        {!n.taken && n.requirements.length > 0 ? (
          <div className="mastery-conds">
            {n.requirements.map((r, i) => (
              <Requirement key={i} r={r} first={i === 0} />
            ))}
          </div>
        ) : null}
      </div>
      <span className={["mastery-task-state", pointFree && !ready ? "astro-node-state--blocked" : ""].filter(Boolean).join(" ")}>{state}</span>
      <span className="mastery-task-points" title={`${n.kind} node ${n.name}`}>
        {n.name}
      </span>
    </div>
  );
}

function Requirement({ r, first }: { r: AstroRequirement; first: boolean }) {
  const cls = ["mastery-cond", r.met === true ? "astro-req--met" : r.met === false ? "astro-req--unmet" : ""].filter(Boolean).join(" ");
  return (
    <>
      {!first && r.or ? <span className="quest-part-join">or</span> : null}
      <span className={cls} title={r.met === true ? "Met" : r.met === false ? "Not met yet" : "Can't check"}>
        {r.met === true ? "✓ " : ""}
        {r.label}
        {r.met === false && r.current != null ? <span className="astro-req-have"> (you: {formatNumber(r.current)})</span> : null}
      </span>
    </>
  );
}

/** Every node point not received yet: knowledge needed, knowledge left, and when it arrives at the current rate. */
function UpcomingPoints({ c }: { c: AstroConstellation }) {
  if (c.upcoming.length === 0)
    return <p className="empty-inline astro-eta-done">Every node point in {c.name} has been received.</p>;
  const now = new Date();
  return (
    <div className="astro-eta">
      <h3 className="pets-group-title">
        Upcoming node points
        <span className="pets-group-count">
          {c.upcoming.length} / {c.minorTotal}
        </span>
        <span className="mastery-group-points">
          {c.unlocked && c.knowledgePerHour > 0
            ? `at ${formatNumber(Math.round(c.knowledgePerHour))} knowledge / h (current rate; each minor node taken raises it)`
            : `locked · needs Astrology ${c.levelRequired}`}
        </span>
      </h3>
      <div className="astro-eta-table" role="table" aria-label={`Upcoming ${c.name} node points`}>
        <div className="astro-eta-row astro-eta-head" role="row">
          <span role="columnheader">Point</span>
          <span role="columnheader">Progress</span>
          <span role="columnheader" className="num">
            Knowledge
          </span>
          <span role="columnheader" className="num">
            Still needed
          </span>
          <span role="columnheader" className="num">
            After previous
          </span>
          <span role="columnheader" className="num">
            Arrives in
          </span>
        </div>
        {c.upcoming.map((u, i) => (
          <EtaRow key={u.point} u={u} prev={i > 0 ? c.upcoming[i - 1] : undefined} have={c.knowledge} first={i === 0} now={now} />
        ))}
      </div>
    </div>
  );
}

function EtaRow({ u, prev, have, first, now }: { u: AstroPointEta; prev?: AstroPointEta; have: number; first: boolean; now: Date }) {
  const span = u.knowledge - u.start;
  const pct = first && span > 0 ? Math.min(100, Math.max(0, ((have - u.start) / span) * 100)) : 0;
  const gap = u.hours != null && prev?.hours != null ? u.hours - prev.hours : undefined;
  const at = u.hours != null ? new Date(now.getTime() + u.hours * 3_600_000) : undefined;
  return (
    <div className={["astro-eta-row", first ? "astro-eta-row--next" : ""].filter(Boolean).join(" ")} role="row">
      <span role="cell" className="astro-eta-point">
        #{u.point}
        {u.majorPoint != null ? (
          <span className="quest-tag astro-eta-major" title={`Taking this many minor nodes opens major point ${u.majorPoint}`}>
            + major {u.majorPoint}
          </span>
        ) : null}
      </span>
      <span role="cell" className="astro-eta-bar" title={first ? `${Math.floor(pct)}% of the way from ${formatNumber(u.start)}` : undefined}>
        <span className="pet-tile-luck-bar">
          <span className="pet-tile-luck-fill" style={{ width: `${pct}%` }} />
        </span>
      </span>
      <span role="cell" className="num">
        {formatNumber(u.knowledge)}
      </span>
      <span role="cell" className="num">
        {formatNumber(Math.ceil(u.remaining))}
      </span>
      <span role="cell" className="num astro-eta-faint">
        {gap != null ? `+${formatHours(gap)}` : first ? "—" : ""}
      </span>
      <span role="cell" className="num astro-eta-when" title={at ? at.toLocaleString() : undefined}>
        {u.hours != null ? formatHours(u.hours) : "—"}
      </span>
    </div>
  );
}
