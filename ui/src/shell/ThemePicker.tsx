// SPDX-License-Identifier: MIT
import { useEffect, useRef, useState } from "react";
import { THEMES, applyTheme, loadTheme } from "../data/theme";

const swatch = (t: { bg: string; accent: string }) => ({ background: `linear-gradient(135deg, ${t.bg} 0 55%, ${t.accent} 55% 100%)` });

/**
 * Sidebar theme picker: one swatch per theme (background + accent), the current one ringed. Compact (collapsed
 * sidebar): just the current swatch, opening the full picker beside it.
 */
export function ThemePicker({ compact = false }: { compact?: boolean }) {
  const [current, setCurrent] = useState(loadTheme);
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  // The compact flyout closes on a click outside it or Escape.
  useEffect(() => {
    if (!open) return;
    const down = (e: MouseEvent) => !box.current?.contains(e.target as Node) && setOpen(false);
    const key = (e: KeyboardEvent) => e.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", down);
    document.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("mousedown", down);
      document.removeEventListener("keydown", key);
    };
  }, [open]);
  const pick = (id: string) => {
    applyTheme(id);
    setCurrent(id);
    setOpen(false);
  };
  const theme = THEMES.find((t) => t.id === current);
  const name = theme?.name ?? "";
  if (compact)
    return (
      <div className="theme-picker theme-picker--compact" ref={box}>
        <button
          type="button"
          className="theme-swatch theme-swatch--active"
          title={`Theme: ${name}`}
          aria-expanded={open}
          style={theme ? swatch(theme) : undefined}
          onClick={() => setOpen((o) => !o)}
        />
        {open ? (
          <div className="theme-picker-flyout">
            <ThemeSwatches current={current} name={name} pick={pick} />
          </div>
        ) : null}
      </div>
    );
  return (
    <div className="theme-picker">
      <ThemeSwatches current={current} name={name} pick={pick} />
    </div>
  );
}

function ThemeSwatches({ current, name, pick }: { current: string; name: string; pick: (id: string) => void }) {
  return (
    <>
      <div className="theme-picker-head">
        Theme <span className="theme-picker-name">{name}</span>
      </div>
      <div className="theme-picker-swatches" role="radiogroup" aria-label="Theme">
        {THEMES.map((t) => (
          <button
            key={t.id}
            type="button"
            role="radio"
            aria-checked={t.id === current}
            title={t.name}
            className={t.id === current ? "theme-swatch theme-swatch--active" : "theme-swatch"}
            style={swatch(t)}
            onClick={() => pick(t.id)}
          />
        ))}
      </div>
    </>
  );
}
