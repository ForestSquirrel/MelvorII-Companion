// SPDX-License-Identifier: MIT
import { useState } from "react";
import { api } from "../api/client";
import type { TrainRequest, TrainStatus } from "../api/types";
import { jobPercent, usePolledJob, type JobEndpoints } from "./usePolledJob";

const TRAIN: JobEndpoints<TrainRequest, TrainStatus> = { start: api.combatTrainStart, status: api.combatTrainStatus, cancel: api.combatTrainCancel };

/**
 * The training search's state, kept by the screen so a running search (and its options) survive switching tabs:
 * start (a new one cancels the running one), poll until it finishes, cancel.
 */
export function useTrainingJob() {
  const [skills, setSkills] = useState<string[]>(["MelvorBase:Attack"]);
  const [scope, setScope] = useState<"owned" | "reachable">("owned");
  const [includeRare, setIncludeRare] = useState(false);
  const { status, error, busy, start, cancel } = usePolledJob(TRAIN);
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
  if (job.busy && job.status) return jobPercent(trainingFraction(job.status));
  return job.status?.finished && !job.status.error ? String(job.status.spots.length) : undefined;
}
