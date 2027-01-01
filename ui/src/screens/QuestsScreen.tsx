// SPDX-License-Identifier: MIT
import { useCallback, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { Quest, QuestPart } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { QuestGuide } from "./QuestGuide";
import { useNavigation } from "../data/Navigation";
import { useFetch } from "../data/useFetch";

const STATE_LABEL: Record<Quest["state"], string> = {
  Unstarted: "Not started",
  InProgress: "In progress",
  Completed: "Completed",
  Claimed: "Claimed",
};

export function QuestsScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const quests = useFetch(hostConnected ? api.quests : null, `quests@${version}`);
  const [open, setOpen] = useState<string | undefined>();
  const [hideDone, setHideDone] = useState(false);
  const [guide, setGuide] = useState<{ id: string; step?: number }>();
  const nav = useNavigation();
  const scrollRef = useRef<HTMLDivElement>(null);
  // Ctrl+click on a quest chip: show that quest (even if it's a hidden completed one) and scroll to it.
  const openQuest = useCallback((id: string) => {
    setHideDone(false);
    setOpen(id);
    requestAnimationFrame(() =>
      scrollRef.current?.querySelector(`[data-quest="${CSS.escape(id)}"]`)?.scrollIntoView({ block: "start", behavior: "smooth" }),
    );
  }, []);

  const jump = (q: Quest) => {
    const target = q.blockerTarget;
    if (target?.type === "Quest") openQuest(target.id);
    else if (target?.type === "Item") nav.openItem(target.id);
    else if (target?.type === "Enemy") nav.openEnemy(target.id);
    else if (target?.type === "Dungeon") nav.openArea(target.id);
    else setGuide({ id: q.id, step: q.blockerStep });
  };

  const list = useMemo(() => quests.value ?? [], [quests.value]);
  const selected = list.find(q => q.id === guide?.id);
  const shown = useMemo(() => list.filter((q) => !hideDone || q.state !== "Claimed"), [list, hideDone]);
  const categories = useMemo(() => {
    const map = new Map<string, Quest[]>();
    for (const q of shown) map.set(q.category || "Other", [...(map.get(q.category || "Other") ?? []), q]);
    return [...map.entries()].map(([name, items]) => ({ name, items }));
  }, [shown]);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Quests need the tool running</div>
          <div className="empty-state-text">They use your save's quest progress.</div>
        </div>
      </div>
    );
  }
  if (!quests.value) return <p className="empty-inline">{quests.error ?? "Loading quests…"}</p>;

  return (
    <>
      {selected && <QuestGuide key={selected.id} quest={selected} focusStep={guide?.step} quests={list}
        onBack={() => setGuide(undefined)} />}
      <div className="screen quests-screen" style={selected ? { display: "none" } : undefined}>
        <header className="screen-header">
          <div>
            <h1 className="screen-title">Quests</h1>
            <p className="screen-subtitle">
              Every quest and its steps in order, with what each step needs. Claimed quests are dimmed.
            </p>
          </div>
          <label className="toggle" data-help="quests.hideDone">
            <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} />
            Hide completed
          </label>
        </header>

        <div className="quests-scroll" ref={scrollRef}>
          {categories.map((cat) => (
            <section className="quest-category" key={cat.name}>
              <h2 className="section-heading">
                {cat.name} <span className="quest-count">{cat.items.length}</span>
              </h2>
              <div className="quest-list">
                {cat.items.map((q) => (
                  <QuestCard
                    key={q.id}
                    q={q}
                    open={open === q.id}
                    onToggle={() => setOpen(open === q.id ? undefined : q.id)}
                    onOpenQuest={openQuest}
                    onJump={() => jump(q)}
                    onGuide={() => setGuide({ id: q.id })}
                  />
                ))}
              </div>
            </section>
          ))}
        </div>
      </div>
    </>
  );
}

