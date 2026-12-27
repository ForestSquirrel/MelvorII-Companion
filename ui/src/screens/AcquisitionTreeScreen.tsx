// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import { Background, Controls, Handle, MarkerType, MiniMap, Position, ReactFlow } from "@xyflow/react";
import type { Edge, Node, NodeMouseHandler, NodeProps, NodeTypes } from "@xyflow/react";
import ELK from "elkjs/lib/elk.bundled.js";
import type { ElkNode } from "elkjs/lib/elk-api";
import "@xyflow/react/dist/style.css";
import type { AcquisitionNode, CostKind, IconPath, ItemSummary, TreeOptions, TreePersonal } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { WaysPopup } from "../components/WaysPopup";
import { useGameData } from "../data/GameDataContext";
import { formatNumber } from "../lib/format";
import { countTreeNodes } from "../mock/tree";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { newGoalId } from "../data/planStore";
import { Select } from "../components/Select";

// ---------- Node data ----------

interface ItemNodeData extends Record<string, unknown> {
  kind: "item";
  id: string;
  type: string;
  name: string;
  icon?: IconPath;
  quantity: number;
  owned?: number;
  satisfied?: boolean;
  cost?: CostKind;
  root: boolean;
  personal?: TreePersonal;
}

interface ActionNodeData extends Record<string, unknown> {
  kind: "action";
  /** Set for collapsed groups: number of ways in the group. */
  ways?: number;
  item?: string;
  location?: string[];
  name: string;
  icon?: IconPath;
  skillName?: string;
  skillIcon?: IconPath;
  requirement?: string;
  times?: number;
  approximate?: boolean;
  once?: boolean;
  personal?: TreePersonal;
  onOpenCalc?: (skill: string, row: string) => void;
}

interface LinkNodeData extends Record<string, unknown> {
  kind: "cycle" | "seeAbove";
  id: string;
  name: string;
  icon?: IconPath;
  owned?: number;
  satisfied?: boolean;
}

/** Bank highlight for any item-like node: covered (green) or partly owned (amber). */
function bankClass(owned: number | undefined, satisfied: boolean | undefined): string {
  if (satisfied) return "flow-node--satisfied";
  if (owned && owned > 0) return "flow-node--partial";
  return "";
}

interface MoreNodeData extends Record<string, unknown> {
  kind: "more";
  label: string;
  item?: string;
}

type ItemFlowNode = Node<ItemNodeData, "item">;
type ActionFlowNode = Node<ActionNodeData, "action">;
type CycleFlowNode = Node<LinkNodeData, "cycle">;
type SeeAboveFlowNode = Node<LinkNodeData, "seeAbove">;
type MoreFlowNode = Node<MoreNodeData, "more">;
type TreeFlowNode = ItemFlowNode | ActionFlowNode | CycleFlowNode | SeeAboveFlowNode | MoreFlowNode;

const COST_LABEL: Record<CostKind, string> = { perAction: "", oneTime: "one-time", upkeep: "upkeep", automation: "automation" };

/** "×12", "≈ ×8.5" — expected values are marked and shown with one decimal. */
function formatTimes(times: number | undefined, approximate?: boolean): string {
  if (times === undefined) return "";
  if (!approximate) return `×${formatNumber(Math.ceil(times))}`;
  return `≈ ×${times >= 100 ? formatNumber(Math.round(times)) : times.toFixed(1)}`;
}

/** "45 min", "3.4 h", "2.5 d". */
export function formatHours(h: number): string {
  if (h <= 0) return "0";
  if (h < 1) return `${Math.max(1, Math.round(h * 60))} min`;
  if (h < 48) return `${h.toFixed(h < 10 ? 1 : 0)} h`;
  return `${(h / 24).toFixed(1)} d`;
}

function rateText(perHour: number): string {
  return perHour >= 10 ? `${formatNumber(Math.round(perHour))}/h` : `${perHour.toFixed(2)}/h`;
}

// ---------- Node components ----------

