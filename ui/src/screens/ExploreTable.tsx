// SPDX-License-Identifier: MIT
import { createContext, useContext, useId, useState, type ReactNode } from "react";

const Expansion = createContext<{ open?: string; toggle: (id: string) => void } | null>(null);

/** Match the calculator's single expanded row, with a keyboard target in the name cell. */
export function ExploreTable({ label, children }: { label: string; children: ReactNode }) {
  const [open, setOpen] = useState<string>();
  return <Expansion.Provider value={{ open, toggle: id => setOpen(previous => previous === id ? undefined : id) }}>
    <div className="wm-table-scroll">
      <table className="calc-table explore-table" aria-label={label}>{children}</table>
    </div>
  </Expansion.Provider>;
}

export function ExploreRow({ name, label, details, columns, children, className = "", suffix }: {
  name: ReactNode; label: string; details?: ReactNode; columns: number; children: ReactNode;
  className?: string; suffix?: ReactNode;
}) {
  const id = useId();
  const table = useContext(Expansion)!;
  const open = !!details && table.open === id;
  return <>
    <tr className={className + (details ? " explore-toggle" : "") + (open ? " calc-row--open" : "")}
      onClick={details ? event => {
        if (!(event.target as Element).closest("button, a, input, summary, select")) table.toggle(id);
      } : undefined}>
      <td className="explore-name">
        {details ? <button type="button" className="calc-name" data-help="planner.exploreRow"
          aria-expanded={open} aria-controls={open ? id : undefined} aria-label={label}
          onClick={() => table.toggle(id)}>
          <span className="calc-caret" aria-hidden="true">{open ? "▾" : "▸"}</span>
          {name}
        </button> : <span className="calc-name">{name}</span>}
        {suffix}
      </td>
      {children}
    </tr>
    {open && <tr className="calc-breakdown-row">
      <td colSpan={columns}><div id={id} className="breakdown explore-detail">{details}</div></td>
    </tr>}
  </>;
}
