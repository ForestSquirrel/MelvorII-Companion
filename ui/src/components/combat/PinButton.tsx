// SPDX-License-Identifier: MIT
/** Which loadout parts the best-loadout finder keeps as they are. Keys: gear slot id, "tb:" + toolbelt slot,
 * "pr:" + prayer index, "imb", "spell" (the optimizer's pinned keys). */
export interface PinProps {
  pinned: (key: string) => boolean;
  toggle: (key: string) => void;
  /** Why the pin can't be used right now (it keeps its state). */
  disabled?: (key: string) => string | undefined;
  /** Why the slot is locked on the save (it starts pinned empty). */
  locked?: (key: string) => string | undefined;
}

export function PinButton({ pins, pinKey, label }: { pins: PinProps; pinKey: string; label: string }) {
  const off = pins.disabled?.(pinKey);
  const on = pins.pinned(pinKey) && !off;
  const locked = pins.locked?.(pinKey);
  const lockNote = locked ? ` · not unlocked on your save (needs ${locked}): pinned empty by default, unpin to try it` : "";
  return (
    <button
      type="button"
      className={`pin-btn${on ? " pin-btn--on" : ""}`}
      data-help="csim.pin"
      disabled={!!off}
      aria-pressed={on}
      title={off ?? (on ? `${label}: pinned (kept by the best-loadout finder)` : `Pin ${label} for the best-loadout finder`) + lockNote}
      onClick={(e) => {
        e.stopPropagation();
        pins.toggle(pinKey);
      }}
    >
      <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden="true">
        <path
          d="M10.2 1.6 14.4 5.8a.7.7 0 0 1-.2 1.1l-1.9.9-2.2 2.2.3 2.5a.7.7 0 0 1-1.2.6L7 10.9l-3.6 3.6-.9-.9L6.1 10 3.9 7.8a.7.7 0 0 1 .6-1.2l2.5.3 2.2-2.2.9-1.9a.7.7 0 0 1 1.1-.2Z"
          fill={on ? "currentColor" : "none"}
          stroke="currentColor"
          strokeWidth="1.2"
          strokeLinejoin="round"
        />
      </svg>
    </button>
  );
}

/** Class for a cell carrying a pin. */
export const pinnableClass = (pins: PinProps | undefined, key: string) =>
  pins ? `pinnable${pins.pinned(key) && !pins.disabled?.(key) ? " pinnable--on" : ""}` : undefined;
