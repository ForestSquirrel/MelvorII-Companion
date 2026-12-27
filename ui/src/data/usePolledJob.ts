// SPDX-License-Identifier: MIT
import { useCallback, useEffect, useRef, useState } from "react";

/** A host background job's endpoints: start one (a new one cancels the running one), read its status, cancel it. */
export interface JobEndpoints<Req, S> {
  start: (req: Req) => Promise<S>;
  status: (id: string) => Promise<S>;
  cancel: (id: string) => Promise<void>;
}

/**
 * A background job on the host (training spots, best loadout, combat simulation), kept by the screen so a running
 * one survives switching tabs: start, poll (soon after starting, then every 300 ms) until it finishes, cancel.
 * `endpoints` must be stable (module-level functions).
 */
export function usePolledJob<Req, S extends { jobId: string; finished: boolean }>(endpoints: JobEndpoints<Req, S>) {
  const [status, setStatus] = useState<S>();
  const [error, setError] = useState<string>();
  const [starting, setStarting] = useState(false);
  const timer = useRef<number>(undefined);
  const jobId = useRef<string>(undefined);

  const stopPolling = () => {
    if (timer.current !== undefined) window.clearTimeout(timer.current);
    timer.current = undefined;
  };
  useEffect(() => stopPolling, []);

  const poll = useCallback(
    (id: string, delay: number) => {
      timer.current = window.setTimeout(async () => {
        if (jobId.current !== id) return;
        try {
          const s = await endpoints.status(id);
          if (jobId.current !== id) return;
          setStatus(s);
          if (!s.finished) poll(id, 300);
        } catch (e) {
          if (jobId.current === id) setError(e instanceof Error ? e.message : "Lost the job");
        }
      }, delay);
    },
    [endpoints],
  );

  const start = async (req: Req) => {
    stopPolling();
    jobId.current = undefined;
    setError(undefined);
    setStatus(undefined);
    setStarting(true);
    try {
      const s = await endpoints.start(req);
      jobId.current = s.jobId;
      setStatus(s);
      if (!s.finished) poll(s.jobId, 80);
    } catch (e) {
      jobId.current = undefined;
      setError(e instanceof Error ? e.message : "Failed");
    } finally {
      setStarting(false);
    }
  };

  const cancel = async () => {
    if (jobId.current) await endpoints.cancel(jobId.current).catch(() => undefined);
  };

  /** Forget the job (cancelling it if it still runs), e.g. when its question changed. */
  const reset = () => {
    const id = jobId.current;
    stopPolling();
    jobId.current = undefined;
    setStatus(undefined);
    setError(undefined);
    if (id) void endpoints.cancel(id).catch(() => undefined);
  };

  const busy = starting || (!!status && !status.finished);
  return { status, error, busy, start, cancel, reset };
}

/** The tab badge for a running job: its percentage. */
export function jobPercent(fraction: number): string {
  return `${Math.round(Math.max(0, Math.min(1, fraction)) * 100)} %`;
}
