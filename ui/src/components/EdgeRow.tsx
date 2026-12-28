// SPDX-License-Identifier: MIT
import type { IndexEdge } from "../api/types";
import { ObjectRefChip } from "./ObjectRefChip";

/** "Combat › Green Mangroves › Mangrove Mantis" (+ "and N more places"). */
export function LocationCrumbs({ paths }: { paths?: string[][] }) {
  if (!paths || paths.length === 0) return null;
  const [first, ...rest] = paths;
  return (
    <span className="crumbs" title={paths.map((p) => p.join(" › ")).join("\n")}>
      {first.map((part, i) => (
        <span key={i} className="crumb">
          {i > 0 ? <span className="crumb-sep">›</span> : null}
          {part}
        </span>
      ))}
      {rest.length > 0 ? <span className="crumb-more">+{rest.length} more</span> : null}
    </span>
  );
}

/** One way to get / use an item: source, amount and odds, inputs, location, requirement. */
export function EdgeRow({ edge }: { edge: IndexEdge }) {
  return (
    <div className={edge.unavailable || edge.purchased ? "edge-row edge-row--unavailable" : "edge-row"}>
      <div className="edge-main">
        <ObjectRefChip
          objectRef={edge.source}
          quantity={edge.quantity}
          quantityMax={edge.quantityMax}
          chance={edge.chance}
          muted={edge.unavailable !== undefined || edge.purchased}
          jump={edge.jump}
        />
        {edge.inputs && edge.inputs.length > 0 ? (
          <span className="edge-inputs">
            <span className="edge-from">from</span>
            {edge.inputs.map((input, i) => (
              <span className="edge-input" key={`${input.ref.type}:${input.ref.id}`}>
                {i > 0 ? (
                  <span className="edge-plus" aria-hidden="true">
                    +
                  </span>
                ) : null}
                <ObjectRefChip objectRef={input.ref} quantity={input.quantity} />
                {input.cost === "automation" ? <span className="edge-cost">automation</span> : null}
                {input.cost === "oneTime" ? <span className="edge-cost">one-time</span> : null}
                {input.cost === "upkeep" ? <span className="edge-cost">upkeep</span> : null}
              </span>
            ))}
          </span>
        ) : null}
        {edge.requirement ? <span className="edge-req">{edge.requirement}</span> : null}
        {edge.purchased ? <span className="edge-unavailable">Purchased</span> : edge.unavailable ? (
          <span className="edge-unavailable" title={edge.unavailable}>
            {edge.source.type === "ShopPurchase" ? "Not sold in this version" : "Not available"}
          </span>
        ) : null}
      </div>
      <LocationCrumbs paths={edge.locations} />
    </div>
  );
}
