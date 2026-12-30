// SPDX-License-Identifier: MIT
import {
  FloatingPortal,
  autoUpdate,
  flip,
  offset,
  shift,
  size,
  useFloating,
} from "@floating-ui/react";
import {
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import type { IconPath } from "../api/types";
import { ItemIcon } from "./ItemIcon";

export interface IconOption {
  id: string;
  name: string;
  icon?: IconPath;
  /** Small second line: bank count, healing, bonus… */
  sub?: string;
  /** Greyed out (e.g. none owned) but still pickable. */
  dim?: boolean;
  /** Heading the option is listed under (options of a group should be next to each other). */
  group?: string;
  title?: string;
}

interface IconPickerProps {
  value?: string;
  options: IconOption[];
  onChange: (id: string | undefined) => void;
  /** Label of the "nothing" choice; omit to not offer one. */
  noneLabel?: string;
  /** Shown on the button when nothing is chosen (defaults to noneLabel). */
  placeholder?: string;
  /** "row": icon + name button (option bars). "tile": a square slot with its label under the icon (toolbelt grid). */
  variant?: "row" | "tile";
  /** Slot name for tiles, or the field name for the row tooltip and search input. */
  label?: string;
  /** Marks a tile/row as changed from the save. */
  changed?: boolean;
  disabled?: boolean;
  title?: string;
  /** Show a search field even for short lists, optionally supplying ranked results. */
  searchable?: boolean | ((query: string) => IconOption[]);
  /** Append rows as the list scrolls. Search still covers all options. */
  pageSize?: number;
  /**
   * The list floats above everything (a portal) instead of under the button in place: for pickers inside a scrolling
   * panel or popup, which would clip it. Marked data-popover-keep, so a planner popover around it stays open.
   */
  portal?: boolean;
}

/** Fired when a picker opens, so any other open picker closes (only one list at a time). */
const OPEN_EVENT = "icon-picker-open";
const MARGIN = 8; // px kept free between the list and the window edge
const MIN_LIST = 120; // below this much room under the button, the list opens upwards if there is more room above

/** Where the open list goes: below (default) or above the button, and how tall its scrolling part may be. */
interface Placement {
  up: boolean;
  listMax: number;
}

/** A sprite button that opens a list of choices with sprites (selects can't show images). */
export function IconPicker({
  value,
  options,
  onChange,
  noneLabel,
  placeholder,
  variant = "row",
  label,
  changed,
  disabled,
  title,
  searchable,
  pageSize,
  portal = false,
}: IconPickerProps) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [limit, setLimit] = useState(pageSize);
  const [place, setPlace] = useState<Placement>({ up: false, listMax: 320 });
  const ref = useRef<HTMLDivElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);
  const listRef = useRef<HTMLDivElement>(null);
  const current = options.find((o) => o.id === value);
  // The browser preview uses root CSS zoom. Fixed portal coordinates are measured in viewport pixels.
  const zoom = Number(document.documentElement.style.zoom) || 1;
  // Portal mode: placed by floating-ui (fixed, flipped / shifted / sized to the window); the list takes the height left.
  const { refs, floatingStyles } = useFloating({
    open: open && portal,
    placement: "bottom-start",
    strategy: "fixed",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: MARGIN }),
      shift({ padding: MARGIN }),
      size({
        padding: MARGIN,
        apply({ availableHeight, rects, elements }) {
          elements.floating.style.width = `${Math.max(rects.reference.width / zoom, 300)}px`;
          elements.floating.style.setProperty(
            "--icon-picker-room",
            `${Math.max(MIN_LIST, availableHeight / zoom)}px`,
          );
        },
      }),
      zoom !== 1 && {
        name: "cssZoom",
        fn: ({ x, y }) => ({ x: x / zoom, y: y / zoom }),
      },
    ],
  });

  useEffect(() => {
    if (!open) return;
    // Capture phase: dialogs stop mousedown from bubbling (click-outside-to-close), which would keep this list open.
    const close = (e: MouseEvent) => {
      const t = e.target as Node;
      if (
        ref.current &&
        !ref.current.contains(t) &&
        !menuRef.current?.contains(t)
      )
        setOpen(false);
    };
    const esc = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.preventDefault();
      e.stopPropagation();
      setOpen(false);
      ref.current?.querySelector("button")?.focus();
    };
    const other = (e: Event) =>
      (e as CustomEvent<HTMLDivElement | null>).detail !== ref.current &&
      setOpen(false);
    document.addEventListener("mousedown", close, true);
    document.addEventListener("keydown", esc);
    window.addEventListener(OPEN_EVENT, other);
    return () => {
      document.removeEventListener("mousedown", close, true);
      document.removeEventListener("keydown", esc);
      window.removeEventListener(OPEN_EVENT, other);
    };
  }, [open]);

  // Fit the list in the window: measured once open, before paint (and again when the window is resized).
  useLayoutEffect(() => {
    if (!open || portal) return;
    const fit = () => {
      const menu = menuRef.current,
        list = listRef.current;
      const anchor = menu?.offsetParent?.getBoundingClientRect();
      if (!menu || !list || !anchor) return;
      const chrome = menu.offsetHeight - list.offsetHeight; // title, search box, padding
      const below = window.innerHeight - anchor.bottom - 4 - MARGIN - chrome;
      const above = anchor.top - 4 - MARGIN - chrome;
      const up = below < Math.min(MIN_LIST, list.scrollHeight) && above > below;
      setPlace({
        up,
        listMax: Math.max(60, Math.min(320, up ? above : below)),
      });
    };
    fit();
    window.addEventListener("resize", fit);
    return () => window.removeEventListener("resize", fit);
  }, [open, portal]);

  const showSearch = !!searchable || options.length > 10;
  const shown = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q || !open || !showSearch) return options;
    if (typeof searchable === "function") return searchable(q);
    const terms = q.split(/\s+/);
    return options.filter(o => {
      const text = [o.name, o.group].join(" ").toLowerCase();
      return terms.every(term => text.includes(term));
    });
  }, [options, query, open, showSearch, searchable]);

  const pick = (id: string | undefined) => {
    ref.current?.querySelector("button")?.focus({ preventScroll: true });
    onChange(id);
    setOpen(false);
    setQuery("");
  };

  const classes = [
    "icon-picker",
    `icon-picker--${variant}`,
    changed ? "icon-picker--changed" : "",
    open ? "icon-picker--open" : "",
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <div className={classes} ref={ref}>
      <button
        ref={refs.setReference}
        type="button"
        className="icon-picker-button"
        aria-haspopup="listbox"
        aria-expanded={open}
        disabled={disabled}
        title={
          title ??
          (current ? `${label ? `${label}: ` : ""}${current.name}` : label)
        }
        onClick={() => {
          if (!open) {
            setQuery("");
            setLimit(pageSize);
            window.dispatchEvent(
              new CustomEvent(OPEN_EVENT, { detail: ref.current }),
            );
          }
          setOpen(!open);
        }}
      >
        {variant === "tile" ? (
          <>
            {current ? (
              <ItemIcon icon={current.icon} name={current.name} size={34} />
            ) : (
              <span className="icon-picker-empty" />
            )}
            <span className="icon-picker-label">{label}</span>
          </>
        ) : (
          <>
            {current ? (
              <ItemIcon icon={current.icon} name={current.name} size={22} />
            ) : (
              <span className="icon-picker-empty icon-picker-empty--small" />
            )}
            <span className="icon-picker-text">
              <span className="icon-picker-name">
                {current?.name ?? placeholder ?? noneLabel ?? "Choose…"}
              </span>
              {current?.sub ? (
                <span className="icon-picker-sub">{current.sub}</span>
              ) : null}
            </span>
            <span className="icon-picker-caret">▾</span>
          </>
        )}
      </button>
      {open ? (
        <Float portal={portal}>
          <div
            ref={(node) => {
              menuRef.current = node;
              if (portal) refs.setFloating(node);
            }}
            className={
              portal
                ? "icon-picker-menu icon-picker-menu--floating"
                : place.up
                  ? "icon-picker-menu icon-picker-menu--up"
                  : "icon-picker-menu"
            }
            style={portal ? floatingStyles : undefined}
            data-popover-keep={portal || undefined}
            role="listbox"
          >
            {label && variant === "tile" ? (
              <div className="icon-picker-menu-title">{label}</div>
            ) : null}
            {showSearch ? (
              <input
                className="input icon-picker-search"
                autoFocus
                placeholder="Search…"
                aria-label={label ? "Search " + label : "Search"}
                value={query}
                onChange={(e) => {
                  listRef.current?.scrollTo(0, 0);
                  setLimit(pageSize);
                  setQuery(e.target.value);
                }}
                onKeyDown={e => {
                  if (e.nativeEvent.isComposing || !shown.length) return;
                  if (e.key === "Enter") {
                    e.preventDefault();
                    pick(shown[0].id);
                  } else if (e.key === "ArrowDown") {
                    e.preventDefault();
                    listRef.current?.querySelector<HTMLButtonElement>('[role="option"]')?.focus();
                  }
                }}
              />
            ) : null}
            <div
              ref={listRef}
              className="icon-picker-list"
              style={portal ? undefined : { maxHeight: place.listMax }}
              onScroll={e => {
                if (!pageSize || !limit || limit >= shown.length) return;
                const list = e.currentTarget;
                if (list.scrollTop + list.clientHeight >= list.scrollHeight - 160) setLimit(limit + pageSize);
              }}
              onKeyDown={e => {
                if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
                e.preventDefault();
                const buttons = Array.from(e.currentTarget.querySelectorAll("button"));
                const next = buttons.indexOf(e.target as HTMLButtonElement) + (e.key === "ArrowDown" ? 1 : -1);
                if (next < 0) menuRef.current?.querySelector("input")?.focus();
                else buttons[next]?.focus();
              }}
            >
              {noneLabel !== undefined ? (
                <button
                  type="button"
                  className={
                    value
                      ? "icon-picker-option"
                      : "icon-picker-option icon-picker-option--on"
                  }
                  onClick={() => pick(undefined)}
                >
                  <span className="icon-picker-empty icon-picker-empty--small" />
                  <span className="icon-picker-text">
                    <span className="icon-picker-name">{noneLabel}</span>
                  </span>
                </button>
              ) : null}
              {shown.slice(0, limit).map((o, i) => [
                o.group && o.group !== shown[i - 1]?.group ? (
                  <div className="icon-picker-group" key={`g-${o.group}`}>
                    {o.group}
                  </div>
                ) : null,
                <button
                  key={o.id}
                  type="button"
                  role="option"
                  title={o.title}
                  aria-selected={o.id === value}
                  className={[
                    "icon-picker-option",
                    o.id === value ? "icon-picker-option--on" : "",
                    o.dim ? "icon-picker-option--dim" : "",
                  ]
                    .filter(Boolean)
                    .join(" ")}
                  onClick={() => pick(o.id)}
                >
                  <ItemIcon icon={o.icon} name={o.name} size={26} />
                  <span className="icon-picker-text">
                    <span className="icon-picker-name">{o.name}</span>
                    {o.sub ? (
                      <span className="icon-picker-sub">{o.sub}</span>
                    ) : null}
                  </span>
                </button>,
              ])}
              {shown.length === 0 ? (
                <p className="empty-inline">Nothing matches.</p>
              ) : null}
            </div>
          </div>
        </Float>
      ) : null}
    </div>
  );
}

/** The open list: in a portal (floating above everything) or in place. */
function Float({ portal, children }: { portal: boolean; children: ReactNode }) {
  return portal ? <FloatingPortal>{children}</FloatingPortal> : <>{children}</>;
}

/** An item choice; a trailing "(N in bank)" in its name becomes the second line. */
export function itemChoice(c: {
  id: string;
  name: string;
  icon?: string;
}): IconOption {
  const m = /^(.*) \(([\d,.\s]+) in bank\)$/.exec(c.name);
  return m
    ? {
        id: c.id,
        name: m[1],
        icon: c.icon,
        sub: `${m[2]} in bank`,
        dim: /^0$/.test(m[2].trim()),
      }
    : { id: c.id, name: c.name, icon: c.icon };
}
