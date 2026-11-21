import { api } from "../api/client";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { PetTooltipCard } from "../components/PetTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber, formatProbability } from "../lib/format";

export function LiveScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const live = useFetch(hostConnected ? api.live : null, `live@${version}`);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Live &amp; Stats needs the tool running</div>
          <div className="empty-state-text">It reads what your character is doing right now.</div>
        </div>
      </div>
    );
  }
  const s = live.value;
  if (!s) return <p className="empty-inline">{live.error ?? "Reading your save…"}</p>;

  return (
    <div className="screen live-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Live &amp; Stats</h1>
          <p className="screen-subtitle">What your character is doing right now, from the save.</p>
        </div>
      </header>

      <div className="live-scroll">
        <div className="live-now">
          <ItemIcon icon={s.actionIcon ?? s.entityIcon} name={s.actionName ?? s.entityName} size={48} />
          <div>
            <div className="live-stat">
              {s.actionName ?? s.entityName}
              <span className="live-sub"> · {s.entityName}</span>
            </div>
            <div className="live-sub">Level {s.level}</div>
          </div>
        </div>

        <div className="live-grid" style={{ marginTop: 16 }}>
          <div className="live-card">
            <h3>Progress</h3>
            <div className="live-rows">
              <div className="live-row">
                <span className="k">XP / h</span>
                <span className="v">{s.xpPerHour != null ? formatNumber(Math.round(s.xpPerHour)) : "—"}</span>
              </div>
              <div className="live-row">
                <span className="k">Next level</span>
                <span className="v">{s.hoursToNextLevel != null ? Hours(s.hoursToNextLevel) : "—"}</span>
              </div>
              {s.activityNote ? (
                <div className="live-row">
                  <span className="k">Next unlock</span>
                  <span className="v">{s.activityNote}</span>
                </div>
              ) : null}
            </div>
          </div>

          <div className="live-card">
            <h3>Current loadout</h3>
            {s.loadout.length === 0 ? (
              <p className="empty-inline">Nothing equipped.</p>
            ) : (
              <div className="live-rows">
                {s.loadout.map((o) => (
                  <div className="live-row" key={o.id}>
                    <ObjectRefChip objectRef={o} />
                  </div>
                ))}
              </div>
            )}
          </div>

          {s.activity ? (
            <div className="live-card">
              <h3>This activity gives / h</h3>
              <div className="live-rows">
                {s.activity.items.map((x, i) => (
                  <div className="live-row" key={`${x.item.id}-${i}`}>
                    <ObjectRefChip objectRef={x.item} />
                    <span className="v">{x.perHour >= 10 ? formatNumber(Math.round(x.perHour)) : x.perHour.toFixed(2)}</span>
                  </div>
                ))}
                {s.activity.items.length === 0 ? <p className="empty-inline">No item drops.</p> : null}
              </div>
            </div>
          ) : null}
        </div>

        <section className="live-pets" style={{ marginTop: 16 }}>
          <h2 className="section-heading">Pets</h2>
          <p className="sim-hint">
            {s.pets.filter((p) => p.obtained).length} / {s.pets.length} obtained. The one for your current activity is highlighted.
          </p>
          <div className="live-grid">
            {s.pets.map((p) => (
              <RichTooltip key={p.id} className="live-pet-trigger" content={<PetTooltipCard pet={p} />} hoverDelay={80}>
                <span
                  className={["live-pet", p.obtained ? "live-pet--got" : "", p.chancePerHour != null ? "live-pet--live" : ""].filter(Boolean).join(" ")}
                >
                  <ItemIcon icon={p.icon} name={p.name} size={22} />
                  <span className="live-pet-info">
                    <span className="live-pet-name">{p.name}</span>
                    {p.chanceHave != null && p.chanceMissing != null ? (
                      <span className="live-sub" title="Cumulative odds at your current XP in this skill">
                        having by now {formatProbability(p.chanceHave)} · not having by now {formatProbability(p.chanceMissing)}
                      </span>
                    ) : null}
                    {p.chancePerHour != null ? (
                      <span className="live-sub" title="Drop chance per hour at your current rate">
                        {(p.chancePerHour * 100).toPrecision(2)}% / h now
                      </span>
                    ) : null}
                  </span>
                </span>
              </RichTooltip>
            ))}
          </div>
        </section>
      </div>
    </div>
  );
}

function Hours(h: number): string {
  return h < 1 ? `${Math.max(1, Math.round(h * 60))} min` : h < 48 ? `${h.toFixed(1)} h` : `${(h / 24).toFixed(1)} d`;
}
