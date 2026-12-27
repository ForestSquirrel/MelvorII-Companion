// SPDX-License-Identifier: MIT
import type { ReactNode } from "react";

/** A running background job's bar (Simulation, Best loadouts, Training): share done and what it is doing. */
export function JobProgress({ fraction, children }: { fraction: number; children: ReactNode }) {
  const pct = Math.max(0, Math.min(1, fraction)) * 100;
  return (
    <div className="pets-progress csim-job-progress" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(pct)}>
      <div className="pets-progress-bar">
        <div className="pets-progress-fill" style={{ width: `${pct.toFixed(1)}%` }} />
      </div>
      <span className="pets-progress-label">{children}</span>
    </div>
  );
}
