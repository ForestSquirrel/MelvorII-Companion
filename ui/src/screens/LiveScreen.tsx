import { api } from "../api/client";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { PetTooltipCard } from "../components/PetTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import type { LivePet } from "../api/types";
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

        <PetsSection pets={s.pets} />
      </div>
    </div>
  );
}

function Hours(h: number): string {
  return h < 1 ? `${Math.max(1, Math.round(h * 60))} min` : h < 48 ? `${h.toFixed(1)} h` : `${(h / 24).toFixed(1)} d`;
}

function PetsSection({ pets }: { pets: LivePet[] }) {
  const got = pets.filter((p) => p.obtained);
  // The pet for the current activity first, then the most "overdue" ones.
  const missing = pets
    .filter((p) => !p.obtained)
    .sort((a, b) => Number(b.chancePerHour != null) - Number(a.chancePerHour != null) || (b.chanceHave ?? -1) - (a.chanceHave ?? -1));
  const pct = pets.length > 0 ? (got.length / pets.length) * 100 : 0;

  return (
    <section className="live-pets">
      <div className="pets-head">
        <h2 className="section-heading">Pets</h2>
        <div className="pets-progress" title={`${got.length} of ${pets.length} pets obtained`}>
          <div className="pets-progress-bar">
            <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
          </div>
          <span className="pets-progress-label">
            <strong>{got.length}</strong> / {pets.length}
          </span>
        </div>
      </div>

      {missing.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Still hunting <span className="pets-group-count">{missing.length}</span>
          </h3>
          <div className="pets-grid">
            {missing.map((p) => (
              <PetTile key={p.id} pet={p} />
            ))}
          </div>
        </>
      ) : null}

      {got.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Collected <span className="pets-group-count">{got.length}</span>
          </h3>
          <div className="pets-grid">
            {got.map((p) => (
              <PetTile key={p.id} pet={p} />
            ))}
          </div>
        </>
      ) : null}
    </section>
  );
}

function PetTile({ pet: p }: { pet: LivePet }) {
  const live = p.chancePerHour != null;
  const cls = ["pet-tile", p.obtained ? "pet-tile--got" : "pet-tile--missing", live ? "pet-tile--live" : ""].filter(Boolean).join(" ");
  return (
    <RichTooltip className="pet-tile-trigger" content={<PetTooltipCard pet={p} />} hoverDelay={80}>
      <div className={cls}>
        <div className="pet-tile-icon">
          <ItemIcon icon={p.icon} name={p.name} size={36} />
          {p.obtained ? (
            <span className="pet-tile-check" aria-label="Obtained">
              ✓
            </span>
          ) : null}
        </div>
        <div className="pet-tile-body">
          <div className="pet-tile-name">{p.name}</div>
          {live ? (
            <span className="pet-tile-live" title="Drop chance per hour at your current rate">
              <span className="pet-tile-dot" />
              {(p.chancePerHour! * 100).toPrecision(2)}% / h now
            </span>
          ) : null}
          {!p.obtained && p.chanceHave != null ? (
            <div className="pet-tile-luck" title="Odds you'd have it by now at your total XP in this skill">
              <div className="pet-tile-luck-bar">
                <div className="pet-tile-luck-fill" style={{ width: `${Math.min(100, p.chanceHave * 100)}%` }} />
              </div>
              <span className="pet-tile-luck-label">{formatProbability(p.chanceHave)} by now</span>
            </div>
          ) : null}
          {p.obtained ? <span className="pet-tile-status">Obtained</span> : null}
          {!p.obtained && p.chanceHave == null && !live ? <span className="pet-tile-status">Not found yet</span> : null}
        </div>
      </div>
    </RichTooltip>
  );
}
