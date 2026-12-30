// SPDX-License-Identifier: MIT
import { createContext, useContext, useLayoutEffect, useState } from "react";
import type { MouseEvent } from "react";
import { Background, Controls, MarkerType, Position, ReactFlow, useReactFlow, useStore } from "@xyflow/react";
import type { Edge, Node } from "@xyflow/react";
import "@xyflow/react/dist/style.css";
import { api } from "../api/client";
import type { GuideNode, GuideQuest, GuideTask, Quest } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { WaysPopup } from "../components/WaysPopup";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

const ShowSources = createContext<(id: string) => void>(() => {});

type PickTask = (key: string) => void;

function Requirement({ node, pick }: { node: GuideNode; pick: PickTask }) {
  const nav = useNavigation();
  const showSources = useContext(ShowSources);
  const { id, type, from, current, target, status } = node;
  const open = id && type === "Item" ? (e: MouseEvent) => e.ctrlKey || e.metaKey ? nav.openItem(id) : showSources(id)
    : id && type === "Enemy" ? () => nav.openEnemy(id)
    : id && (type === "Dungeon" || type === "CombatArea") ? () => nav.openArea(id)
    : undefined;
  const progress = current != null && target != null && status !== "met" && !from
    ? type === "Skill" ? `Now ${formatNumber(current)}` : `${formatNumber(current)} / ${formatNumber(target)}`
    : undefined;
  const tag = status === "met" ? "✓ Met" : status === "planned" ? "From this task" : progress
    ?? (status === "unknown" ? "Check" : status === "needed" ? "Needed" : undefined);
  const label = <>
    {node.icon && <ItemIcon icon={node.icon} size={20} name={node.label} />}
    <span>{node.label}{open && <span className="guide-arrow"> ↗</span>}</span>
    {!from && tag && <small className={`guide-${status}`}>{tag}</small>}
  </>;
  const line = open
    ? <button className="guide-line nodrag" type="button" onClick={open} data-help="quests.source"
        aria-haspopup={type === "Item" ? "dialog" : undefined}>{label}</button>
    : <div className="guide-line">{label}</div>;
  if (!from) return line;
  return <div className="guide-supplied">
    {line}
    <button className="guide-earlier nodrag" type="button" data-help="quests.earlier" onClick={() => pick(from)}>
      From earlier task ↗
    </button>
  </div>;
}

function Branches({ nodes, pick }: { nodes: GuideNode[]; pick: PickTask }) {
  return <ul className="guide-branches">
    {nodes.map((node, i) => <li key={i}>
      <Requirement node={node} pick={pick} />
      {node.children.length > 0 && <Branches nodes={node.children} pick={pick} />}
    </li>)}
  </ul>;
}

// Lay out each goal from its prerequisites on the left to the finished task on the right.
function Graph({ task, pick }: { task: GuideTask; pick: PickTask }) {
  const nodes: Node[] = [];
  const edges: Edge[] = [];
  const [autoFit, setAutoFit] = useState(true);
  let row = 0;
  function place(node: GuideNode, id: string, depth: number): number {
    const method = node.type === "Item" && node.children.length === 1 && node.children[0].type === "Item"
      && node.children[0].id === node.id && node.children[0].status === "action" ? node.children[0] : undefined;
    const children = (method ?? node).children.map((child, i) => {
      const source = id + "/" + i;
      edges.push({
        id: source, source, target: id, type: "smoothstep",
        style: { stroke: "var(--accent)", strokeWidth: 1.6 },
        markerEnd: { type: MarkerType.ArrowClosed, color: "var(--accent)", width: 14, height: 14 },
      });
      return place(child, source, depth + 1);
    });
    const y = children.length ? (children[0] + children[children.length - 1]) / 2 : row++ * 106;
    nodes.push({
      id, position: { x: -depth * 270, y }, className: "guide-node",
      sourcePosition: Position.Right, targetPosition: Position.Left,
      data: { label: <>
        <Requirement node={node} pick={pick} />
        {method && <div className="guide-method">{method.label}</div>}
      </> },
      type: !depth ? "output" : children.length ? "default" : "input",
    });
    return y;
  }
  task.goals.forEach((goal, i) => place(goal, String(i), 0));
  const start = nodes.reduce((a, b) => b.position.x < a.position.x ? b : a).position;
  const stopAutoFit = () => setAutoFit(false);
  return <div className="tree-canvas" data-help="quests.graph">
    <ReactFlow nodes={nodes} edges={edges} minZoom={0.1} nodesDraggable={false} nodesConnectable={false}
      elementsSelectable={false} edgesFocusable={false} onMove={event => { if (event) stopAutoFit(); }}>
      {autoFit && <GuideViewport left={start.x} firstY={start.y} height={row * 106} />}
      <Background color="var(--border-strong)" gap={22} />
      <Controls showInteractive={false} onZoomIn={stopAutoFit} onZoomOut={stopAutoFit} onFitView={stopAutoFit} />
    </ReactFlow>
  </div>;
}

