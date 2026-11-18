import { useMemo, useState } from "react";
import { api } from "../api/client";
import type { Quest } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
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

  const list = quests.value ?? [];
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
    <div className="screen quests-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Quests</h1>
          <p className="screen-subtitle">
            Every quest and its steps in order, with what each step needs. Claimed quests are dimmed.
          </p>
        </div>
        <label className="toggle">
          <input type="checkbox" checked={hideDone} onChange={(e) => setHideDone(e.target.checked)} />
          Hide completed
        </label>
      </header>

      <div className="quests-scroll">
        {categories.map((cat) => (
          <section className="quest-category" key={cat.name}>
            <h2 className="section-heading">
              {cat.name} <span className="quest-count">{cat.items.length}</span>
            </h2>
            <div className="quest-list">
              {cat.items.map((q) => (
                <QuestCard key={q.id} q={q} open={open === q.id} onToggle={() => setOpen(open === q.id ? undefined : q.id)} />
              ))}
            </div>
          </section>
        ))}
      </div>
    </div>
  );
}

function QuestCard({ q, open, onToggle }: { q: Quest; open: boolean; onToggle: () => void }) {
  const done = q.state === "Claimed";
  return (
    <div className={["quest-card", done ? "quest-card--done" : "", open ? "quest-card--open" : ""].filter(Boolean).join(" ")}>
      <button type="button" className="quest-card-head" onClick={onToggle}>
        <ItemIcon icon={q.icon ?? "Assets/Icons/Quests.png"} name={q.name} size={26} />
        <span className="quest-card-name">
          <span className="quest-title">{q.name}</span>
          <span className="quest-state">
            {STATE_LABEL[q.state]}
            {q.completable && q.state !== "Claimed" ? <span className="quest-tag quest-tag--ready">can complete</span> : null}
            {!q.completable && q.state !== "Claimed" && q.blocker ? <span className="quest-tag quest-tag--blocked">{q.blocker}</span> : null}
          </span>
        </span>
        <span className="quest-caret">{open ? "▾" : "▸"}</span>
      </button>
      {open ? (
        <div className="quest-card-body">
          {q.description ? <p className="quest-description">{q.description}</p> : null}
          {q.requirement ? <p className="quest-req">Requires: {q.requirement}</p> : null}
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
                      <li key={j}>{g}</li>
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
