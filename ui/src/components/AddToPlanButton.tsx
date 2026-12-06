import { useEffect, useRef, useState, type MouseEvent } from "react";
import type { PlanGoal } from "../api/types";
import { useNavigation } from "../data/Navigation";
import { addGoals } from "../data/planStore";

export interface AddToPlanButtonProps {
  /** The goals to add, or a function giving them (e.g. fetched from the host when clicked). */
  goals: PlanGoal[] | (() => PlanGoal[] | Promise<PlanGoal[]>);
  label?: string;
  title?: string;
}

/**
 * "+ Plan": drops goals into the Planner from any tab. Shows "✓ Added" for a moment; Shift+click also opens the Planner.
 */
export function AddToPlanButton({ goals, label = "+ Plan", title }: AddToPlanButtonProps) {
  const nav = useNavigation();
  const [state, setState] = useState<"idle" | "busy" | "added" | "failed">("idle");
  const timer = useRef<number>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);

  const onClick = async (e: MouseEvent) => {
    e.preventDefault();
    e.stopPropagation();
    const open = e.shiftKey;
    setState("busy");
    try {
      const list = typeof goals === "function" ? await goals() : goals;
      addGoals(list);
      setState("added");
      if (open) nav.openPlanner();
    } catch {
      setState("failed");
    }
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setState("idle"), 1600);
  };

  return (
    <button
      type="button"
      className={`btn btn--ghost btn--small plan-add${state === "added" ? " plan-add--added" : ""}`}
      data-help="addToPlan"
      title={`${title ?? "Add to the Planner"} (Shift+click: add and open the Planner)`}
      disabled={state === "busy"}
      onClick={(e) => void onClick(e)}
    >
      {state === "added" ? "✓ Added" : state === "failed" ? "Failed" : state === "busy" ? "…" : label}
    </button>
  );
}
