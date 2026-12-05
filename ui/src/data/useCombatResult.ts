import { useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { CombatResult } from "../api/types";
import { combatRequestOf, useCombatLoadout } from "./combatLoadout";

export interface CombatResultState {
  result?: CombatResult;
  error?: string;
  /** True while a fight against every enemy is recomputed after a loadout change. */
  loading: boolean;
}

/**
 * The fight against every enemy for the shared combat loadout: stats the gear gives (with effects like
 * "chance to inflict Bleed on hit") and one tick-by-tick fight per enemy. Computed only while `active` (the
 * All enemies tab is open): on opening it if the loadout or save changed since the last run, and on each change
 * while it stays open. Changes made while it is closed cost nothing.
 */
export function useCombatResult(version: string, active: boolean): CombatResultState {
  const lo = useCombatLoadout();
  const [result, setResult] = useState<CombatResult>();
  const [error, setError] = useState<string>();
  const [loading, setLoading] = useState(false);
  const request = useMemo(() => combatRequestOf(lo), [lo]);
  const requestKey = JSON.stringify(request);
  const key = requestKey + version;
  const lastJson = useRef<string | undefined>(undefined);
  /** The request of the last run that finished, to tell a gear change from a quiet save re-read. */
  const doneRequest = useRef<string | undefined>(undefined);
  /** The key of the last run that finished: reopening the tab with nothing changed reuses it. */
  const doneKey = useRef<string | undefined>(undefined);
  const wasActive = useRef(false);

  useEffect(() => {
    const justOpened = active && !wasActive.current;
    wasActive.current = active;
    if (!active) {
      // A run cut short by closing the tab is redone when it reopens.
      setLoading(false);
      return;
    }
    if (doneKey.current === key) return;
    let cancelled = false;
    // Dim only when the question changed (gear, stance…); a new save read refreshes quietly.
    const userChange = doneRequest.current !== requestKey;
    if (userChange) setLoading(true);
    // Debounced while open: dragging gear around fires many changes. On opening the tab, run at once.
    const t = setTimeout(
      () => {
        api
          .combat(request)
          .then((r) => {
            if (cancelled) return;
            // Skip the re-render when nothing changed (the save was re-read but the numbers are the same).
            const json = JSON.stringify({ ...r, computeMs: 0 });
            if (json !== lastJson.current) {
              lastJson.current = json;
              setResult(r);
            }
            setError(undefined);
            doneKey.current = key;
            doneRequest.current = requestKey;
          })
          .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : "Failed"))
          .finally(() => !cancelled && setLoading(false));
      },
      userChange && !justOpened ? 250 : 0,
    );
    return () => {
      cancelled = true;
      clearTimeout(t);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, active]);

  return { result, error, loading };
}