function QuestCard(props: { q: Quest; open: boolean; onToggle: () => void; onGuide: () => void; onJump: () => void; onOpenQuest: (id: string) => void }) {
  const { q, open, onToggle, onOpenQuest } = props;
  const done = q.state === "Claimed";
  return (
    <div data-quest={q.id} className={["quest-card", done ? "quest-card--done" : "", open ? "quest-card--open" : ""].filter(Boolean).join(" ")}>
      <div className="quest-card-head">
        <button type="button" className="quest-toggle" onClick={onToggle} aria-expanded={open} aria-label={q.name} />
        <ItemIcon icon={q.icon ?? "Assets/Icons/Quests.png"} name={q.name} size={26} />
        <span className="quest-card-name">
          <span className="quest-title">{q.name}</span>
          <span className="quest-state">
            {STATE_LABEL[q.state]}
            {q.completable && q.state !== "Claimed" ? <span className="quest-tag quest-tag--ready">can complete</span> : null}
            {!q.completable && q.state !== "Claimed" && q.blocker ? <button type="button" className="quest-tag quest-tag--blocked" data-help="quests.jump" onClick={props.onJump}>{q.blocker} ↗</button> : null}
          </span>
        </span>
        <button type="button" className="btn btn--ghost quest-guide-button" data-help="quests.guide" onClick={props.onGuide}>Show guide</button>
        <span className="quest-caret">{open ? "▾" : "▸"}</span>
      </div>
      {open ? (
        <div className="quest-card-body">
          {q.description ? <p className="quest-description">{q.description}</p> : null}
          {q.requirements.length > 0 ? (
            <div className="quest-req">
              <span className="quest-req-label">Requires</span>
              <PartList parts={q.requirements} onOpenQuest={onOpenQuest} />
            </div>
          ) : q.requirement ? (
            <p className="quest-req">Requires: {q.requirement}</p>
          ) : null}
          <ol className="quest-steps">
            {q.steps.map((s, i) => (
              <li key={s.id} className={["quest-step", `quest-step--${s.state.toLowerCase()}`].join(" ")}>
                <span className="quest-step-head">
                  <span className="quest-step-no">{i + 1}.</span>
                  <span className="quest-step-desc">{s.description || `Step ${i + 1}`}</span>
                  {s.state !== "Inactive" ? <span className="quest-step-state">{s.state}</span> : null}
                </span>
                {s.goals.length > 0 ? (
                  <ul className="quest-goals">
                    {s.goals.map((g, j) => (
                      <li key={j}>
                        <Part p={g} onOpenQuest={onOpenQuest} />
                      </li>
                    ))}
                  </ul>
                ) : null}
              </li>
            ))}
          </ol>
        </div>
      ) : null}
    </div>
  );
}

/** "Kill [Sea Griffin ×10]": verb, a jumpable/hoverable chip, then any trailing note. */
function Part({ p, onOpenQuest }: { p: QuestPart; onOpenQuest: (id: string) => void }) {
  return (
    <span className="quest-part">
      {p.before ? <span className="quest-part-text">{p.before}</span> : null}
      {p.ref ? (
        <ObjectRefChip
          objectRef={p.ref}
          quantity={p.quantity}
          jump={p.jump}
          onJump={p.ref.type === "Quest" ? () => onOpenQuest(p.ref!.id) : undefined}
        />
      ) : null}
      {p.after ? <span className="quest-part-text">{p.after}</span> : null}
    </span>
  );
}

/** Requirements in a row, joined with "and"/"or" like the game. */
function PartList({ parts, onOpenQuest }: { parts: QuestPart[]; onOpenQuest: (id: string) => void }) {
  return (
    <span className="quest-part-list">
      {parts.map((p, i) => (
        <span key={i} className="quest-part-item">
          {i > 0 ? <span className="quest-part-join">{p.or ? "or" : "and"}</span> : null}
          <Part p={p} onOpenQuest={onOpenQuest} />
        </span>
      ))}
    </span>
  );
}
