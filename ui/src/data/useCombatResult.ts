// SPDX-License-Identifier: MIT
import { useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { CombatRequest, CombatResult, JobStatus } from "../api/types";
import { combatRequestOf, useCombatLoadout } from "./combatLoadout";
import { usePolledJob, type JobEndpoints } from "./usePolledJob";

export interface CombatResultState {
  result?: CombatResult;
  error?: string;
  /** True while a fight against every enemy is recomputed after a loadout change. */
  loading: boolean;
  /** The running recompute's fights done, of all enemies (0 before it starts). */
  done: number;
  total: number;
  fraction: number;
}

const ALL_JOB: JobEndpoints<CombatRequest, JobStatus<CombatResult>> = {
  start: api.combatAllStart,
  status: api.combatAllStatus,
  cancel: api.combatAllCancel,
};

/**
 * The fight against every enemy for the shared combat loadout: stats the gear gives (with effects like
 * "chance to inflict Bleed on hit") and one tick-by-tick fight per enemy, run as a host job with progress.
 * Computed only while `active` (the All enemies tab is open): on opening it if the loadout or save changed since
 * the last run, and on each change while it stays open. Changes made while it is closed cost nothing; closing it
 * mid-run cancels the run, which is redone on reopening.
 */
export function useCombatResult(
  version: string,
  active: boolean,
): CombatResultState {
  const lo = useCombatLoadout();
  const job = usePolledJob(ALL_JOB);
  const [result, setResult] = useState<CombatResult>();
  const [error, setError] = useState<string>();
  const [loading, setLoading] = useState(false);
  const request = useMemo(() => combatRequestOf(lo), [lo]);
  const requestKey = JSON.stringify(request);
  const key = requestKey + version;
  const lastJson = useRef<string | undefined>(undefined);
  /** The key and request of the last run that finished: reopening the tab with nothing changed reuses it. */
  const doneKey = useRef<string | undefined>(undefined);
  const doneRequest = useRef<string | undefined>(undefined);
  /** The key and request of the run in flight. */
  const runKey = useRef<string | undefined>(undefined);
  const runRequest = useRef<string | undefined>(undefined);
  const wasActive = useRef(false);
  /** A start is waiting out the debounce: a run that finishes meanwhile must not clear `loading`. */
  const pending = useRef(false);
  const jobRef = useRef(job);
  jobRef.current = job;

  useEffect(() => {
    const justOpened = active && !wasActive.current;
    wasActive.current = active;
    if (!active) {
      if (runKey.current !== undefined) jobRef.current.reset();
      runKey.current = undefined;
      setLoading(false);
      return;
    }
    if (doneKey.current === key || runKey.current === key) return;
    // Dim only when the question changed (gear, stance…); a new save read refreshes quietly.
    const userChange = doneRequest.current !== requestKey;
    if (userChange) setLoading(true);
    pending.current = true;
    // Debounced while open: dragging gear around fires many changes. On opening the tab, run at once.
    const t = setTimeout(
      () => {
        pending.current = false;
        runKey.current = key;
        runRequest.current = requestKey;
        void jobRef.current.start(request);
      },
      userChange && !justOpened ? 250 : 0,
    );
    return () => {
      clearTimeout(t);
      pending.current = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, active]);

  const status = job.status;
  useEffect(() => {
    if (job.error) {
      runKey.current = undefined;
      setError(job.error);
      setLoading(false);
      return;
    }
    if (!status?.finished) return;
    if (status.result) {
      // Skip the re-render when nothing changed (the save was re-read but the numbers are the same).
      const json = JSON.stringify({ ...status.result, computeMs: 0 });
      if (json !== lastJson.current) {
        lastJson.current = json;
        setResult(status.result);
      }
      doneKey.current = runKey.current;
      doneRequest.current = runRequest.current;
      setError(undefined);
    } else if (status.error) {
      setError(status.error);
    }
    runKey.current = undefined;
    if (!pending.current) setLoading(false);
  }, [status, job.error]);

  const running = status && !status.finished ? status : undefined;
  return {
    result,
    error,
    loading,
    done: running?.done ?? 0,
    total: running?.total ?? 0,
    fraction: running?.fraction ?? 0,
  };
}
