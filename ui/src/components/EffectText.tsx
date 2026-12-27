// SPDX-License-Identifier: MIT
import type { ReactNode } from "react";
import type { EffectLine, EffectRef } from "../api/types";
import { ItemIcon } from "./ItemIcon";
import { RichTooltip } from "./RichTooltip";

function EffectChip({ effect }: { effect: EffectRef }) {
  return (
    <RichTooltip
      content={
        <div className="effect-card">
          <div className="effect-card-head">
            <ItemIcon icon={effect.icon} name={effect.name} size={22} />
            <strong>{effect.name}</strong>
            <span className={effect.positive ? "chip chip--good" : "chip chip--bad"}>{effect.positive ? "buff" : "debuff"}</span>
          </div>
          <p>{effect.description}</p>
        </div>
      }
      className="effect-chip-trigger"
    >
      <span className={effect.positive ? "effect-chip effect-chip--positive" : "effect-chip"}>
        <ItemIcon icon={effect.icon} name={effect.name} size={14} />
        {effect.name}
      </span>
    </RichTooltip>
  );
}

/** Renders an effect line, turning each named effect into an icon chip with a hover description. */
export function EffectText({ line }: { line: EffectLine }) {
  let parts: ReactNode[] = [line.text];
  for (const ref of line.refs) {
    const next: ReactNode[] = [];
    let replaced = false;
    for (const part of parts) {
      if (replaced || typeof part !== "string") {
        next.push(part);
        continue;
      }
      const at = part.indexOf(ref.name);
      if (at < 0) {
        next.push(part);
        continue;
      }
      next.push(part.slice(0, at), <EffectChip key={ref.id} effect={ref} />, part.slice(at + ref.name.length));
      replaced = true;
    }
    if (!replaced) next.push(" ", <EffectChip key={ref.id} effect={ref} />);
    parts = next;
  }
  return <span className="effect-text">{parts}</span>;
}
