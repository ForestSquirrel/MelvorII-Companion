import type { SyncStatus } from "../api/types";

const LABELS: Record<SyncStatus["state"], string> = {
  noSave: "No save",
  synced: "Synced",
  reading: "Reading",
  error: "Error",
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
}

/** Save/game-version badge in the top bar. Each state has its own colour. */
export function SyncStatusBadge({ status }: SyncStatusBadgeProps) {
  return (
    <div
      className={`sync-badge sync-badge--${status.state}`}
      title={badgeTitle(status)}
      aria-label={`Game version ${status.gameVersion}, ${LABELS[status.state]}`}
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
    </div>
  );
}