// Follow the changing canvas size during sidebar transitions until the user pans or zooms.
function GuideViewport({ left, firstY, height }: { left: number; firstY: number; height: number }) {
  const { setViewport, viewportInitialized } = useReactFlow();
  const canvasWidth = useStore(s => s.width);
  const canvasHeight = useStore(s => s.height);
  useLayoutEffect(() => {
    if (!viewportInitialized || !canvasWidth || !canvasHeight) return;
    const available = canvasWidth - 68; // Leave room for zoom controls on the left.
    const width = 214 - left;
    const zoom = Math.max(0.72, Math.min(1, available / width, (canvasHeight - 20) / height));
    const spare = canvasHeight - height * zoom;
    const firstTop = canvasHeight / 2 - (firstY + 48) * zoom;
    void setViewport({
      x: 52 + Math.max(0, (available - width * zoom) / 2) - left * zoom,
      y: spare >= 20 ? spare / 2 : Math.max(spare - 10, Math.min(10, firstTop)),
      zoom,
    });
  }, [canvasWidth, canvasHeight, left, firstY, height, setViewport, viewportInitialized]);
  return null;
}

function levelsFor(chain: GuideQuest[]) {
  const levels = new Map<string, { node: GuideNode; key: string }>();
  function visit(node: GuideNode, key: string) {
    if (node.status === "choice") return;
    if (node.type === "Skill" && node.id && node.target && node.target > (levels.get(node.id)?.node.target ?? 0))
      levels.set(node.id, { node, key });
    node.children.forEach(child => visit(child, key));
  }
  for (const q of chain) for (const task of q.tasks) task.goals.forEach(goal => visit(goal, task.key));
  return [...levels.values()];
}

// A later quest can reward a material needed now, even beyond the end of the displayed guide.
function rewardNotes(quests: Quest[], currentId: string) {
  const later = new Set([currentId]);
  for (const id of later) {
    for (const q of quests) {
      if (q.requirements.some((r, i) => r.ref?.type === "Quest" && r.ref.id === id
        && !r.or && !q.requirements[i + 1]?.or)) later.add(q.id);
    }
  }
  const notes = new Map<string, string>();
  for (const q of quests) {
    if (q.state === "Claimed") notes.set(q.id, "Reward already claimed");
    else if (later.has(q.id)) notes.set(q.id, "Reward after this task");
  }
  return notes;
}

