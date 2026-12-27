// SPDX-License-Identifier: MIT
import type { SyncStatus } from "../api/types";

const LABELS: Record<SyncStatus["state"], string> = {
  noSave: "No save",
  selectSave: "Choose save",
  synced: "Synced",
  reading: "Reading",
  error: "Error",
  setup: "Setup",
};

function badgeTitle(status: SyncStatus): string {
  const parts: string[] = [`State: ${LABELS[status.state]}`];
  if (status.characterName) parts.push(`Character: ${status.characterName}`);
  if (status.saveReadAt) parts.push(`Save read: ${new Date(status.saveReadAt).toLocaleString()}`);
  if (status.message) parts.push(status.message);
  return parts.join("\n");
}

export interface SyncStatusBadgeProps {
  status: SyncStatus;
  /** Opens the save picker. */
  onClick?: () => void;
}

/** Save/game-version badge in the top bar. Each state has its own colour. */
export function SyncStatusBadge({ status, onClick }: SyncStatusBadgeProps) {
  return (
    <button
      type="button"
      className={`sync-badge sync-badge--${status.state}`}
      title={`${badgeTitle(status)}\nClick to switch save`}
      aria-label={`Game version ${status.gameVersion}, ${LABELS[status.state]}. Switch save`}
      onClick={onClick}
    >
      <span className="sync-badge-dot" aria-hidden="true" />
      <span className="sync-badge-state">{LABELS[status.state]}</span>
      <span className="sync-badge-divider" aria-hidden="true" />
      <span className="sync-badge-version">v{status.gameVersion}</span>
      {status.characterName ? (
        <span className="sync-badge-character">{status.characterName}</span>
      ) : (
        <span className="sync-badge-character sync-badge-character--empty">no character</span>
      )}
      <span className="sync-badge-switch" aria-hidden="true">
        ⇄
      </span>
    </button>
  );
}