function NodeShell({ kind, extra, children }: { kind: string; extra?: string; children: ReactNode }) {
  return (
    <div className={`flow-node flow-node--${kind}${extra ? ` ${extra}` : ""}`}>
      <Handle type="target" position={Position.Top} className="flow-handle" isConnectable={false} />
      {children}
      <Handle type="source" position={Position.Bottom} className="flow-handle" isConnectable={false} />
    </div>
  );
}

function ItemNode({ data }: NodeProps<ItemFlowNode>) {
  const currency = data.type === "Currency";
  const short = data.owned !== undefined && !data.satisfied ? data.quantity - data.owned : undefined;
  return (
    <NodeShell
      kind="item"
      extra={[bankClass(data.owned, data.satisfied), currency ? "flow-node--currency" : "", data.root ? "flow-node--root" : ""]
        .filter(Boolean)
        .join(" ")}
    >
      <div className="flow-item" title={currency ? undefined : "Click to show this item's tree"}>
        <ItemIcon icon={data.icon} name={data.name} size={26} />
        <div className="flow-item-text">
          <span className="flow-item-name">{data.name}</span>
          <span className="flow-item-meta">
            ×{formatNumber(data.quantity)}
            {data.owned !== undefined ? ` · ${formatNumber(data.owned)} owned` : ""}
            {short !== undefined && short > 0 && data.owned ? ` · need ${formatNumber(short)}` : ""}
          </span>
          {data.personal?.totalHours !== undefined && data.personal.totalHours > 0 ? (
            <span className="flow-time" title="Fastest available way, including its inputs (the part your bank doesn't cover)">
              ⏱ {formatHours(data.personal.totalHours)}
              {data.personal.partial ? " +?" : ""}
            </span>
          ) : null}
        </div>
        {data.satisfied ? <span className="flow-tag flow-tag--good" title="Your bank covers this">✓</span> : null}
        {data.cost && data.cost !== "perAction" ? <span className="flow-tag">{COST_LABEL[data.cost]}</span> : null}
      </div>
    </NodeShell>
  );
}

function ActionNode({ data }: NodeProps<ActionFlowNode>) {
  // Location minus the skill (already shown) and the action name (shown below).
  const place = data.location && data.location.length > 2 ? data.location.slice(1, -1).join(" › ") : undefined;
  const p = data.personal;
  const extra = [data.ways ? "flow-node--group" : "", p?.available === false ? "flow-node--locked" : "", p?.best ? "flow-node--best" : ""]
    .filter(Boolean)
    .join(" ");
  return (
    <NodeShell kind="action" extra={extra || undefined}>
      <div className="flow-action" title={data.location?.join(" › ")}>
        <div className="flow-action-top">
          {data.skillIcon ? <ItemIcon icon={data.skillIcon} name={data.skillName ?? "?"} size={14} /> : null}
          <span className="flow-action-skill">{data.skillName ?? "Action"}</span>
          {data.ways ? (
            <span className="flow-ways" title="Show all ways in this group">
              ▸ {data.ways} ways
            </span>
          ) : null}
          {p?.best ? <span className="flow-tag flow-tag--best">fastest</span> : null}
          {p?.available === false ? <span className="flow-tag flow-tag--locked">locked</span> : null}
          {p?.quest ? (
            <span className="flow-tag flow-tag--quest" title="Opens after quests you can complete from here">
              quest
            </span>
          ) : null}
          <span className="flow-action-times" title={data.approximate ? "Expected value (chance or random amount)" : undefined}>
            {data.once ? "once" : formatTimes(data.times, data.approximate)}
          </span>
        </div>
        <span className="flow-action-name">
          {data.ways ? <span className="flow-best">best: </span> : null}
          {data.name}
        </span>
        {place ? <div className="flow-action-place">{place}</div> : null}
        {data.requirement ? <div className="flow-action-req">{data.requirement}</div> : null}
        {p?.perHour ? (
          <div className="flow-rate">
            <span title="Your rate of this item with your save's levels and modifiers">{rateText(p.perHour)}</span>
            {p.hours !== undefined ? <span title="Time for the amount needed">⏱ {formatHours(p.hours)}</span> : null}
            {p.totalHours !== undefined && p.hours !== undefined && p.totalHours - p.hours > 0.005 ? (
              <span title="Including making the inputs your bank doesn't cover">
                · {formatHours(p.totalHours)} with inputs{p.partial ? " +?" : ""}
              </span>
            ) : null}
            {p.calcSkill && p.calcRow && data.onOpenCalc ? (
              <button
                type="button"
                className="flow-calc-link nodrag"
                title="Open this action in the calculator"
                onClick={(e) => {
                  e.stopPropagation();
                  data.onOpenCalc?.(p.calcSkill!, p.calcRow!);
                }}
              >
                calc ↗
              </button>
            ) : null}
          </div>
        ) : null}
      </div>
    </NodeShell>
  );
}

