import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { SlayerMastersRequest, SlayerStatus } from "../api/types";
import { jobPercent } from "./usePolledJob";

/**
 * The "Slayer masters" search, kept outside React for the whole app session: computed once (the first time the tab
 * opens) and again only on request, so leaving the Combat sim and coming back neither loses nor repeats it. A search
 * still running keeps being polled while the screen is closed.
 */
interface SlayerJobState {
  status?: SlayerStatus;
  error?: string;
  starting: boolean;
}

let state: SlayerJobState = { starting: false };
let jobId: string | undefined;
let timer: number | undefined;
const listeners = new Set<() => void>();

function set(next: Partial<SlayerJobState>) {
  state = { ...state, ...next };
  for (const l of listeners) l();
}

function poll(id: string, delay: number) {
  timer = window.setTimeout(async () => {
    if (jobId !== id) return;
    try {
      const s = await api.combatSlayerStatus(id);
      if (jobId !== id) return;
      set({ status: s });
      if (!s.finished) poll(id, 500);
    } catch (e) {
      if (jobId === id) set({ error: e instanceof Error ? e.message : "Lost the search" });
    }
  }, delay);
}

async function start(req: SlayerMastersRequest) {
  if (timer !== undefined) window.clearTimeout(timer);
  jobId = undefined;
  set({ status: undefined, error: undefined, starting: true });
  try {
    const s = await api.combatSlayerStart(req);
    jobId = s.jobId;
    set({ status: s });
    if (!s.finished) poll(s.jobId, 200);
  } catch (e) {
    set({ error: e instanceof Error ? e.message : "Failed" });
  } finally {
    set({ starting: false });
  }
}

async function cancel() {
  if (jobId) await api.combatSlayerCancel(jobId).catch(() => undefined);
}

function subscribe(l: () => void) {
  listeners.add(l);
  return () => listeners.delete(l);
}

export function useSlayerJob() {
  const s = useSyncExternalStore(subscribe, () => state);
  const busy = s.starting || (!!s.status && !s.status.finished);
  /** Never started in this session (the tab starts it on first open). */
  const fresh = !s.starting && !s.status && !s.error;
  return { status: s.status, error: s.error, busy, fresh, start, cancel };
}

export type SlayerJob = ReturnType<typeof useSlayerJob>;

export function slayerFraction(s: SlayerStatus): number {
  return s.finished ? 1 : s.total > 0 ? s.done / s.total : 0;
}

export function slayerBadge(job: SlayerJob): string | undefined {
  if (job.busy && job.status) return jobPercent(slayerFraction(job.status));
  return job.status?.finished && !job.status.error ? String(job.status.masters.length) : undefined;
}
