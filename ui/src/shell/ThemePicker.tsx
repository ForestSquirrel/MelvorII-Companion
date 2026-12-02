import { useState } from "react";
import { THEMES, applyTheme, loadTheme } from "../data/theme";

/** Sidebar theme picker: one swatch per theme (background + accent), the current one ringed. */
export function ThemePicker() {
  const [current, setCurrent] = useState(loadTheme);
  const pick = (id: string) => {
    applyTheme(id);
    setCurrent(id);
  };
  const name = THEMES.find((t) => t.id === current)?.name ?? "";
  return (
    <div className="theme-picker">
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
            style={{ background: `linear-gradient(135deg, ${t.bg} 0 55%, ${t.accent} 55% 100%)` }}
            onClick={() => pick(t.id)}
          />
        ))}
      </div>
    </div>
  );
}
