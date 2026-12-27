// SPDX-License-Identifier: MIT
import type { SlayerTaskInfo } from "../../api/types";
import { formatNumber } from "../../lib/format";
import { ItemIcon } from "../ItemIcon";
import { RichTooltip } from "../RichTooltip";

/** "Kuren 120 / 138" for each master whose current task this is. */
export function slayerTaskText(tasks: SlayerTaskInfo[]): string {
  return tasks.map((t) => `${t.master.name} ${formatNumber(t.progress)} / ${formatNumber(t.length)}`).join(", ");
}

/** Slayer badge next to an enemy's name when it is one of the save's current slayer tasks; hover shows which master and progress. */
export function SlayerTaskMark({ tasks }: { tasks?: SlayerTaskInfo[] }) {
  if (!tasks || tasks.length === 0) return null;
  const card = (
    <div className="item-tooltip">
      <div className="item-tooltip-name">Current Slayer task</div>
      <div className="item-tooltip-category">"On a Slayer task" bonuses apply to this enemy.</div>
      {tasks.map((t) => (
        <div className="rate-row" key={t.master.id}>
          <ItemIcon icon={t.master.icon} name={t.master.name} size={20} />
          <span>{t.master.name}</span>
          <span className="rate-value">
            {formatNumber(t.progress)} / {formatNumber(t.length)} kills
          </span>
        </div>
      ))}
    </div>
  );
  return (
    <RichTooltip className="unfound-bang-trigger" content={card} hoverDelay={80}>
      <span className="slayer-task-mark" aria-label={`Slayer task: ${slayerTaskText(tasks)}`}>
        S
      </span>
    </RichTooltip>
  );
}
