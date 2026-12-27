// SPDX-License-Identifier: MIT
import { FloatingPortal, autoUpdate, flip, offset, shift, useDismiss, useFloating, useInteractions } from "@floating-ui/react";
import { useEffect, useRef, useState, type MouseEvent } from "react";
import type { PlanGoal } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { addGoalTab, addTargets, planTabs, usePlan } from "../data/planStore";
import { tabName } from "../screens/plannerLogic";

export interface AddToPlanButtonProps {
  /** The goals to add, or a function giving them (e.g. fetched from the host when clicked). */
  goals: PlanGoal[] | (() => PlanGoal[] | Promise<PlanGoal[]>);
  label?: string;
  title?: string;
}

/**
 * "+ Plan": drops goals into the Planner from any tab. With goals already planned it asks where: a new goal (tab), or
 * targets of an existing one. Shows "✓ Added" for a moment; Shift+click adds a new goal at once and opens the Planner.
 */
export function AddToPlanButton({ goals, label = "+ Plan", title }: AddToPlanButtonProps) {
  const nav = useNavigation();
  const plan = usePlan();
  const { lookup } = useGameData();
  const [state, setState] = useState<"idle" | "busy" | "added" | "failed">("idle");
  const [open, setOpen] = useState(false);
  const timer = useRef<number>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);
  const { refs, floatingStyles, context } = useFloating({
    open,
    onOpenChange: setOpen,
    placement: "bottom-end",
    whileElementsMounted: autoUpdate,
    middleware: [offset(6), flip({ padding: 10 }), shift({ padding: 10 })],
  });
  const { getFloatingProps } = useInteractions([useDismiss(context)]);
  const tabs = planTabs(plan.goals, plan.meta).filter((t) => !t.meta.done);

  const add = async (where: string | undefined, openPlanner: boolean) => {
    setOpen(false);
    setState("busy");
    try {
      const list = typeof goals === "function" ? await goals() : goals;
      if (where) addTargets(where, list);
      else addGoalTab(list);
      setState("added");
      if (openPlanner) nav.openPlanner();
    } catch {
      setState("failed");
    }
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setState("idle"), 1600);
  };

  const onClick = (e: MouseEvent) => {
    e.preventDefault();
    e.stopPropagation();
    if (e.shiftKey || tabs.length === 0) void add(undefined, e.shiftKey);
    else setOpen((o) => !o);
  };

  return (
    <>
      <button
        ref={refs.setReference}
        type="button"
        className={`btn btn--ghost btn--small plan-add${state === "added" ? " plan-add--added" : ""}`}
        data-help="addToPlan"
        title={`${title ?? "Add to the Planner"} (Shift+click: add as a new goal and open the Planner)`}
        disabled={state === "busy"}
        aria-expanded={open}
        onClick={onClick}
      >
        {state === "added" ? "✓ Added" : state === "failed" ? "Failed" : state === "busy" ? "…" : label}
      </button>
      {open ? (
        <FloatingPortal>
          <div
            ref={refs.setFloating}
            style={floatingStyles}
            className="planner-pop-panel plan-add-menu"
            role="menu"
            {...getFloatingProps({ onClick: (e) => e.stopPropagation() })}
          >
            <button type="button" className="planner-pop-item" onClick={() => void add(undefined, false)}>
              New goal
            </button>
            <div className="planner-pop-sep" />
            <span className="planner-pop-hint">Add as targets of:</span>
            {tabs.map((t) => (
              <button key={t.id} type="button" className="planner-pop-item plan-add-target" onClick={() => void add(t.id, false)}>
                <span className="planner-dot" style={{ background: t.meta.color, width: 9, height: 9 }} aria-hidden="true" />
                <span>{tabName(t, [], lookup)}</span>
              </button>
            ))}
          </div>
        </FloatingPortal>
      ) : null}
    </>
  );
}