function CycleNode({ data }: NodeProps<CycleFlowNode>) {
  return (
    <NodeShell kind="cycle" extra={bankClass(data.owned, data.satisfied)}>
      <div className="flow-link" title="Already on this branch: following it would loop">
        <ItemIcon icon={data.icon} name={data.name} size={18} />
        <span>↻ cycle → {data.name}</span>
      </div>
    </NodeShell>
  );
}

function SeeAboveNode({ data }: NodeProps<SeeAboveFlowNode>) {
  return (
    <NodeShell kind="seeAbove" extra={bankClass(data.owned, data.satisfied)}>
      <div className="flow-link flow-link--muted" title="Expanded elsewhere in this tree">
        <ItemIcon icon={data.icon} name={data.name} size={16} />
        <span>see above: {data.name}</span>
      </div>
    </NodeShell>
  );
}

function MoreNode({ data }: NodeProps<MoreFlowNode>) {
  return (
    <NodeShell kind="more">
      <div className="flow-link flow-link--muted">{data.label}</div>
    </NodeShell>
  );
}

const nodeTypes: NodeTypes = {
  item: ItemNode,
  action: ActionNode,
  cycle: CycleNode,
  seeAbove: SeeAboveNode,
  more: MoreNode,
};

function sizeFor(node: AcquisitionNode): { width: number; height: number } {
  switch (node.kind) {
    case "action":
    case "group": {
      const place = node.location && node.location.length > 2;
      return { width: 270, height: 54 + (node.requirement ? 16 : 0) + (place ? 15 : 0) + (node.personal?.perHour ? 18 : 0) };
    }
    case "cycle":
    case "seeAbove":
      return { width: 210, height: 40 };
    case "more":
      return { width: 160, height: 36 };
    default:
      return { width: 230, height: node.kind === "item" && (node.personal?.totalHours ?? 0) > 0 ? 70 : 58 };
  }
}

// ---------- Tree → flow graph ----------

function toFlowNode(node: AcquisitionNode, root: boolean, onOpenCalc?: (skill: string, row: string) => void): TreeFlowNode {
  const base = {
    id: node.key,
    position: { x: 0, y: 0 },
    sourcePosition: Position.Bottom,
    targetPosition: Position.Top,
    style: sizeFor(node),
  };
  switch (node.kind) {
    case "item":
      return {
        ...base,
        type: "item",
        data: {
          kind: "item",
          id: node.ref.id,
          type: node.ref.type,
          name: node.ref.name,
          icon: node.ref.icon,
          quantity: node.quantity,
          owned: node.owned,
          satisfied: node.satisfied,
          cost: node.cost,
          root,
          personal: node.personal,
        },
      };
    case "action":
    case "group":
      return {
        ...base,
        type: "action",
        data: {
          kind: "action",
          ways: node.kind === "group" ? node.hidden : undefined,
          item: node.item,
          location: node.location,
          name: node.ref.name,
          icon: node.ref.icon,
          skillName: node.skill?.name,
          skillIcon: node.skill?.icon,
          requirement: node.requirement,
          times: node.times,
          approximate: node.approximate,
          once: node.once,
          personal: node.personal,
          onOpenCalc,
        },
      };
    case "cycle":
    case "seeAbove":
      return {
        ...base,
        type: node.kind,
        data: { kind: node.kind, id: node.ref.id, name: node.ref.name, icon: node.ref.icon, owned: node.owned, satisfied: node.satisfied },
      } as CycleFlowNode | SeeAboveFlowNode;
    case "more":
      return {
        ...base,
        type: "more",
        data: {
          kind: "more",
          item: node.item,
          label: node.hidden ? `+${node.hidden} more ${node.hidden === 1 ? "way" : "ways"} ▸` : `… ${node.reason ?? "limit"}`,
        },
      };
  }
}

