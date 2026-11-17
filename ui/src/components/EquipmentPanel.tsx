import type { EquipmentInfo, Stat } from "../api/types";

function groupStats(stats: Stat[]): [string, Stat[]][] {
  const byCat = new Map<string, Stat[]>();
  for (const s of stats) {
    const list = byCat.get(s.category);
    if (list) list.push(s);
    else byCat.set(s.category, [s]);
  }
  return [...byCat.entries()];
}

/** Gear: slot, requirement, stats by category, effects and special attacks. */
export function EquipmentPanel({ equipment, title = "Equipment" }: { equipment: EquipmentInfo; title?: string }) {
  return (
    <section className="panel equip-panel">
      <header className="panel-head">
        <div>
          <h2 className="panel-title">{title}</h2>
          <p className="panel-subtitle">
            {equipment.slotName}
            {equipment.occupiesSlots.length > 0 ? ` · also occupies ${equipment.occupiesSlots.join(", ")}` : ""}
            {equipment.ammoType ? ` · ammo: ${equipment.ammoType}` : ""}
            {equipment.requirement ? ` · requires ${equipment.requirement}` : ""}
          </p>
        </div>
      </header>
      <div className="panel-body equip-body">
        {equipment.effects.length > 0 || equipment.attacks.length > 0 ? (
          <div className="equip-effects">
            <h3 className="role-title">Special effects</h3>
            <ul className="effect-list">
              {equipment.effects.map((e, i) => (
                <li key={i}>{e}</li>
              ))}
              {equipment.attacks.map((a) => (
                <li key={a.id}>
                  <strong>{a.name}</strong>
                  {a.chance !== undefined ? ` (${Math.round(a.chance * 100)}% of attacks)` : ""}: {a.lines.join("; ")}
                </li>
              ))}
            </ul>
          </div>
        ) : null}
        {equipment.stats.length > 0 ? (
          <div className="stat-groups">
            {groupStats(equipment.stats).map(([cat, stats]) => (
              <div className="stat-group" key={cat}>
                <h4 className="skill-title">{cat}</h4>
                {stats.map((s) => (
                  <div className="stat-row" key={s.id}>
                    <span>{s.name}</span>
                    <span className={s.value < 0 ? "stat-value stat-value--neg" : "stat-value"}>{s.text}</span>
                  </div>
                ))}
              </div>
            ))}
          </div>
        ) : (
          <p className="empty-inline">No stats.</p>
        )}
      </div>
    </section>
  );
}
