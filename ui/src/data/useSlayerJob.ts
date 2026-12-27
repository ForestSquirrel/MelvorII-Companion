// SPDX-License-Identifier: MIT
import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { SlayerMasterRequest, SlayerStatus } from "../api/types";

/**
 * The "Slayer masters" searches, one per master, kept outside React for the whole app session: a master's loadouts stay
 * found when you leave the Combat sim and come back, and a search still running keeps being polled meanwhile. Several
 * masters can search at once; starting one again restarts it.
 */
export interface SlayerSearch {
  status?: SlayerStatus;
  error?: string;
  starting: boolean;
}

let searches: Record<string, SlayerSearch> = {};
const jobIds: Record<string, string | undefined> = {};
const listeners = new Set<() => void>();

function set(master: string, next: Partial<SlayerSearch>) {
  const prev: SlayerSearch = searches[master] ?? { starting: false };
  searches = { ...searches, [master]: { ...prev, ...next } };
  for (const l of listeners) l();
}

function poll(master: string, id: string, delay: number) {
  window.setTimeout(async () => {
    if (jobIds[master] !== id) return;
    try {
      const s = await api.combatSlayerStatus(id);
      if (jobIds[master] !== id) return;
      set(master, { status: s });
      if (!s.finished) poll(master, id, 500);
    } catch (e) {
      if (jobIds[master] === id) set(master, { error: e instanceof Error ? e.message : "Lost the search" });
    }
  }, delay);
}

async function start(req: SlayerMasterRequest) {
  const master = req.master;
  jobIds[master] = undefined;
  set(master, { status: undefined, error: undefined, starting: true });
  try {
    const s = await api.combatSlayerStart(req);
    jobIds[master] = s.jobId;
    set(master, { status: s });
    if (!s.finished) poll(master, s.jobId, 200);
  } catch (e) {
    set(master, { error: e instanceof Error ? e.message : "Failed" });
  } finally {
    set(master, { starting: false });
  }
}

async function cancel(master: string) {
  const id = jobIds[master];
  if (id) await api.combatSlayerCancel(id).catch(() => undefined);
}

function subscribe(l: () => void) {
  listeners.add(l);
  return () => listeners.delete(l);
}

export function useSlayerJobs() {
  const all = useSyncExternalStore(subscribe, () => searches);
  return { searches: all, start, cancel };
}

export type SlayerJobs = ReturnType<typeof useSlayerJobs>;

export function searchBusy(s: SlayerSearch | undefined): boolean {
  return !!s && (s.starting || (!!s.status && !s.status.finished));
}

export function slayerFraction(s: SlayerStatus): number {
  return s.finished ? 1 : s.total > 0 ? s.done / s.total : 0;
}

/** Tab badge: how many masters are searching right now. */
export function slayerBadge(jobs: SlayerJobs): string | undefined {
  const n = Object.values(jobs.searches).filter(searchBusy).length;
  return n > 0 ? `${n}…` : undefined;
}
