// SPDX-License-Identifier: MIT
import type { JobStatus, WorldPlanResult, WorldTrack } from "../../api/types";
import { activity, type RoutePart } from "../plannerRoute";
import type { HorizonFrame } from "./horizon-bar";

const clamp = (n: number) => Number.isFinite(n) ? Math.min(1, Math.max(0, n)) : 0;

function base(goal: string, revision: string, progress: number): HorizonFrame {
  const p = clamp(progress);
  return {
    goal, revision, planning: false, progress: p, interval: 0,
    nodes: [{ id: "start", x: 0, y: .65, label: "" }, { id: "now", x: 1, y: .44, label: "" }],
    edges: [], trail: ["start", "now"], plan: ["now"], horizon: 5, goalX: 2,
  };
}

export function planningFrame(job: JobStatus<WorldPlanResult>) {
  const frame = base("job", job.jobId + "/" + job.phase, job.fraction);
  frame.planning = true;
  return frame;
}

// Weight completed work by the original estimates. The remaining view zeroes
// completed parts, and the tracker only reports hours left on the active goal.
export function followingFrame(track: WorldTrack, part?: RoutePart, activeAction?: string, parts?: RoutePart[]) {
  const complete = track.status === "complete";
  const revision = [track.trackingId, track.saves, track.lastSave, track.status, part?.index].join("/");
  const route = parts ?? (part ? [part] : []);
  const weight = (p: RoutePart) => Math.max(0, p.quote.hours ?? 0);
  const total = route.reduce((sum, p) => sum + weight(p), 0);
  const before = route.reduce((sum, p) => p.done ? sum + (total ? weight(p) : 1) : sum, 0);
  const hoursLeft = track.planHours;
  const estimate = part && weight(part) > 0 && hoursLeft != null && !track.noteId
    ? clamp(1 - hoursLeft / weight(part)) : part?.fraction ?? 0;
  const progress = (before + estimate * (total && part ? weight(part) : 1)) / (total || route.length || 1);
  const frame = base(track.trackingId ?? "following", revision, complete ? 1 : Math.min(.99, progress));
  if (complete) {
    frame.goalX = 1;
    return frame;
  }
  const guide = track.combatStep ?? track.guildStep ?? track.remaining?.next;
  const instruction = track.combatStep?.what ?? track.guildStep?.what ?? track.next ?? guide?.what;
  const blocked = track.noteId || track.status === "waiting for source" || track.status === "waiting for sale"
    || track.status === "off track" || track.status === "needs assignments";
  // A stale original route must not be drawn over a changed instruction.
  const rows = blocked ? [] : track.remaining?.stretches ?? (track.saves ? [] : part?.rows ?? []);
  const labels = rows.slice(0, 24).map(activity);
  if (instruction) labels[0] = instruction;
  const { nodes, plan, edges } = frame;
  for (const [i, label] of labels.entries()) {
    const id = "step-" + i;
    // Depth is order, not elapsed time. The vertical lanes separate moves.
    nodes.push({ id, label, x: i + 2, y: [.7, .33, .54, .17, .41, .81][i % 6] });
    edges.push([plan[plan.length - 1], id]);
    plan.push(id);
  }
  const more = rows.length > labels.length || track.remaining?.moreSteps || blocked || !part?.quote.reached
    || route.some(p => !p.done && !p.current);
  frame.goalX = 1 + Math.max(1, labels.length + (more ? 1 : 0));

  // A quoted alternative is only a first move. End its branch there instead
  // of guessing where it would rejoin the selected route.
  const alternatives = track.saves ? [] : part?.quote.bestWays ?? [];
  const responses = track.responses ?? (!track.saves ? part?.quote.confidence?.responses : undefined);
  const options = new Set([
    ...alternatives.filter(a => a.hours != null && !a.reason && a.id !== rows[0]?.rowId).map(a => a.name),
    ...(responses ?? []).map(r => r.what),
  ]);
  if (!blocked && labels.length) {
    options.delete(labels[0]);
    if (rows[0]) options.delete(activity(rows[0]));
    for (const [i, label] of [...options].slice(0, 4).entries()) {
      const id = "option-" + i;
      nodes.push({ id, label, x: 2, y: [.18, .41, .92, .02][i] });
      edges.push(["now", id]);
    }
  }

  // A run matching the save can advance a dashed estimate up to the next
  // action. Never predict a purchase, checklist confirmation or manual step.
  const first = rows[0];
  const hours = guide?.untilHours ?? (first && first.to - first.from);
  const action = first && (first.work?.enemy?.name ?? activity(first));
  if (first?.kind === "run" && (!guide || guide.kind === "run") && activeAction
      && (action === activeAction || action.startsWith(activeAction + " ("))
      && (track.status === "on plan" || track.status === "ahead" || track.status === "behind")
      && hours > 0 && Number.isFinite(hours) && part && (part.fraction != null || total > 0)) {
    frame.interval = hours * 3600;
    if (total > 0) frame.stepShare = Math.min(hours, weight(part) * (1 - estimate)) / total;
  }
  return frame;
}
