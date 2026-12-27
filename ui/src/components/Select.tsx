// SPDX-License-Identifier: MIT
import {
  Children,
  Fragment,
  isValidElement,
  useCallback,
  useMemo,
  useRef,
  useState,
  type ReactElement,
  type ReactNode,
} from "react";
import {
  FloatingFocusManager,
  FloatingPortal,
  autoUpdate,
  flip,
  offset,
  size,
  useClick,
  useDismiss,
  useFloating,
  useInteractions,
  useListNavigation,
  useRole,
  useTypeahead,
} from "@floating-ui/react";

/**
 * A themed drop-down that replaces the native <select>: WebKitGTK (the Linux app) draws a native select's list as a GTK
 * menu in the desktop's colours, ignoring the theme. Takes the same <option> children (also inside fragments and
 * arrays), so swapping is mechanical; onChange gets the chosen value as a string, like e.target.value did.
 */
export interface SelectProps {
  value: string | number | undefined;
  onChange: (value: string) => void;
  children: ReactNode;
  className?: string;
  disabled?: boolean;
  title?: string;
  "aria-label"?: string;
  "data-help"?: string;
}

interface Opt {
  value: string;
  label: ReactNode;
  text: string;
  disabled: boolean;
}

/** Plain text of a node (typeahead, and the value of an <option> without one, as in HTML). */
function textOf(node: ReactNode): string {
  if (node === null || node === undefined || typeof node === "boolean") return "";
  if (typeof node === "string" || typeof node === "number") return String(node);
  if (Array.isArray(node)) return node.map(textOf).join("");
  if (isValidElement<{ children?: ReactNode }>(node)) return textOf(node.props.children);
  return "";
}

function collect(children: ReactNode, out: Opt[]): Opt[] {
  Children.forEach(children, (child) => {
    if (!isValidElement(child)) return;
    const el = child as ReactElement<{ children?: ReactNode; value?: string | number; disabled?: boolean }>;
    if (el.type === Fragment) collect(el.props.children, out);
    else if (el.type === "option") {
      const text = textOf(el.props.children);
      out.push({ value: el.props.value === undefined ? text : String(el.props.value), label: el.props.children, text, disabled: !!el.props.disabled });
    }
  });
  return out;
}

export function Select({ value, onChange, children, className, disabled, title, "aria-label": ariaLabel, "data-help": dataHelp }: SelectProps) {
  const options = useMemo(() => collect(children, []), [children]);
  const current = value === undefined ? "" : String(value);
  const selectedIndex = options.findIndex((o) => o.value === current);
  const [open, setOpen] = useState(false);
  const [activeIndex, setActiveIndex] = useState<number | null>(null);

  const { refs, floatingStyles, context } = useFloating({
    open,
    onOpenChange: (next) => {
      if (disabled) return;
      setOpen(next);
      if (next) setActiveIndex(selectedIndex >= 0 ? selectedIndex : null);
    },
    placement: "bottom-start",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: 8 }),
      size({
        padding: 8,
        apply({ rects, availableHeight, elements }) {
          Object.assign(elements.floating.style, {
            minWidth: `${rects.reference.width}px`,
            maxHeight: `${Math.max(120, Math.min(420, availableHeight))}px`,
          });
        },
      }),
    ],
  });

  const listRef = useRef<Array<HTMLElement | null>>([]);
  const labelsRef = useRef<Array<string | null>>([]);
  labelsRef.current = options.map((o) => o.text);
  const disabledIndices = useMemo(() => options.flatMap((o, i) => (o.disabled ? [i] : [])), [options]);

  const pick = useCallback(
    (i: number) => {
      const o = options[i];
      if (!o || o.disabled) return;
      setOpen(false);
      if (o.value !== current) onChange(o.value);
    },
    [options, current, onChange],
  );

  const click = useClick(context, { enabled: !disabled });
  const dismiss = useDismiss(context);
  const role = useRole(context, { role: "listbox" });
  const nav = useListNavigation(context, {
    listRef,
    activeIndex,
    selectedIndex: selectedIndex >= 0 ? selectedIndex : null,
    onNavigate: setActiveIndex,
    disabledIndices,
    loop: true,
  });
  const typeahead = useTypeahead(context, {
    listRef: labelsRef,
    activeIndex,
    selectedIndex: selectedIndex >= 0 ? selectedIndex : null,
    // Closed: typing picks like a native select; open: it moves the highlight.
    onMatch: (i) => (open ? setActiveIndex(i) : pick(i)),
  });
  const { getReferenceProps, getFloatingProps, getItemProps } = useInteractions([click, dismiss, role, nav, typeahead]);

  const shown = selectedIndex >= 0 ? options[selectedIndex].label : current;
  return (
    <>
      <button
        type="button"
        ref={refs.setReference}
        className={["ui-select", className].filter(Boolean).join(" ")}
        disabled={disabled}
        title={title}
        aria-label={ariaLabel}
        data-help={dataHelp}
        data-open={open || undefined}
        {...getReferenceProps()}
      >
        <span className="ui-select-value">{shown}</span>
        <span className="ui-select-caret" aria-hidden="true" />
      </button>
      {open ? (
        <FloatingPortal>
          <FloatingFocusManager context={context} modal={false} initialFocus={-1}>
            {/* data-popover-keep: a click in this portal is still "inside" a planner popover around the select. */}
            <div ref={refs.setFloating} className="ui-select-menu" style={floatingStyles} data-popover-keep {...getFloatingProps()}>
              {options.map((o, i) => (
                <div
                  key={`${i}-${o.value}`}
                  ref={(node) => {
                    listRef.current[i] = node;
                  }}
                  role="option"
                  tabIndex={i === activeIndex ? 0 : -1}
                  aria-selected={i === selectedIndex}
                  aria-disabled={o.disabled || undefined}
                  className={[
                    "ui-select-option",
                    i === selectedIndex ? "ui-select-option--on" : "",
                    i === activeIndex ? "ui-select-option--active" : "",
                  ]
                    .filter(Boolean)
                    .join(" ")}
                  {...getItemProps({
                    onClick: () => pick(i),
                    onKeyDown: (e) => {
                      if (e.key === "Enter" || e.key === " ") {
                        e.preventDefault();
                        pick(i);
                      }
                    },
                  })}
                >
                  {o.label}
                </div>
              ))}
            </div>
          </FloatingFocusManager>
        </FloatingPortal>
      ) : null}
    </>
  );
}
