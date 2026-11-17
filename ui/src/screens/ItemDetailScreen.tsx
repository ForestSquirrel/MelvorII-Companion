import { useMemo } from "react";
import type { EdgeRole, IndexEdge, ItemSummary } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { formatFound, formatNumber, formatOwned, formatPrice } from "../lib/format";
import { useItemDetail } from "../data/GameDataContext";

const ROLE_LABELS: Record<EdgeRole, string> = {
  produces: "Produces",
  rewards: "Rewards",
  consumes: "Consumes",
  requires: "Requires",
  drops: "Drops",
  sells: "Sells",
  unlocks: "Unlocks",
  equips: "Equips",
  other: "Other",
};

const ROLE_ORDER: EdgeRole[] = [
  "produces",
  "drops",
  "rewards",
  "sells",
  "consumes",
  "requires",
  "equips",
  "unlocks",
  "other",
];

interface SkillEdgeGroup {
  skillName: string;
  skillIcon?: string;
  edges: IndexEdge[];
}

interface RoleEdgeGroup {
  role: EdgeRole;
  skillGroups: SkillEdgeGroup[];
}

function groupEdges(edges: IndexEdge[]): RoleEdgeGroup[] {
  const byRole = new Map<EdgeRole, Map<string, IndexEdge[]>>();

  for (const edge of edges) {
    const skillName = edge.skill?.name ?? "General";
    let bySkill = byRole.get(edge.role);
    if (!bySkill) {
      bySkill = new Map<string, IndexEdge[]>();
      byRole.set(edge.role, bySkill);
    }
    const list = bySkill.get(skillName);
    if (list) list.push(edge);
    else bySkill.set(skillName, [edge]);
  }

  return [...byRole.entries()]
    .sort((left, right) => ROLE_ORDER.indexOf(left[0]) - ROLE_ORDER.indexOf(right[0]))
    .map(([role, bySkill]) => ({
      role,
      skillGroups: [...bySkill.entries()]
        .sort((left, right) => left[0].localeCompare(right[0]))
        .map(([skillName, skillEdges]) => ({ skillName, skillIcon: skillEdges[0]?.skill?.icon, edges: skillEdges })),
    }));
}

interface EdgeSectionProps {
  title: string;
  description: string;
  groups: RoleEdgeGroup[];
  emptyText: string;
}

function EdgeSection({ title, description, groups, emptyText }: EdgeSectionProps) {
  const edgeCount = groups.reduce(
    (total, group) =>
      total + group.skillGroups.reduce((sum, skillGroup) => sum + skillGroup.edges.length, 0),
    0,
  );

  return (
    <section className="panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">{title}</h2>
          <p className="panel-subtitle">{description}</p>
        </div>
        <span className="panel-count">{formatNumber(edgeCount)}</span>
      </header>
      <div className="panel-body">
        {edgeCount === 0 ? (
          <p className="empty-inline">{emptyText}</p>
        ) : (
          groups.map((group) => (
            <div className="role-group" key={group.role}>
              <h3 className="role-title">{ROLE_LABELS[group.role]}</h3>
              {group.skillGroups.map((skillGroup) => (
                <div className="skill-group" key={`${group.role}-${skillGroup.skillName}`}>
                  <h4 className="skill-title">
                    {skillGroup.skillIcon ? <ItemIcon icon={skillGroup.skillIcon} name={skillGroup.skillName} size={16} /> : null}
                    {skillGroup.skillName}
                  </h4>
                  {skillGroup.edges.map((edge, index) => (
                    <div
                      className={edge.unavailable ? "edge-row edge-row--unavailable" : "edge-row"}
                      key={`${group.role}-${skillGroup.skillName}-${edge.source.id}-${index}`}
                    >
                      <ObjectRefChip
                        objectRef={edge.source}
                        quantity={edge.quantity}
                        quantityMax={edge.quantityMax}
                        chance={edge.chance}
                        muted={edge.unavailable !== undefined}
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
                            </span>
                          ))}
                        </span>
                      ) : null}
                      {edge.requirement ? <span className="edge-req">{edge.requirement}</span> : null}
                      {edge.unavailable ? (
                        <span className="edge-unavailable" title={edge.unavailable}>
                          Not available
                        </span>
                      ) : null}
                    </div>
                  ))}
                </div>
              ))}
            </div>
          ))
        )}
      </div>
    </section>
  );
}

export interface ItemDetailScreenProps {
  item: ItemSummary;
  onShowTree: () => void;
  onBack: () => void;
}

export function ItemDetailScreen({ item, onShowTree, onBack }: ItemDetailScreenProps) {
  const { detail: loaded, error } = useItemDetail(item.id);
  // Until the detail arrives, show the summary with empty sections.
  const detail = loaded ?? { ...item, sources: [], uses: [] };
  const sourceGroups = useMemo(() => groupEdges(detail.sources), [detail.sources]);
  const useGroups = useMemo(() => groupEdges(detail.uses), [detail.uses]);

  return (
    <div className="screen detail-screen">
      <div className="detail-toolbar">
        <button type="button" className="btn btn--ghost" onClick={onBack}>
          ← Back to items
        </button>
        <span className="detail-id">{item.id}</span>
      </div>

      <div className="detail-scroll">
        <header className="detail-header">
          <div className="detail-icon-wrap">
            <ItemIcon icon={item.icon} name={item.name} size={80} />
          </div>

          <div className="detail-heading">
            <div className="detail-eyebrow">{item.category}</div>
            <h1 className="detail-title">{item.name}</h1>
            {detail.description ? <p className="detail-description">{detail.description}</p> : null}
            <div className="detail-facts">
              <span className="fact">
                <span className="fact-label">Owned</span>
                <strong>{formatOwned(item.owned)}</strong>
              </span>
              <span className="fact">
                <span className="fact-label">Sell price</span>
                <strong>{formatPrice(item.sellsFor)}</strong>
              </span>
              <span className="fact">
                <span className="fact-label">Found</span>
                <strong
                  className={
                    item.found === false ? "fact-value--bad" : item.found ? "fact-value--good" : ""
                  }
                >
                  {formatFound(item.found)}
                </strong>
              </span>
              {detail.cycleGroup !== undefined ? (
                <span
                  className="fact fact--cycle"
                  title={`Strongly connected production group #${detail.cycleGroup}`}
                >
                  ↻ Part of a production cycle
                </span>
              ) : null}
            </div>
          </div>

          <div className="detail-actions">
            <button type="button" className="btn btn--primary" onClick={onShowTree}>
              Show acquisition tree
            </button>
          </div>
        </header>

        <div className="detail-sections">
          <EdgeSection
            title="How to get it"
            description="Actions, drops, and shops that produce this item."
            groups={sourceGroups}
            emptyText={loaded ? "No known way to obtain this item." : (error ?? "Loading…")}
          />
          <EdgeSection
            title="Used in"
            description="Recipes, actions, and equipment slots that consume it."
            groups={useGroups}
            emptyText={loaded ? "Nothing uses this item." : (error ?? "Loading…")}
          />
        </div>
      </div>
    </div>
  );
}