export function QuestGuide({ quest, quests, focusStep, onBack }: { quest: Quest; quests: Quest[]; focusStep?: number; onBack: () => void }) {
  const { version } = useGameData();
  const guide = useFetch(() => api.questGuide(quest.id), `${quest.id}@${version}`);
  const [selected, pick] = useState<string>();
  const [tasksOpen, setTasksOpen] = useState(true);
  const [graph, setGraph] = useState(false);
  const [sources, setSources] = useState<string>();
  const chain = guide.value ?? [];
  const tasks = chain.flatMap(q => q.tasks.map(task => ({ q, task })));
  const active = tasks.find(t => t.task.key === selected)
    ?? tasks.find(t => focusStep != null && t.q.id === quest.id && t.task.step === focusStep + 1)
    ?? tasks[0];
  const task = active?.task;
  const detail = quests.find(q => q.id === active?.q.id);
  const levels = levelsFor(chain);
  const taskKey = task?.key;
  useLayoutEffect(() => {
    if (tasksOpen && taskKey) document.getElementById("guide-" + taskKey)?.scrollIntoView({ block: "nearest" });
  }, [tasksOpen, taskKey]);
  return <div className="screen quest-guide">
    <header className="screen-header">
      <div>
        <h1 className="screen-title">{quest.name} · {quest.state === "Claimed" ? "Completed quest" : "Quest guide"}</h1>
        {quest.description && <p className="screen-subtitle">{quest.description}</p>}
      </div>
      <button type="button" className="btn btn--ghost" onClick={onBack} data-help="quests.back">← Quests</button>
    </header>
    {guide.error && <p className="empty-inline">{guide.error}</p>}
    {!guide.value && guide.loading && <p className="empty-inline">Loading guide…</p>}
    {levels.length > 0 && <div className="guide-levels">
      <strong>Levels along this route</strong>
      {levels.map(({ node, key }) => <button key={node.id} type="button" data-help="quests.level"
        className={`guide-level guide-${node.status}`} onClick={() => pick(key)}>
        <ItemIcon icon={node.icon} name={node.label} size={16} />{node.label}{node.status === "met" && " ✓"}
      </button>)}
    </div>}
    {task && active ? <div className="guide-body">
      <nav id="guide-tasks" className="guide-tasks" aria-label="Quest tasks" inert={!tasksOpen}>
        {chain.map(q => <section key={q.id}>
          <h2>{q.name}</h2>
          {q.tasks.map(t => <button type="button" id={"guide-" + t.key} key={t.key} data-help="quests.task"
            aria-current={t.key === task.key ? "step" : undefined} onClick={() => pick(t.key)}>
            <span>{t.step ? `${t.step}.${t.task}` : "•"}</span>
            <span>{t.goals[0]?.label ?? "Continue quest"}{t.goals.length > 1 && ` +${t.goals.length - 1}`}</span>
          </button>)}
        </section>)}
      </nav>
      <section className="guide-detail">
        <div className="guide-heading">
          <button type="button" className="btn btn--ghost guide-toggle" data-help="quests.toggleTasks"
            aria-controls="guide-tasks" aria-expanded={tasksOpen}
            aria-label={tasksOpen ? "Hide tasks" : "Show tasks"} onClick={() => setTasksOpen(!tasksOpen)}>
            <span aria-hidden="true">{tasksOpen ? "«" : "»"}</span>Tasks
          </button>
          <div>
            <h2>{active.q.name}{task.step > 0 && ` · Step ${task.step}, task ${task.task}`}</h2>
            <p className="screen-subtitle">{detail?.steps[task.step - 1]?.description}</p>
          </div>
          {task.goals.length > 0 && <button className="btn btn--ghost" type="button" data-help="quests.view"
            onClick={() => setGraph(!graph)}>{graph ? "Show list" : "Show graph"}</button>}
        </div>
        <ShowSources.Provider value={setSources}>
          {task.goals.length === 0 ? <p className="empty-inline">Continue this step in the game.</p>
            : graph ? <Graph key={task.key} task={task} pick={pick} />
            : <div className="guide-list" key={task.key}><Branches nodes={task.goals} pick={pick} /></div>}
        </ShowSources.Provider>
        <div className="guide-note">{quest.state === "Claimed" ? "Original tasks for reference." : "Base quantities for unfinished tasks."} Select an item to see all sources.</div>
      </section>
      {sources && <WaysPopup itemId={sources} onClose={() => setSources(undefined)}
        questRewards={rewardNotes(quests, active.q.id)} />}
    </div> : guide.value && <div className="guide-list">
      <h2>No remaining tasks</h2>
      <ol className="quest-steps">{quest.steps.map(step => <li key={step.id} className="quest-step">
        {step.description}
      </li>)}</ol>
    </div>}
  </div>;
}