interface FlatTree {
  nodes: TreeFlowNode[];
  edges: Edge[];
}

/** Edges along the fastest available way from the root are drawn green. */
function flattenTree(root: AcquisitionNode, onOpenCalc?: (skill: string, row: string) => void): FlatTree {
  const nodes: TreeFlowNode[] = [];
  const edges: Edge[] = [];
  const visit = (node: AcquisitionNode, isRoot: boolean, onPath: boolean) => {
    nodes.push(toFlowNode(node, isRoot, onOpenCalc));
    if (node.kind !== "item" && node.kind !== "action" && node.kind !== "group") return;
    for (const child of node.children ?? []) {
      const isLink = child.kind === "cycle" || child.kind === "seeAbove";
      const dim = child.kind === "more" || (child.kind === "item" && child.cost !== undefined && child.cost !== "perAction");
      // Item → its best way; action → all its inputs.
      const childOnPath =
        onPath && (node.kind === "item" ? (child.kind === "action" || child.kind === "group") && !!child.personal?.best : child.kind === "item");
      const color = childOnPath ? "#57c98b" : isLink ? "#b08d4f" : "#55637d";
      edges.push({
        id: `${node.key}->${child.key}`,
        source: node.key,
        target: child.key,
        type: "smoothstep",
        markerEnd: { type: MarkerType.ArrowClosed, width: 14, height: 14, color },
        style: childOnPath
          ? { stroke: color, strokeWidth: 2.2 }
          : isLink
            ? { stroke: color, strokeWidth: 1.4, strokeDasharray: "5 4" }
            : dim
              ? { stroke: "#3c475b", strokeWidth: 1.2, strokeDasharray: "2 4" }
              : { stroke: color, strokeWidth: 1.4 },
      });
      visit(child, false, childOnPath);
    }
  };
  visit(root, true, true);
  return { nodes, edges };
}

async function layoutTree(root: AcquisitionNode, onOpenCalc?: (skill: string, row: string) => void): Promise<FlatTree> {
  const flat = flattenTree(root, onOpenCalc);
  const elk = new ELK();
  const graph: ElkNode = {
    id: "acquisition-root",
    layoutOptions: {
      "elk.algorithm": "layered",
      "elk.direction": "DOWN",
      "elk.layered.spacing.nodeNodeBetweenLayers": "56",
      "elk.spacing.nodeNode": "28",
      "elk.spacing.edgeNode": "20",
      "elk.layered.nodePlacement.strategy": "NETWORK_SIMPLEX",
      "elk.layered.crossingMinimization.strategy": "LAYER_SWEEP",
      // Keep children in the host's order (best way first, left to right).
      "elk.layered.considerModelOrder.strategy": "NODES_AND_EDGES",
    },
    children: flat.nodes.map((node) => ({
      id: node.id,
      width: Number(node.style?.width ?? 200),
      height: Number(node.style?.height ?? 50),
    })),
    edges: flat.edges.map((edge) => ({ id: edge.id, sources: [edge.source], targets: [edge.target] })),
  };
  const result = await elk.layout(graph);
  const positions = new Map<string, { x: number; y: number }>();
  for (const child of result.children ?? []) positions.set(child.id, { x: child.x ?? 0, y: child.y ?? 0 });
  return {
    nodes: flat.nodes.map((node) => ({ ...node, position: positions.get(node.id) ?? node.position })),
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
    case "more":
      return "#4b566b";
    default:
      return "#3f5d8c";
  }
}

