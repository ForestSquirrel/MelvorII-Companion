import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { UpdateInfo } from "../api/types";

/**
 * "A new version is available" strip under the top bar: dismiss (this session), open the releases page, or update
 * automatically after a confirmation (the app closes, a terminal window downloads and verifies the new exe, then
 * reopens it).
 */
export function UpdateBanner({ info }: { info: UpdateInfo }) {
  const [dismissed, setDismissed] = useState<string>();
  const [confirming, setConfirming] = useState(false);
  if (!info.available || !info.latest || dismissed === info.latest) return null;
  return (
    <div className="update-banner" role="status">
      <span className="update-banner-icon" aria-hidden="true">
        ⬆
      </span>
      <span className="update-banner-text">
        <strong>MelvorII Companion {info.latest}</strong> is available. You have {info.current}.
      </span>
      <span className="update-banner-actions">
        <button type="button" className="btn btn--ghost btn--small" onClick={() => setDismissed(info.latest)}>
          Dismiss
        </button>
        <a className="btn btn--small" href={info.releaseUrl} target="_blank" rel="noreferrer">
          Open releases page
        </a>
        <button
          type="button"
          className="btn btn--primary btn--small"
          disabled={!info.canAutoUpdate}
          title={info.canAutoUpdate ? undefined : "This release can't be verified for an automatic update: use the releases page."}
          onClick={() => setConfirming(true)}
        >
          Update automatically
        </button>
      </span>
      {confirming ? <ConfirmUpdate info={info} onClose={() => setConfirming(false)} /> : null}
    </div>
  );
}

function ConfirmUpdate({ info, onClose }: { info: UpdateInfo; onClose: () => void }) {
  const [state, setState] = useState<"idle" | "starting" | "started">("idle");
  const [error, setError] = useState<string>();
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && state === "idle" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose, state]);
  const start = async () => {
    setState("starting");
    setError(undefined);
    try {
      await api.updateApply();
      setState("started");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      setState("idle");
    }
  };
  return (
    <div className="modal-backdrop" onMouseDown={state === "idle" ? onClose : undefined}>
      <div
        className="modal update-modal"
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="update-modal-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <h2 className="panel-title" id="update-modal-title">
            Update to {info.latest}?
          </h2>
        </header>
        <div className="modal-body">
          {state === "started" ? (
            <p>Closing for the update. The updater window shows its progress and reopens the app when it's done.</p>
          ) : (
            <>
              <p>
                <strong>MelvorII Companion will close and restart.</strong> A terminal window will download {info.latest} from GitHub,
                check its SHA-256, replace this exe and open the new version.
              </p>
              <p className="sim-hint">
                The current exe is kept as <code>MelvorIICompanion.exe.old</code> until the new version starts, and put back if anything
                fails. Your game save is never touched.
              </p>
              {info.notes ? (
                <details className="update-notes">
                  <summary>What's new</summary>
                  <pre>{info.notes}</pre>
                </details>
              ) : null}
              {error ? <p className="update-error">{error}</p> : null}
            </>
          )}
        </div>
        {state === "started" ? null : (
          <footer className="update-modal-actions">
            <button type="button" className="btn btn--ghost" onClick={onClose} disabled={state !== "idle"}>
              Cancel
            </button>
            <button type="button" className="btn btn--primary" onClick={() => void start()} disabled={state !== "idle"}>
              {state === "starting" ? "Starting…" : "Update and restart"}
            </button>
          </footer>
        )}
      </div>
    </div>
  );
}

/** Sidebar footer: the app's version and the "Check for updates" switch. */
export function UpdateSettings({
  version,
  checkUpdates,
  onChange,
  info,
}: {
  version?: string;
  checkUpdates: boolean;
  onChange: (on: boolean) => void;
  info?: UpdateInfo;
}) {
  const dev = !version || version.endsWith("-dev") || version.startsWith("0.0.0");
  return (
    <div className="update-settings">
      <div className="update-settings-version">{version ? `Version ${dev ? "dev build" : version}` : null}</div>
      {dev ? null : (
        <label className="update-settings-check" title="Ask GitHub once in a while whether a newer release exists">
          <input type="checkbox" checked={checkUpdates} onChange={(e) => onChange(e.target.checked)} />
          Check for updates
        </label>
      )}
      {!dev && checkUpdates && info?.error ? <div className="update-settings-error">{info.error}</div> : null}
      {!dev && checkUpdates && info && !info.error && !info.available ? (
        <div className="update-settings-ok">Up to date</div>
      ) : null}
    </div>
  );
}
