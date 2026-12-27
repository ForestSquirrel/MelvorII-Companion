// SPDX-License-Identifier: MIT
import { useState } from "react";
import { UI_SCALES, applyUiScale, loadUiScale } from "../data/uiScale";

/** Sidebar UI scale presets (Normal / Big / Extra large), shown above the theme picker. */
export function UiScalePicker() {
  const [current, setCurrent] = useState(loadUiScale);
  const pick = (id: string) => {
    applyUiScale(id);
    setCurrent(id);
  };
  return (
    <div className="ui-scale-picker">
      <div className="theme-picker-head">UI scale</div>
      <div className="seg ui-scale-seg" role="radiogroup" aria-label="UI scale">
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
