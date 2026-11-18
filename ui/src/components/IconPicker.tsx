import { useEffect, useMemo, useRef, useState } from "react";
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
  /** Slot name for tiles. */
  label?: string;
  /** Marks a tile/row as changed from the save. */
  changed?: boolean;
  disabled?: boolean;
  title?: string;
}

/** A sprite button that opens a list of choices with sprites (selects can't show images). */
export function IconPicker({ value, options, onChange, noneLabel, placeholder, variant = "row", label, changed, disabled, title }: IconPickerProps) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const ref = useRef<HTMLDivElement>(null);
  const current = options.find((o) => o.id === value);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => {
      if (ref.current && !ref.current.contains(e.target as Node)) setOpen(false);
    };
    const esc = (e: KeyboardEvent) => e.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", close);
    document.addEventListener("keydown", esc);
    return () => {
      document.removeEventListener("mousedown", close);
      document.removeEventListener("keydown", esc);
    };
  }, [open]);

  const shown = useMemo(() => {
    const q = query.trim().toLowerCase();
    return q ? options.filter((o) => o.name.toLowerCase().includes(q) || (o.group ?? "").toLowerCase().includes(q)) : options;
  }, [options, query]);

  const pick = (id: string | undefined) => {
    onChange(id);
    setOpen(false);
    setQuery("");
  };

  const classes = ["icon-picker", `icon-picker--${variant}`, changed ? "icon-picker--changed" : "", open ? "icon-picker--open" : ""]
    .filter(Boolean)
    .join(" ");
  return (
    <div className={classes} ref={ref}>
      <button
        type="button"
        className="icon-picker-button"
        disabled={disabled}
        title={title ?? (current ? `${label ? `${label}: ` : ""}${current.name}` : label)}
        onClick={() => setOpen((o) => !o)}
      >
        {variant === "tile" ? (
          <>
            {current ? <ItemIcon icon={current.icon} name={current.name} size={34} /> : <span className="icon-picker-empty" />}
            <span className="icon-picker-label">{label}</span>
          </>
        ) : (
          <>
            {current ? <ItemIcon icon={current.icon} name={current.name} size={22} /> : <span className="icon-picker-empty icon-picker-empty--small" />}
            <span className="icon-picker-text">
              <span className="icon-picker-name">{current?.name ?? placeholder ?? noneLabel ?? "Choose…"}</span>
              {current?.sub ? <span className="icon-picker-sub">{current.sub}</span> : null}
            </span>
            <span className="icon-picker-caret">▾</span>
          </>
        )}
      </button>
      {open ? (
        <div className="icon-picker-menu" role="listbox">
          {label && variant === "tile" ? <div className="icon-picker-menu-title">{label}</div> : null}
          {options.length > 10 ? (
            <input className="input icon-picker-search" autoFocus placeholder="Search…" value={query} onChange={(e) => setQuery(e.target.value)} />
          ) : null}
          <div className="icon-picker-list">
            {noneLabel !== undefined ? (
              <button type="button" className={value ? "icon-picker-option" : "icon-picker-option icon-picker-option--on"} onClick={() => pick(undefined)}>
                <span className="icon-picker-empty icon-picker-empty--small" />
                <span className="icon-picker-text">
                  <span className="icon-picker-name">{noneLabel}</span>
                </span>
              </button>
            ) : null}
            {shown.map((o, i) => [
              o.group && o.group !== shown[i - 1]?.group ? (
                <div className="icon-picker-group" key={`g-${o.group}`}>
                  {o.group}
                </div>
              ) : null,
              <button
                key={o.id}
                type="button"
                role="option"
                aria-selected={o.id === value}
                className={["icon-picker-option", o.id === value ? "icon-picker-option--on" : "", o.dim ? "icon-picker-option--dim" : ""].filter(Boolean).join(" ")}
                onClick={() => pick(o.id)}
              >
                <ItemIcon icon={o.icon} name={o.name} size={26} />
                <span className="icon-picker-text">
                  <span className="icon-picker-name">{o.name}</span>
                  {o.sub ? <span className="icon-picker-sub">{o.sub}</span> : null}
                </span>
              </button>,
            ])}
            {shown.length === 0 ? <p className="empty-inline">Nothing matches.</p> : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
