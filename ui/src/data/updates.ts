// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { UpdateInfo } from "../api/types";

const CHECK_KEY = "melvor-calc.checkUpdates";
/** The host caches GitHub's answer for 6 h too; this only picks up a release made while the app stays open. */
const RECHECK_MS = 6 * 60 * 60 * 1000;

/** "Check for updates" setting: on unless turned off. Off means the app never contacts GitHub. */
export function loadCheckUpdates(): boolean {
  try {
    return localStorage.getItem(CHECK_KEY) !== "0";
  } catch {
    return true;
  }
}

export function saveCheckUpdates(on: boolean) {
  try {
    localStorage.setItem(CHECK_KEY, on ? "1" : "0");
  } catch {
    /* storage unavailable: applies for this session */
  }
}

/** The latest update check while `enabled`; undefined when off, not checked yet, or the check failed to load. */
export function useUpdateCheck(enabled: boolean): UpdateInfo | undefined {
  const [info, setInfo] = useState<UpdateInfo>();
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const check = (force: boolean) =>
      api
        .update(force)
        .then((i) => live && setInfo(i))
        .catch(() => undefined);
    // Turned on (or app start): ask now; the host answers from its cache when it has asked recently.
    void check(false);
    const t = window.setInterval(() => void check(false), RECHECK_MS);
    return () => {
      live = false;
      window.clearInterval(t);
    };
  }, [enabled]);
  return enabled ? info : undefined;
}
