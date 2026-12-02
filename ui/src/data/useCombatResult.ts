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
 * "chance to inflict Bleed on hit") and one tick-by-tick fight per enemy. Recomputed when the loadout changes.
 */
export function useCombatResult(version: string): CombatResultState {
  const lo = useCombatLoadout();
  const [result, setResult] = useState<CombatResult>();
  const [error, setError] = useState<string>();
  const [loading, setLoading] = useState(false);
  const request = useMemo(() => combatRequestOf(lo), [lo]);
  const requestKey = JSON.stringify(request);
  const key = requestKey + version;
  const lastJson = useRef<string | undefined>(undefined);
  const lastRequest = useRef<string | undefined>(undefined);

  useEffect(() => {
    let cancelled = false;
    // Dim only when the question changed (gear, stance…); a new save read refreshes quietly.
    const userChange = lastRequest.current !== requestKey;
    lastRequest.current = requestKey;
    if (userChange) setLoading(true);
    // Debounced: dragging gear around fires many changes.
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
          })
          .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : "Failed"))
          .finally(() => !cancelled && setLoading(false));
      },
      userChange ? 250 : 0,
    );
    return () => {
      cancelled = true;
      clearTimeout(t);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);

  return { result, error, loading };
}
