// SPDX-License-Identifier: MIT
import { useEffect, useRef, type ReactNode } from "react";
import type { HelpEntry } from "./helpText";

/** One tip as the panel lists it: its marker number when its element is on screen. */
export interface PanelRow {
  entry: HelpEntry;
  n: number;
  visible: boolean;
}

export interface HelpPanelProps {
  title: string;
  about?: string;
  rows: PanelRow[];
  counts: { basic: number; advanced: number };
  advanced: boolean;
  onAdvanced: (on: boolean) => void;
  problems: string[];
  /** A tip to bring into view (and flash): its key, with a counter so the same key can be asked again. */
  focus?: { key: string; seq: number };
  collapsed: boolean;
  onCollapsed: (collapsed: boolean) => void;
  onRowHover: (key: string | undefined) => void;
  onRowClick: (key: string) => void;
  onClose: () => void;
}

/** **bold** inside a line. */
function inline(line: string): ReactNode[] {
  return line.split(/\*\*(.+?)\*\*/g).map((part, i) => (i % 2 ? <strong key={i}>{part}</strong> : part));
}

/**
 * Markdown-lite: blank lines split paragraphs, lines starting "- " or "• " are bullets, **bold** anywhere, other line
 * breaks kept.
 */
export function HelpProse({ text }: { text: string }) {
  const blocks = text.split(/\n\s*\n/);
  return (
    <>
      {blocks.map((block, b) => {
        const out: ReactNode[] = [];
        let bullets: string[] = [];
        let para: string[] = [];
        const flush = () => {
          if (para.length) out.push(<p key={`p${out.length}`}>{para.flatMap((l, i) => (i ? [<br key={i} />, ...inline(l)] : inline(l)))}</p>);
          if (bullets.length)
            out.push(
              <ul key={`u${out.length}`}>
                {bullets.map((l, i) => (
                  <li key={i}>{inline(l)}</li>
                ))}
              </ul>,
            );
          para = [];
          bullets = [];
        };
        for (const line of block.split("\n")) {
          const m = /^\s*[-•]\s+(.*)$/.exec(line);
          if (m) {
            if (para.length) flush();
            bullets.push(m[1]);
          } else {
            if (bullets.length) flush();
            para.push(line);
          }
        }
        flush();
        return <div key={b}>{out}</div>;
      })}
    </>
  );
}

/**
 * Layer 3 of help: a panel on the right while help mode is open. The screen's guide ($screens.<id>.about), then every
 * tip of the screen: those on screen first (numbered like their markers), then the ones whose element isn't visible
 * right now. Hovering a row spotlights its element; clicking scrolls to it and opens its bubble.
 */
export function HelpPanel(p: HelpPanelProps) {
  const heading = useRef<HTMLHeadingElement>(null);
  const list = useRef<HTMLOListElement>(null);

  useEffect(() => {
    heading.current?.focus({ preventScroll: true });
  }, []);

  useEffect(() => {
    if (!p.focus) return;
    const row = list.current?.querySelector<HTMLElement>(`[data-row="${CSS.escape(p.focus.key)}"]`);
    if (!row) return;
    row.scrollIntoView({ block: "nearest", behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
    row.classList.remove("help-row--flash");
    void row.offsetWidth; // restart the animation
    row.classList.add("help-row--flash");
  }, [p.focus]);

  if (p.collapsed)
    return (
      <button type="button" className="help-panel-tab" onClick={() => p.onCollapsed(false)} aria-label="Show the help panel">
        <span aria-hidden="true">‹</span> Help
      </button>
    );

  const on = p.rows.filter((r) => r.visible);
  const off = p.rows.filter((r) => !r.visible);
  const row = (r: PanelRow) => (
    <li
      key={r.entry.key}
      data-row={r.entry.key}
      className={r.visible ? "help-row" : "help-row help-row--off"}
      onPointerEnter={() => p.onRowHover(r.visible ? r.entry.key : undefined)}
      onPointerLeave={() => p.onRowHover(undefined)}
    >
      <button type="button" className="help-row-btn" onClick={() => p.onRowClick(r.entry.key)} onFocus={() => p.onRowHover(r.visible ? r.entry.key : undefined)} onBlur={() => p.onRowHover(undefined)}>
        <span className="help-row-n" aria-hidden="true">
          {r.visible ? r.n : "·"}
        </span>
        <span className="help-row-body">
          {r.entry.title ? <strong className="help-row-title">{r.entry.title}</strong> : null}
          <span className="help-row-tip">{r.entry.tip}</span>
          {r.entry.level === "advanced" ? <span className="help-row-level">advanced</span> : null}
        </span>
      </button>
      {r.entry.more ? (
        <div className="help-row-more">
          <HelpProse text={r.entry.more} />
        </div>
      ) : null}
    </li>
  );

  return (
    <aside className="help-panel" role="dialog" aria-modal="false" aria-labelledby="help-panel-title">
      <header className="help-panel-head">
        <h2 id="help-panel-title" ref={heading} tabIndex={-1}>
          {p.title}
        </h2>
        <button type="button" className="help-panel-icon" onClick={() => p.onCollapsed(true)} aria-label="Hide the panel (keep the markers)">
          ›
        </button>
        <button type="button" className="help-panel-icon" onClick={p.onClose} aria-label="Close help (Esc)">
          ×
        </button>
      </header>
      <div className="help-panel-scroll">
        <section className="help-about" aria-label="About this screen">
          <h3>About this screen</h3>
          {p.about ? <HelpProse text={p.about} /> : <p className="help-muted">No guide for this screen yet.</p>}
        </section>
        <section aria-label="Tips on this screen">
          <h3>Tips on this screen</h3>
          {p.rows.length === 0 ? <p className="help-muted">No tips here yet.</p> : null}
          <ol className="help-rows" ref={list}>
            {on.map(row)}
            {off.length ? (
              <li className="help-rows-sep" aria-hidden="true">
                Not on screen right now
              </li>
            ) : null}
            {off.map(row)}
          </ol>
        </section>
      </div>
      <footer className="help-panel-foot">
        <label className="help-adv">
          <input type="checkbox" checked={p.advanced} onChange={(e) => p.onAdvanced(e.target.checked)} />
          Show advanced
        </label>
        <span className="help-muted">
          {p.counts.basic} {p.counts.basic === 1 ? "tip" : "tips"} · {p.counts.advanced} advanced
        </span>
        {p.problems.length ? (
          <ul className="help-problems" aria-label="Problems in the help files">
            {p.problems.map((x) => (
              <li key={x}>{x}</li>
            ))}
          </ul>
        ) : null}
      </footer>
    </aside>
  );
}
