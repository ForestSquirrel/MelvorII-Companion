// SPDX-License-Identifier: MIT
import { useId, useRef, type ReactNode } from "react";
import { setPlannerLayout, usePlannerLayout } from "../data/plannerLayout";

export function PlannerSidebar({ label, children }: { label: string; children: ReactNode }) {
  const { side } = usePlannerLayout();
  const id = useId();
  const panel = useRef<HTMLElement>(null);
  const action = (side ? "Collapse " : "Expand ") + label;
  return (
    <aside ref={panel} className={side ? "planner-sidebar" : "planner-sidebar is-collapsed"} aria-label={label}>
      <button type="button" className="planner-sidebar-tab" data-help="planner.side"
        aria-label={action} title={action} aria-expanded={side} aria-controls={id}
        onClick={() => {
          setPlannerLayout({ side: !side });
          // The expanded panel stacks below the route in smaller windows.
          requestAnimationFrame(() => panel.current?.scrollIntoView({ block: "nearest" }));
        }}>
        <span aria-hidden="true">{side ? "»" : "«"}</span>
        {!side && <span>{label}</span>}
      </button>
      <div className="planner-sidebar-body" id={id} hidden={!side}>{children}</div>
    </aside>
  );
}
