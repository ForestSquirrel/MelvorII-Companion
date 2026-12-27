// SPDX-License-Identifier: MIT
import { useState } from "react";
import type { ReactNode } from "react";
import {
  FloatingPortal,
  autoUpdate,
  flip,
  offset,
  shift,
  useDismiss,
  useFloating,
  useFocus,
  useHover,
  useInteractions,
  useRole,
} from "@floating-ui/react";
import type { Placement } from "@floating-ui/react";

export interface RichTooltipProps {
  content: ReactNode;
  children: ReactNode;
  placement?: Placement;
  /** Hover delay in ms before the tooltip opens. */
  hoverDelay?: number;
  /** Extra class for the reference wrapper. */
  className?: string;
}

/**
 * Portal-rendered hover/focus tooltip built on Floating UI. Wraps any trigger
 * and keeps the floating card inside the viewport.
 */
export function RichTooltip({
  content,
  children,
  placement = "top",
  hoverDelay = 140,
  className,
}: RichTooltipProps) {
  const [open, setOpen] = useState(false);

  const { refs, floatingStyles, context } = useFloating({
    open,
    onOpenChange: setOpen,
    placement,
    whileElementsMounted: autoUpdate,
    middleware: [offset(8), flip({ padding: 10 }), shift({ padding: 10 })],
  });

  const hover = useHover(context, {
    delay: { open: hoverDelay, close: 80 },
    move: false,
  });
  const focus = useFocus(context);
  const dismiss = useDismiss(context);
  const role = useRole(context, { role: "tooltip" });
  const { getReferenceProps, getFloatingProps } = useInteractions([hover, focus, dismiss, role]);

  return (
    <>
      <span
        ref={refs.setReference}
        className={className ? `tooltip-trigger ${className}` : "tooltip-trigger"}
        {...getReferenceProps()}
      >
        {children}
      </span>
      {open ? (
        <FloatingPortal>
          <div
            ref={refs.setFloating}
            style={floatingStyles}
            className="tooltip-card"
            {...getFloatingProps()}
          >
            {content}
          </div>
        </FloatingPortal>
      ) : null}
    </>
  );
}
