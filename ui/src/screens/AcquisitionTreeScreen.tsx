import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import { Background, Controls, Handle, MarkerType, MiniMap, Position, ReactFlow } from "@xyflow/react";
import type { Edge, Node, NodeProps, NodeTypes } from "@xyflow/react";
import ELK from "elkjs/lib/elk.bundled.js";
import type { ElkNode } from "elkjs/lib/elk-api";
import "@xyflow/react/dist/style.css";
import type { AcquisitionNode, IconPath } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { formatNumber } from "../lib/format";
import { acquisitionTree, acquisitionTreeRootName, countTreeNodes } from "../mock/tree";

interface ItemNodeData extends Record<string, unknown> {
  kind: "item";
  name: string;
  icon?: IconPath;
  quantity: number;
  owned?: number;
}

interface ActionNodeData extends Record<string, unknown> {
  kind: "action";
  name: string;
  skillName?: string;
  requirement?: string;
}

interface CycleNodeData extends Record<string, unknown> {
  kind: "cycle";
  name: string;
  icon?: IconPath;
}

interface SeeAboveNodeData extends Record<string, unknown> {
  kind: "seeAbove";
  name: string;
}

type ItemFlowNode = Node<ItemNodeData, "item">;
type ActionFlowNode = Node<ActionNodeData, "action">;
type CycleFlowNode = Node<CycleNodeData, "cycle">;
type SeeAboveFlowNode = Node<SeeAboveNodeData, "seeAbove">;
type TreeFlowNode = ItemFlowNode | ActionFlowNode | CycleFlowNode | SeeAboveFlowNode;

function NodeShell({ kind, children }: { kind: string; children: ReactNode }) {
  return (
    <div className={`flow-node flow-node--${kind}`}>
      <Handle type="target" position={Position.Top} className="flow-handle" isConnectable={false} />
      {children}
      <Handle
        type="source"
        position={Position.Bottom}
        className="flow-handle"
        isConnectable={false}
      />
    </div>
  );
}

function ItemNode({ data }: NodeProps<ItemFlowNode>) {
  return (
    <NodeShell kind="item">
      <div className="flow-item">
        <ItemIcon icon={data.icon} name={data.name} size={26} />
        <div className="flow-item-text">
          <span className="flow-item-name">{data.name}</span>
          <span className="flow-item-meta">
            ×{formatNumber(data.quantity)}
            {data.owned !== undefined ? ` · ${formatNumber(data.owned)} owned` : ""}
          </span>
        </div>
      </div>
    </NodeShell>
  );
}

function ActionNode({ data }: NodeProps<ActionFlowNode>) {
  return (
    <NodeShell kind="action">
      <div className="flow-action">
        <div className="flow-action-top">
          <span className="flow-action-skill">{data.skillName ?? "Action"}</span>
          <span className="flow-action-name">{data.name}</span>
        </div>
        {data.requirement ? <div className="flow-action-req">{data.requirement}</div> : null}
      </div>
    </NodeShell>
  );
}

function CycleNode({ data }: NodeProps<CycleFlowNode>) {
  return (
    <NodeShell kind="cycle">
      <div className="flow-link">
        <ItemIcon icon={data.icon} name={data.name} size={18} />
        <span>↻ cycle → {data.name}</span>
      </div>
    </NodeShell>
  );
}

function SeeAboveNode({ data }: NodeProps<SeeAboveFlowNode>) {
  return (
    <NodeShell kind="seeAbove">
      <div className="flow-link flow-link--muted">see above: {data.name}</div>
    </NodeShell>
  );
}

const nodeTypes: NodeTypes = {
  item: ItemNode,
  action: ActionNode,
  cycle: CycleNode,
  seeAbove: SeeAboveNode,
};

function sizeForKind(type: TreeFlowNode["type"]): { width: number; height: number } {
  switch (type) {
    case "action":
      return { width: 240, height: 64 };
    case "cycle":
      return { width: 200, height: 46 };
    case "seeAbove":
      return { width: 180, height: 40 };
    default:
      return { width: 214, height: 58 };
  }
}

function toFlowNode(node: AcquisitionNode): TreeFlowNode {
  const base = {
    id: node.key,
    position: { x: 0, y: 0 },
    sourcePosition: Position.Bottom,
    targetPosition: Position.Top,
  };

  switch (node.kind) {
    case "item": {
      const size = sizeForKind("item");
      return {
        ...base,
        type: "item",
        style: size,
        data: {
          kind: "item",
          name: node.ref.name,
          icon: node.ref.icon,
          quantity: node.quantity,
          owned: node.owned,
        },
      };
    }
    case "action": {
      const size = sizeForKind("action");
      const colonIndex = node.ref.name.indexOf(":");
      const inferredKind = colonIndex > 0 ? node.ref.name.slice(0, colonIndex) : "Action";
      const name =
        colonIndex > 0 ? node.ref.name.slice(colonIndex + 1).trim() : node.ref.name;
      return {
        ...base,
        type: "action",
        style: size,
        data: {
          kind: "action",
          name,
          skillName: node.skill?.name ?? inferredKind,
          requirement: node.requirement,
        },
      };
    }
    case "cycle": {
      const size = sizeForKind("cycle");
      return {
        ...base,
        type: "cycle",
        style: size,
        data: { kind: "cycle", name: node.ref.name, icon: node.ref.icon },
      };
    }
    case "seeAbove": {
      const size = sizeForKind("seeAbove");
      return {
        ...base,
        type: "seeAbove",
        style: size,
        data: { kind: "seeAbove", name: node.ref.name },
      };
    }
  }
}

