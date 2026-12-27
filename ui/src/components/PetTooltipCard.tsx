// SPDX-License-Identifier: MIT
import type { LivePet } from "../api/types";
import { formatProbability } from "../lib/format";
import { EffectText } from "./EffectText";
import { ItemIcon } from "./ItemIcon";

/** Hover card for a pet: obtained status, live drop odds, cumulative odds and what the pet does. */
export function PetTooltipCard({ pet }: { pet: LivePet }) {
  return (
    <div className="item-tooltip pet-tooltip">
      <div className="item-tooltip-head">
        <ItemIcon icon={pet.icon} name={pet.name} size={40} />
        <div className="item-tooltip-heading">
          <div className="item-tooltip-name">{pet.name}</div>
          <div className="item-tooltip-category">Pet</div>
        </div>
      </div>
      <div className="item-tooltip-rows">
        <span className="item-tooltip-label">Obtained</span>
        <span className={`item-tooltip-value ${pet.obtained ? "item-tooltip-found" : "item-tooltip-not-found"}`}>
          {pet.obtained ? "Yes" : "No"}
        </span>
        {pet.chancePerHour != null ? (
          <>
            <span className="item-tooltip-label">Next hour at this rate</span>
            <span className="item-tooltip-value">{formatProbability(pet.chancePerHour)}</span>
          </>
        ) : null}
        {pet.chanceHave != null && pet.chanceMissing != null ? (
          <>
            <span className="item-tooltip-label">Having by now</span>
            <span className="item-tooltip-value">{formatProbability(pet.chanceHave)}</span>
            <span className="item-tooltip-label">Not having by now</span>
            <span className="item-tooltip-value">{formatProbability(pet.chanceMissing)}</span>
          </>
        ) : null}
      </div>
      {pet.effects.length > 0 ? (
        <ul className="effect-list pet-tooltip-effects">
          {pet.effects.map((e, i) => (
            <li key={i}>
              <EffectText line={e} />
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}
