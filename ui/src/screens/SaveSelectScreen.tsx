// SPDX-License-Identifier: MIT
import { useCallback, useEffect, useState } from "react";
import type { SaveList, SaveSummary } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { formatNumber, formatRelativeTime } from "../lib/format";

export interface SaveSelectScreenProps {
  loadSaves: () => Promise<SaveList>;
  onSelect: (id: string) => Promise<void>;
  /** Present when switching from inside the app; absent on the startup screen (a choice is required). */
  onCancel?: () => void;
  /** Opens Game & save folders (absent without a host). */
  onOpenFolders?: () => void;
}

/** Pick which save (character) the tool syncs with. Shown at startup when it can't decide alone. */
export function SaveSelectScreen({ loadSaves, onSelect, onCancel, onOpenFolders }: SaveSelectScreenProps) {
  const [list, setList] = useState<SaveList | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [pending, setPending] = useState<string | null>(null);
  const [selectError, setSelectError] = useState<string | null>(null);

  const reload = useCallback(() => {
    setLoadError(null);
    loadSaves()
      .then(setList)
      .catch((e: unknown) => setLoadError(e instanceof Error ? e.message : "Could not list saves"));
  }, [loadSaves]);

  useEffect(reload, [reload]);

  async function choose(save: SaveSummary) {
    setPending(save.id);
    setSelectError(null);
    try {
      await onSelect(save.id);
    } catch (e: unknown) {
      setSelectError(e instanceof Error ? e.message : "Could not select that save");
    } finally {
      setPending(null);
    }
  }

  const saves = list?.saves ?? [];
  const startup = onCancel === undefined;

  return (
    <div className={startup ? "save-select save-select--startup" : "save-select"}>
      <header className="save-select-head">
        <div>
          <h1 className="screen-title">{startup ? "Choose a save to sync with" : "Switch save"}</h1>
          <p className="screen-subtitle">
            The tool reads this save (never writes it) and follows it while you play. Your choice is
            remembered for next time.
          </p>
        </div>
        <div className="save-select-actions">
          {onOpenFolders ? (
            <button type="button" className="btn btn--ghost" data-help="save.folders" onClick={onOpenFolders}>
              Save folder…
            </button>
          ) : null}
          <button type="button" className="btn btn--ghost" data-help="save.refresh" onClick={reload}>
            Refresh
          </button>
          {onCancel ? (
            <button type="button" className="btn" onClick={onCancel}>
              Cancel
            </button>
          ) : null}
        </div>
      </header>

      {loadError ? <div className="save-select-error">{loadError}</div> : null}
      {selectError ? <div className="save-select-error">{selectError}</div> : null}

      {list === null && !loadError ? <div className="save-select-empty">Looking for saves…</div> : null}
      {list !== null && saves.length === 0 ? (
        <div className="save-select-empty">
          <p>No save files found. Start Melvor Idle 2 once and create a character, then press Refresh.</p>
          {onOpenFolders ? (
            <p>
              Saves somewhere else?{" "}
              <button type="button" className="btn btn--small" onClick={onOpenFolders}>
                Set the save folder
              </button>
            </p>
          ) : null}
        </div>
      ) : null}

      <ul className="save-list">
        {saves.map((save) => (
          <li key={save.id}>
            <SaveCard
              save={save}
              current={save.id === list?.selectedId}
              busy={pending === save.id}
              disabled={pending !== null}
              onChoose={() => void choose(save)}
            />
          </li>
        ))}
      </ul>
    </div>
  );
}

interface SaveCardProps {
  save: SaveSummary;
  current: boolean;
  busy: boolean;
  disabled: boolean;
  onChoose: () => void;
}

function SaveCard({ save, current, busy, disabled, onChoose }: SaveCardProps) {
  const name = save.characterName ?? "Unreadable save";
  const broken = save.error !== undefined;
  const lastPlayed = save.savedAt ?? save.fileModifiedAt;

  return (
    <button
      type="button"
      className={["save-card", current ? "save-card--current" : "", broken ? "save-card--broken" : ""]
        .filter(Boolean)
        .join(" ")}
      onClick={onChoose}
      disabled={disabled || broken}
      aria-current={current ? "true" : undefined}
    >
      <ItemIcon name={name} size={44} />
      <span className="save-card-main">
        <span className="save-card-title">
          <span className="save-card-name">{name}</span>
          {save.gamemode ? <span className="chip">{save.gamemode}</span> : null}
          {save.isDemo ? <span className="chip chip--warn">Demo save</span> : null}
          {current ? <span className="chip chip--good">Currently synced</span> : null}
        </span>
        {broken ? (
          <span className="save-card-detail save-card-detail--bad">Can't read this save: {save.error}</span>
        ) : (
          <span className="save-card-detail">
            {save.activeSkill || save.activeAction ? (
              <span>
                {[save.activeSkill, save.activeAction].filter(Boolean).join(" · ")}
              </span>
            ) : null}
            <span>Last played {formatRelativeTime(lastPlayed)}</span>
          </span>
        )}
      </span>
      <span className="save-card-stats">
        {save.totalLevel !== undefined ? (
          <span className="save-card-stat">
            <span className="save-card-stat-value">{formatNumber(save.totalLevel)}</span>
            <span className="save-card-stat-label">Total level</span>
          </span>
        ) : null}
        {save.gp !== undefined ? (
          <span className="save-card-stat">
            <span className="save-card-stat-value">{formatNumber(save.gp)}</span>
            <span className="save-card-stat-label">GP</span>
          </span>
        ) : null}
      </span>
      <span className="save-card-cta">{busy ? "Loading…" : current ? "Keep" : "Sync this"}</span>
      <span className="save-card-id" title={save.id}>
        {save.id.slice(0, 8)}
      </span>
    </button>
  );
}
