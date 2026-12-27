// SPDX-License-Identifier: MIT
import { useCallback, useEffect, useState } from "react";
import { api } from "../api/client";
import type { GamePaths } from "../api/types";

export interface GamePathsScreenProps {
  /**
   * Setup mode: the game wasn't found (or its data can't be read) at startup, so this screen is all the app shows.
   * The host's explanation.
   */
  problem?: string;
  /** Present when opened from inside the app; absent in setup mode. */
  onClose?: () => void;
  /** Called after the folders were saved (the save list may have changed). */
  onSaved?: () => void;
}

/**
 * Game & save folders: where the app reads the game data and the saves. Each is found automatically unless the
 * player sets their own; a new save folder applies at once, a new game folder after a restart.
 */
export function GamePathsScreen({
  problem,
  onClose,
  onSaved,
}: GamePathsScreenProps) {
  const [paths, setPaths] = useState<GamePaths | null>(null);
  const [game, setGame] = useState("");
  const [saves, setSaves] = useState("");
  const [loadError, setLoadError] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [restarting, setRestarting] = useState(false);
  const [savedOnce, setSavedOnce] = useState(false);
  const setup = problem !== undefined;

  const apply = useCallback((p: GamePaths) => {
    setPaths(p);
    setGame(p.gameDirCustom ?? "");
    setSaves(p.saveDirCustom ?? "");
  }, []);

  useEffect(() => {
    api
      .paths()
      .then(apply)
      .catch((e: unknown) =>
        setLoadError(
          e instanceof Error ? e.message : "Could not read the folder settings",
        ),
      );
  }, [apply]);

  const dirty =
    paths !== null &&
    (game.trim() !== (paths.gameDirCustom ?? "") ||
      saves.trim() !== (paths.saveDirCustom ?? ""));

  async function save() {
    setBusy(true);
    setError(null);
    try {
      apply(
        await api.setPaths({
          gameDir: game.trim() || null,
          saveDir: saves.trim() || null,
        }),
      );
      setSavedOnce(true);
      onSaved?.();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : "Could not save the folders");
    } finally {
      setBusy(false);
    }
  }

  async function browse(kind: "game" | "saves") {
    setError(null);
    const current =
      kind === "game"
        ? game.trim() || paths?.gameDir
        : saves.trim() || paths?.saveDir;
    try {
      const picked = await api.browseFolder(kind, current || undefined);
      if (picked.path) (kind === "game" ? setGame : setSaves)(picked.path);
    } catch (e: unknown) {
      setError(
        e instanceof Error ? e.message : "Could not open the folder picker",
      );
    }
  }

  async function restart() {
    setRestarting(true);
    setError(null);
    try {
      await api.restart();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : "Could not restart");
      setRestarting(false);
    }
  }

  return (
    <div
      className={
        setup ? "save-select save-select--startup paths" : "save-select paths"
      }
    >
      <header className="save-select-head">
        <div>
          <h1 className="screen-title">
            {setup ? "Where is Melvor Idle 2?" : "Game & save folders"}
          </h1>
          <p className="screen-subtitle">
            {setup
              ? "The tool couldn't work out where to look for the game. Set the folders below, then restart the tool."
              : "Where the tool reads the game data and your saves. Leave a field empty to find it automatically."}
          </p>
        </div>
        {onClose ? (
          <div className="save-select-actions">
            <button type="button" className="btn" onClick={onClose}>
              Close
            </button>
          </div>
        ) : null}
      </header>

      {problem ? <div className="save-select-error">{problem}</div> : null}
      {loadError ? <div className="save-select-error">{loadError}</div> : null}

      {paths ? (
        <>
          <div data-help="paths.game">
            <PathField
              label="Game folder"
              hint={
                <>
                  The install folder, the one containing{" "}
                  <code>Melvor2.exe</code>. In Steam: right-click Melvor Idle 2
                  → Manage → Browse local files.
                </>
              }
              value={game}
              onChange={setGame}
              placeholder={
                paths.gameDirDetected
                  ? `Automatic: ${paths.gameDirDetected}`
                  : "Automatic: not found"
              }
              canBrowse={paths.canBrowse}
              onBrowse={() => void browse("game")}
              status={
                paths.gameDirInUse ? (
                  <>
                    In use: <code>{paths.gameDirInUse}</code>
                  </>
                ) : paths.gameDirFound ? (
                  <span className="chip chip--good">Game found</span>
                ) : (
                  <span className="chip chip--bad">Game not found</span>
                )
              }
            />
          </div>
          <div data-help="paths.saves">
            <PathField
              label="Save folder"
              hint={
                <>
                  Usually{" "}
                  <code>%APPDATA%\Games By Malcs\Melvor Idle 2\steam</code>.
                  That folder, a SteamID folder under it or a <code>saves</code>{" "}
                  folder all work.
                </>
              }
              value={saves}
              onChange={setSaves}
              placeholder={`Automatic: ${paths.saveDirDefault}`}
              canBrowse={paths.canBrowse}
              onBrowse={() => void browse("saves")}
              status={
                paths.saveCount > 0 ? (
                  <span className="chip chip--good">
                    {paths.saveCount} {paths.saveCount === 1 ? "save" : "saves"}{" "}
                    found
                  </span>
                ) : (
                  <span className="chip chip--warn">No saves found here</span>
                )
              }
            />
          </div>

          {error ? <div className="save-select-error">{error}</div> : null}

          <div className="paths-actions">
            <button
              type="button"
              className="btn btn--primary"
              data-help="paths.apply"
              disabled={busy || restarting || !dirty}
              onClick={() => void save()}
            >
              {busy ? "Saving…" : "Save folders"}
            </button>
            {savedOnce && !dirty && !paths.restartNeeded ? (
              <span className="paths-note">Saved.</span>
            ) : null}
          </div>

          {paths.restartNeeded && !dirty ? (
            <div className="paths-restart" role="status">
              <span>
                {setup
                  ? "The game folder is set. Restart the tool to load the game data."
                  : "The game folder changed. Restart the tool to load the game data from it."}
              </span>
              {paths.canRestart ? (
                <button
                  type="button"
                  className="btn btn--primary"
                  data-help="paths.restart"
                  disabled={restarting}
                  onClick={() => void restart()}
                >
                  {restarting ? "Restarting…" : "Restart now"}
                </button>
              ) : (
                <span className="paths-note">
                  Close the tool and start it again.
                </span>
              )}
            </div>
          ) : null}
        </>
      ) : loadError ? null : (
        <div className="save-select-empty">Reading the folder settings…</div>
      )}
    </div>
  );
}

interface PathFieldProps {
  label: string;
  hint: React.ReactNode;
  value: string;
  onChange: (v: string) => void;
  placeholder: string;
  canBrowse: boolean;
  onBrowse: () => void;
  status: React.ReactNode;
}

function PathField({
  label,
  hint,
  value,
  onChange,
  placeholder,
  canBrowse,
  onBrowse,
  status,
}: PathFieldProps) {
  return (
    <section className="paths-field">
      <div className="paths-field-head">
        <span className="paths-field-label">{label}</span>
        <span className="paths-field-status">{status}</span>
      </div>
      <div className="paths-field-row">
        <input
          className="input paths-input"
          type="text"
          spellCheck={false}
          value={value}
          placeholder={placeholder}
          aria-label={label}
          onChange={(e) => onChange(e.target.value)}
        />
        {canBrowse ? (
          <button
            type="button"
            className="btn"
            data-help="paths.browse"
            onClick={onBrowse}
          >
            Browse…
          </button>
        ) : null}
        <button
          type="button"
          className="btn btn--ghost"
          data-help="paths.auto"
          disabled={value === ""}
          onClick={() => onChange("")}
        >
          Automatic
        </button>
      </div>
      <p className="paths-field-hint">{hint}</p>
    </section>
  );
}
