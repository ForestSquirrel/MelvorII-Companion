import { useState } from "react";
import { UI_SCALES, applyUiScale, loadUiScale } from "../data/uiScale";

/** Sidebar text-size presets (Normal / Big / Extra large), shown above the theme picker. */
export function TextSizePicker() {
  const [current, setCurrent] = useState(loadUiScale);
  const pick = (id: string) => {
    applyUiScale(id);
    setCurrent(id);
  };
  return (
    <div className="text-size-picker">
      <div className="theme-picker-head">Text size</div>
      <div className="seg text-size-seg" role="radiogroup" aria-label="Text size">
        {UI_SCALES.map((s) => (
          <button
            key={s.id}
            type="button"
            role="radio"
            aria-checked={s.id === current}
            className={s.id === current ? "seg-btn seg-btn--active" : "seg-btn"}
            onClick={() => pick(s.id)}
          >
            {s.name}
          </button>
        ))}
      </div>
    </div>
  );
}
