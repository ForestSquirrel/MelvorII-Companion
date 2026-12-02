import { useEffect, useState } from "react";
import type { LiveAurora } from "../api/types";
import { EffectText } from "./EffectText";
import { ItemIcon } from "./ItemIcon";
import { RichTooltip } from "./RichTooltip";

/** "2 h 11 m", "4 m 03 s", "12 s". */
function formatDuration(seconds: number): string {
  const s = Math.max(0, Math.round(seconds));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const sec = s % 60;
  if (h > 0) return `${h} h ${String(m).padStart(2, "0")} m`;
  if (m > 0) return `${m} m ${String(sec).padStart(2, "0")} s`;
  return `${sec} s`;
}

/** Seconds since the save was written, ticking once a second (0 without a timestamp). */
function useSinceSave(savedAt: string | undefined): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, []);
  if (!savedAt) return 0;
  const t = Date.parse(savedAt);
  return Number.isNaN(t) ? 0 : Math.max(0, (now - t) / 1000);
}

/** Time left on an aurora's charges; only the trained skill's timer runs, so only that one counts down. */
function auroraLeft(a: LiveAurora, since: number): number | undefined {
  if (a.secondsLeft == null) return undefined;
  return a.status === "active" && a.training ? Math.max(0, a.secondsLeft - since) : a.secondsLeft;
}

/** Until the trained skill's next 60 s roll (wraps every minute). */
function nextRoll(a: LiveAurora, since: number): number | undefined {
  if (a.secondsToRoll == null) return undefined;
  if (!a.training) return a.secondsToRoll;
  const left = a.secondsToRoll - since;
  return left >= 0 ? left : 60 - (-left % 60);
}

function AuroraTooltip({ aurora: a, since }: { aurora: LiveAurora; since: number }) {
  const left = auroraLeft(a, since);
  const roll = nextRoll(a, since);
  return (
    <div className="aurora-tip">
      <div className="aurora-tip-head">
        <ItemIcon icon={a.icon} name={a.name} size={28} />
        <div>
          <div className="aurora-tip-name">{a.name}</div>
          <div className="live-sub">{a.skillName}</div>
        </div>
      </div>
      <div className="aurora-tip-lines">
        {a.bonuses.map((l, i) => (
          <div key={i}>
            <EffectText line={l} />
          </div>
        ))}
      </div>
      <div className="live-sub aurora-tip-foot">
        {a.status === "active" ? (
          <>
            Active: {a.chargesLeft} / {a.charges} charges, about {formatDuration(left ?? 0)} of {a.skillName} left.
            {a.training ? "" : " Paused while you train something else."}
          </>
        ) : a.status === "held" ? (
          <>Rolled and waiting: activate it in game for {formatDuration(left ?? 0)} of bonuses ({a.chargesLeft} charges).</>
        ) : a.unlocked ? (
          <>
            {(a.chancePerRoll * 100).toPrecision(2)}% chance every minute of {a.skillName}
            {roll != null && a.training ? ` · next roll in ${formatDuration(roll)}` : ""}.
          </>
        ) : (
          <>Locked: needs {a.requirement ?? "its requirements"}.</>
        )}
      </div>
    </div>
  );
}

/** Small pill for the skill being trained: its aurora's state and timer. */
export function AuroraBadge({ aurora: a, savedAt }: { aurora: LiveAurora; savedAt?: string }) {
  const since = useSinceSave(savedAt);
  if (!a.unlocked && a.status === "none") return null;
  const left = auroraLeft(a, since);
  const roll = nextRoll(a, since);
  const cls = ["aurora-badge", `aurora-badge--${a.status}`].join(" ");
  return (
    <RichTooltip content={<AuroraTooltip aurora={a} since={since} />} hoverDelay={80}>
      <span className={cls}>
        <ItemIcon icon={a.icon} name={a.name} size={18} />
        {a.status === "active" ? (
          <>
            {a.name} <strong>{formatDuration(left ?? 0)}</strong>
          </>
        ) : a.status === "held" ? (
          <>{a.name} ready to activate</>
        ) : (
          <>Aurora roll in {formatDuration(roll ?? 60)}</>
        )}
      </span>
    </RichTooltip>
  );
}

/** Live & Stats card: active / held auroras with timers, then the others (can roll / locked). */
export function AurorasCard({ auroras, savedAt }: { auroras: LiveAurora[]; savedAt?: string }) {
  const since = useSinceSave(savedAt);
  const held = auroras.filter((a) => a.status !== "none");
  const waiting = auroras.filter((a) => a.status === "none" && a.unlocked);
  const locked = auroras.filter((a) => a.status === "none" && !a.unlocked);
  return (
    <div className="live-card aurora-card">
      <h3>Auroras</h3>
      <div className="live-rows">
        {held.map((a) => {
          const left = auroraLeft(a, since);
          return (
            <RichTooltip key={a.id} content={<AuroraTooltip aurora={a} since={since} />} hoverDelay={80}>
              <div className="live-row aurora-row">
                <span className="k live-skill-xp">
                  <ItemIcon icon={a.icon} name={a.name} size={18} />
                  {a.skillName}
                  <span className={`aurora-status aurora-status--${a.status}`}>{a.status === "active" ? "active" : "ready"}</span>
                </span>
                <span className="v">
                  {formatDuration(left ?? 0)}
                  <span className="live-sub">
                    {" "}
                    · {a.chargesLeft}/{a.charges}
                    {a.status === "active" && !a.training ? " · paused" : ""}
                  </span>
                </span>
              </div>
            </RichTooltip>
          );
        })}
        {held.length === 0 ? <p className="empty-inline">No aurora rolled right now.</p> : null}
      </div>
      {waiting.length > 0 ? (
        <div className="aurora-group">
          <span className="live-sub">Can roll ({waiting.length})</span>
          <div className="aurora-icons">
            {waiting.map((a) => (
              <RichTooltip key={a.id} content={<AuroraTooltip aurora={a} since={since} />} hoverDelay={80}>
                <span className={a.training ? "aurora-icon aurora-icon--training" : "aurora-icon"}>
                  <ItemIcon icon={a.skillIcon} name={a.skillName} size={22} />
                </span>
              </RichTooltip>
            ))}
          </div>
        </div>
      ) : null}
      {locked.length > 0 ? (
        <div className="aurora-group">
          <span className="live-sub">Locked ({locked.length})</span>
          <div className="aurora-icons">
            {locked.map((a) => (
              <RichTooltip key={a.id} content={<AuroraTooltip aurora={a} since={since} />} hoverDelay={80}>
                <span className="aurora-icon aurora-icon--locked">
                  <ItemIcon icon={a.skillIcon} name={a.skillName} size={22} />
                </span>
              </RichTooltip>
            ))}
          </div>
        </div>
      ) : null}
    </div>
  );
}
