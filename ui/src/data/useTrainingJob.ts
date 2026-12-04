import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "../api/client";
import type { TrainRequest, TrainStatus } from "../api/types";

/**
 * The training search's state, kept by the screen so a running search (and its options) survive switching tabs:
 * start (a new one cancels the running one), poll every 300 ms until it finishes, cancel.
 */
export function useTrainingJob() {
  const [skills, setSkills] = useState<string[]>(["MelvorBase:Attack"]);
  const [scope, setScope] = useState<"owned" | "reachable">("owned");
  const [includeRare, setIncludeRare] = useState(false);
  const [status, setStatus] = useState<TrainStatus>();
  const [error, setError] = useState<string>();
  const timer = useRef<number>(undefined);
  const jobId = useRef<string>(undefined);

  const stopPolling = () => {
    if (timer.current !== undefined) window.clearTimeout(timer.current);
    timer.current = undefined;
  };
  useEffect(() => stopPolling, []);

  const poll = useCallback((id: string) => {
    timer.current = window.setTimeout(async () => {
      if (jobId.current !== id) return;
      try {
        const s = await api.combatTrainStatus(id);
        if (jobId.current !== id) return;
        setStatus(s);
        if (!s.finished) poll(id);
      } catch (e) {
        setError(e instanceof Error ? e.message : "Lost the search");
      }
    }, 300);
  }, []);

  const start = async (req: TrainRequest) => {
    stopPolling();
    setError(undefined);
    setStatus(undefined);
    try {
      const s = await api.combatTrainStart(req);
      jobId.current = s.jobId;
      setStatus(s);
      poll(s.jobId);
    } catch (e) {
      jobId.current = undefined;
      setError(e instanceof Error ? e.message : "Search failed");
    }
  };

  const cancel = async () => {
    if (jobId.current) await api.combatTrainCancel(jobId.current).catch(() => undefined);
  };

  const busy = !!status && !status.finished;
  return { skills, setSkills, scope, setScope, includeRare, setIncludeRare, status, error, busy, start, cancel };
}

export type TrainingJob = ReturnType<typeof useTrainingJob>;

/** Share of the whole search done: screening is about two thirds of the time, simulating the rest. */
export function trainingFraction(s: TrainStatus): number {
  if (s.finished) return 1;
  const part = s.total > 0 ? s.done / s.total : 0;
  return s.phase === "screening" ? 0.65 * part : s.phase === "simulating" ? 0.65 + 0.35 * part : 0;
}

export function trainingBadge(job: TrainingJob): string | undefined {
  if (job.busy && job.status) return `${Math.round(trainingFraction(job.status) * 100)} %`;
  return job.status?.finished && !job.status.error ? String(job.status.spots.length) : undefined;
}