// ---------- Screen ----------

/** Root summary: time along the fastest available way. */
function TreeSummary({ personal }: { personal: TreePersonal }) {
  if (personal.totalHours === undefined)
    return <p className="tree-summary tree-summary--none">No way with a calculator rate is available to you yet for this item.</p>;
  if (personal.totalHours === 0) return <p className="tree-summary tree-summary--good">Your bank already covers this.</p>;
  return (
    <p className="tree-summary">
      Fastest available way (green path): <strong>≈ {formatHours(personal.totalHours)}</strong> of skilling for what your bank doesn't cover
      {personal.partial ? ", plus some inputs that have no rate yet (shop, combat, quests)" : ""}.
    </p>
  );
}

export interface AcquisitionTreeScreenProps {
  item: ItemSummary;
  onBack: () => void;
  /** Re-root the tree on another item (clicking an item node). */
  onSelectItem: (id: string) => void;
  /** Open an action's row in the calculators. */
  onOpenCalc?: (skill: string, row: string) => void;
}

const DEFAULT_OPTIONS: TreeOptions = {
  quantity: 1,
  alternatives: 4,
  depth: 6,
  quests: true,
  automation: false,
  group: true,
  available: false,
};

export function AcquisitionTreeScreen({ item, onBack, onSelectItem, onOpenCalc }: AcquisitionTreeScreenProps) {
  const { getTree, version } = useGameData();
  const [options, setOptions] = useState<TreeOptions>(DEFAULT_OPTIONS);
  const [state, setState] = useState<{
    key: string;
    viewKey?: string;
    tree?: FlatTree;
    count?: number;
    root?: TreePersonal;
    error?: string;
  }>({ key: "" });
  // The tree is refetched when the save changes (bank counts), but the view only resets when the
  // question changes (item or options): viewKey keys the canvas, requestKey the data.
  const viewKey = `${item.id}|${JSON.stringify(options)}`;
  const requestKey = `${viewKey}|${version}`;
  const [popup, setPopup] = useState<{ item: string; group?: string } | null>(null);

  useEffect(() => {
    let cancelled = false;
    getTree(item.id, options)
      .then(async (root) => {
        const laid = await layoutTree(root, onOpenCalc);
        if (!cancelled)
          setState({ key: requestKey, viewKey, tree: laid, count: countTreeNodes(root), root: root.kind === "item" ? root.personal : undefined });
      })
      .catch((reason: unknown) => {
        if (!cancelled) setState({ key: requestKey, error: reason instanceof Error ? reason.message : "Could not build the tree" });
      });
    return () => {
      cancelled = true;
    };
    // requestKey changes with the save version, so the tree refreshes when the bank does.
  }, [getTree, item.id, options, requestKey, viewKey, onOpenCalc]);

  const onNodeClick: NodeMouseHandler<TreeFlowNode> = (_, node) => {
    const d = node.data;
    if (d.kind === "item" && d.type === "Item" && !d.root) onSelectItem(d.id);
    if ((d.kind === "cycle" || d.kind === "seeAbove") && d.id) onSelectItem(d.id);
    if (d.kind === "action" && d.ways && d.item) setPopup({ item: d.item, group: d.skillName });
    if (d.kind === "more" && d.item) setPopup({ item: d.item });
  };

  const set = <K extends keyof TreeOptions>(key: K, value: TreeOptions[K]) => setOptions((o) => ({ ...o, [key]: value }));
  // Only a new question shows the spinner; background refreshes after a save sync are silent.
  const loading = state.viewKey !== viewKey;

  return (
    <div className="screen tree-screen">
      <header className="screen-header tree-header">
        <div>
          <h1 className="screen-title">How to get {item.name}</h1>
          <p className="screen-subtitle">
            {state.count !== undefined ? `${state.count} nodes · ` : ""}fastest ways for you first · ≈ expected values from chances ·
            green: your bank covers it, amber: you own some · click an item for its own tree
          </p>
          {state.root ? <TreeSummary personal={state.root} /> : null}
        </div>
        <div className="tree-header-right">
          <div className="tree-controls">
            <label className="field field--inline" data-help="tree.amount">
              <span className="field-label">Amount</span>
              <input
                className="input tree-qty"
                type="number"
                min={1}
                value={options.quantity}
                onChange={(e) => set("quantity", Math.max(1, Math.floor(Number(e.target.value) || 1)))}
              />
            </label>
            <label className="field field--inline" data-help="tree.ways">
              <span className="field-label">Ways per item</span>
              <Select className="select" value={options.alternatives} onChange={(v) => set("alternatives", Number(v))}>
                {[1, 2, 3, 4, 6, 8, 12].map((n) => (
                  <option key={n} value={n}>
                    {n}
                  </option>
                ))}
              </Select>
            </label>
            <label className="field field--inline" data-help="tree.depth">
              <span className="field-label">Depth</span>
              <Select className="select" value={options.depth} onChange={(v) => set("depth", Number(v))}>
                {[2, 3, 4, 6, 8, 10].map((n) => (
                  <option key={n} value={n}>
                    {n}
                  </option>
                ))}
              </Select>
            </label>
            <label className="toggle" data-help="tree.group" title="Collapse ways of the same skill into one node">
              <input type="checkbox" checked={options.group} onChange={(e) => set("group", e.target.checked)} />
              Group by skill
            </label>
            <label className="toggle" data-help="tree.available" title="Hide ways you can't do yet (levels, requirements, quests you can't finish yet)">
              <input type="checkbox" checked={options.available} onChange={(e) => set("available", e.target.checked)} />
              Only what I can do
            </label>
            <label className="toggle" data-help="tree.quests" title="Quest rewards as ways to get items (each quest only once)">
              <input type="checkbox" checked={options.quests} onChange={(e) => set("quests", e.target.checked)} />
              Quests
            </label>
            <label className="toggle" data-help="tree.automation" title="Farming automation fees (farmhands are paid in Wine)">
              <input type="checkbox" checked={options.automation} onChange={(e) => set("automation", e.target.checked)} />
              Wine (automation)
            </label>
          </div>
          <AddToPlanButton
            label={`+ Plan: get ×${options.quantity}`}
            title="A goal to get this amount: the Planner makes it the fastest way, inputs first"
            goals={() => [{ id: newGoalId(), kind: "item", item: item.id, quantity: options.quantity, useBank: true }]}
          />
          <button type="button" className="btn btn--ghost" onClick={onBack}>
            ← Item detail
          </button>
        </div>
      </header>

      <div className="tree-canvas">
        {state.error && !loading ? (
          <div className="empty-state">
            <div className="empty-state-title">Could not build the tree</div>
            <div className="empty-state-text">{state.error}</div>
          </div>
        ) : state.tree ? (
          <ReactFlow<TreeFlowNode, Edge>
            key={state.viewKey}
            nodes={state.tree.nodes}
            edges={state.tree.edges}
            nodeTypes={nodeTypes}
            onNodeClick={onNodeClick}
            fitView
            fitViewOptions={{ padding: 0.15, maxZoom: 1 }}
            minZoom={0.1}
            maxZoom={1.8}
            nodesConnectable={false}
            nodesDraggable={false}
            onlyRenderVisibleElements
            edgesFocusable={false}
          >
            <Background color="#2a3446" gap={22} />
            <Controls showInteractive={false} />
            <MiniMap pannable zoomable nodeStrokeWidth={2} nodeColor={miniMapColor} maskColor="rgba(9, 12, 18, 0.72)" />
          </ReactFlow>
        ) : null}
        {loading ? <div className="tree-loading">Building tree…</div> : null}
      </div>
      {popup ? <WaysPopup itemId={popup.item} initialGroup={popup.group} onClose={() => setPopup(null)} /> : null}
    </div>
  );
}