interface FlatTree {
  nodes: TreeFlowNode[];
  edges: Edge[];
}

function flattenTree(root: AcquisitionNode): FlatTree {
  const nodes: TreeFlowNode[] = [];
  const edges: Edge[] = [];

  const visit = (node: AcquisitionNode) => {
    nodes.push(toFlowNode(node));
    if (node.kind === "cycle" || node.kind === "seeAbove") return;

    for (const child of node.children) {
      const isLink = child.kind === "cycle" || child.kind === "seeAbove";
      edges.push({
        id: `${node.key}->${child.key}`,
        source: node.key,
        target: child.key,
        type: "smoothstep",
        markerEnd: {
          type: MarkerType.ArrowClosed,
          width: 14,
          height: 14,
          color: isLink ? "#b08d4f" : "#55637d",
        },
        style: isLink
          ? { stroke: "#b08d4f", strokeWidth: 1.4, strokeDasharray: "5 4" }
          : { stroke: "#55637d", strokeWidth: 1.4 },
      });
      visit(child);
    }
  };

  visit(root);
  return { nodes, edges };
}

async function layoutTree(root: AcquisitionNode): Promise<FlatTree> {
  const flat = flattenTree(root);
  const elk = new ELK();

  const graph: ElkNode = {
    id: "acquisition-root",
    layoutOptions: {
      "elk.algorithm": "layered",
      "elk.direction": "DOWN",
      "elk.layered.spacing.nodeNodeBetweenLayers": "64",
      "elk.spacing.nodeNode": "36",
      "elk.spacing.edgeNode": "24",
      "elk.layered.nodePlacement.strategy": "NETWORK_SIMPLEX",
      "elk.layered.crossingMinimization.strategy": "LAYER_SWEEP",
    },
    children: flat.nodes.map((node) => {
      const size = sizeForKind(node.type);
      return { id: node.id, width: size.width, height: size.height };
    }),
    edges: flat.edges.map((edge) => ({
      id: edge.id,
      sources: [edge.source],
      targets: [edge.target],
    })),
  };

  const result = await elk.layout(graph);
  const positions = new Map<string, { x: number; y: number }>();
  for (const child of result.children ?? []) {
    positions.set(child.id, { x: child.x ?? 0, y: child.y ?? 0 });
  }

  return {
    nodes: flat.nodes.map((node) => ({
      ...node,
      position: positions.get(node.id) ?? node.position,
    })),
    edges: flat.edges,
  };
}

function miniMapColor(node: Node): string {
  switch (node.type) {
    case "action":
      return "#3f7a5e";
    case "cycle":
      return "#8a6d3b";
    case "seeAbove":
      return "#4b566b";
    default:
      return "#3f5d8c";
  }
}

export interface AcquisitionTreeScreenProps {
  onBack: () => void;
}

export function AcquisitionTreeScreen({ onBack }: AcquisitionTreeScreenProps) {
  const [tree, setTree] = useState<FlatTree | null>(null);
  const [error, setError] = useState<string | null>(null);
  const nodeCount = countTreeNodes(acquisitionTree);

  useEffect(() => {
    let cancelled = false;
    layoutTree(acquisitionTree)
      .then((result) => {
        if (!cancelled) setTree(result);
      })
      .catch((reason: unknown) => {
        if (!cancelled) {
          setError(reason instanceof Error ? reason.message : "Layout failed");
        }
      });
    return () => {
      cancelled = true;
    };
  }, []);

  return (
    <div className="screen tree-screen">
      <header className="screen-header tree-header">
        <div>
          <h1 className="screen-title">Acquisition tree</h1>
          <p className="screen-subtitle">
            {acquisitionTreeRootName} · {nodeCount} nodes · top-down layered layout (elkjs)
          </p>
        </div>
        <div className="tree-header-right">
          <div className="tree-legend" aria-hidden="true">
            <span className="legend-item">
              <span className="legend-swatch legend-swatch--item" /> item
            </span>
            <span className="legend-item">
              <span className="legend-swatch legend-swatch--action" /> action
            </span>
            <span className="legend-item">
              <span className="legend-swatch legend-swatch--cycle" /> cycle
            </span>
            <span className="legend-item">
              <span className="legend-swatch legend-swatch--seeabove" /> see above
            </span>
          </div>
          <button type="button" className="btn btn--ghost" onClick={onBack}>
            ← Back to item detail
          </button>
        </div>
      </header>

      <div className="tree-canvas">
        {error ? (
          <div className="empty-state">
            <div className="empty-state-title">Could not lay out the tree</div>
            <div className="empty-state-text">{error}</div>
          </div>
        ) : tree ? (
          <ReactFlow<TreeFlowNode, Edge>
            nodes={tree.nodes}
            edges={tree.edges}
            nodeTypes={nodeTypes}
            fitView
            fitViewOptions={{ padding: 0.18 }}
            minZoom={0.2}
            maxZoom={1.8}
            nodesConnectable={false}
            edgesFocusable={false}
          >
            <Background color="#2a3446" gap={22} />
            <Controls showInteractive={false} />
            <MiniMap
              pannable
              zoomable
              nodeStrokeWidth={2}
              nodeColor={miniMapColor}
              maskColor="rgba(9, 12, 18, 0.72)"
            />
          </ReactFlow>
        ) : (
          <div className="tree-loading">Laying out tree with elkjs…</div>
        )}
      </div>
    </div>
  );
}
