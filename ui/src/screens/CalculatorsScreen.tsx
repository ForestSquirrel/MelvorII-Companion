import { Fragment, useMemo, useState } from "react";
import { api } from "../api/client";
import type { SkillCalc, StatBreakdownInfo, WoodcuttingRow } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

const SKILLS = [{ id: "woodcutting", name: "Woodcutting" }] as const;

export function CalculatorsScreen({ hostConnected }: { hostConnected: boolean }) {
  const [skill] = useState<(typeof SKILLS)[number]["id"]>("woodcutting");
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Calculators need the tool running</div>
          <div className="empty-state-text">They use your save's levels and modifiers.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen calc-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Calculators</h1>
          <p className="screen-subtitle">Rates per hour from the game's own formulas and your save's levels and modifiers.</p>
        </div>
        <div className="tabs tabs--inline" role="tablist">
          {SKILLS.map((s) => (
            <button key={s.id} type="button" role="tab" aria-selected={skill === s.id} className={skill === s.id ? "tab tab--active" : "tab"}>
              <ItemIcon icon={`Assets/Icons/${s.name}.png`} name={s.name} size={16} />
              {s.name}
            </button>
          ))}
        </div>
      </header>
      {skill === "woodcutting" ? <WoodcuttingCalc /> : null}
    </div>
  );
}

function Coverage({ calc }: { calc: SkillCalc<unknown> }) {
  return (
    <div className="banner banner--info">
      <strong>
        {calc.skill} level {calc.level}
      </strong>{" "}
      · {formatNumber(calc.modifierCount)} modifiers counted from {calc.read.join(", ")}.{" "}
      <span title={calc.notYetRead.join("\n")}>
        Not read from the save yet: {calc.notYetRead.join(", ")}.
      </span>
      {calc.notModelled.length > 0 ? ` Not modelled: ${calc.notModelled.join(", ")}.` : ""} Numbers can be off by these; expand a row to see
      exactly what was counted.
      {calc.notes.length > 0 ? (
        <details className="banner-notes">
          <summary>{calc.notes.length} caveat{calc.notes.length === 1 ? "" : "s"}</summary>
          <ul>
            {calc.notes.map((n, i) => (
              <li key={i}>{n}</li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}

type SortKey = "level" | "xp" | "logs" | "hits";

function WoodcuttingCalc() {
  const { version } = useGameData();
  const calc = useFetch(api.woodcutting, `wc@${version}`);
  const [sort, setSort] = useState<SortKey>("level");
  const [open, setOpen] = useState<string | undefined>();
  const [onlyUnlocked, setOnlyUnlocked] = useState(false);

  const rows = useMemo(() => {
    const list = (calc.value?.rows ?? []).filter((r) => !onlyUnlocked || r.unlocked);
    const by: Record<SortKey, (r: WoodcuttingRow) => number> = {
      level: (r) => r.levelRequired,
      xp: (r) => -r.xpPerHour,
      logs: (r) => -r.logsPerHour,
      hits: (r) => r.hitsPerCut,
    };
    return [...list].sort((a, b) => by[sort](a) - by[sort](b));
  }, [calc.value, sort, onlyUnlocked]);

  if (!calc.value) return <p className="empty-inline">{calc.error ?? "Calculating…"}</p>;
  const best = Math.max(...calc.value.rows.filter((r) => r.unlocked).map((r) => r.xpPerHour), 0);
  const head = (key: SortKey, label: string) => (
    <th className={sort === key ? "sortable sorted" : "sortable"} onClick={() => setSort(key)}>
      {label}
    </th>
  );

  return (
    <div className="calc-body">
      <Coverage calc={calc.value} />
      <label className="toggle calc-toggle">
        <input type="checkbox" checked={onlyUnlocked} onChange={(e) => setOnlyUnlocked(e.target.checked)} />
        Only trees I can cut
      </label>
      <table className="calc-table">
        <thead>
          <tr>
            <th>Tree</th>
            {head("level", "Requires")}
            <th>Hit every</th>
            <th>Health</th>
            {head("hits", "Hits / tree")}
            <th>Logs / tree</th>
            {head("logs", "Logs / h")}
            {head("xp", "XP / h")}
            <th>Also / h</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <Fragment key={r.id}>
              <tr
                className={[r.unlocked ? "" : "calc-row--locked", open === r.id ? "calc-row--open" : "", r.unlocked && r.xpPerHour === best ? "calc-row--best" : ""].join(" ")}
                onClick={() => setOpen(open === r.id ? undefined : r.id)}
              >
                <td>
                  <span className="calc-name">
                    <span className="calc-caret">{open === r.id ? "▾" : "▸"}</span>
                    <ItemIcon icon={r.icon} name={r.name} size={22} />
                    {r.name}
                  </span>
                </td>
                <td title={r.requirement}>{r.levelRequired > 0 ? `Lvl ${r.levelRequired}` : r.requirement ?? "Special"}</td>
                <td>{(r.intervalMs / 1000).toFixed(2)}s</td>
                <td>{r.maxHealth}</td>
                <td>{r.hitsPerCut.toFixed(2)}</td>
                <td>
                  <ObjectRefChip objectRef={r.product} quantity={Math.round(r.logsPerCut * 100) / 100} />
                </td>
                <td>{formatNumber(Math.round(r.logsPerHour))}</td>
                <td>
                  <strong>{formatNumber(Math.round(r.xpPerHour))}</strong>
                </td>
                <td>
                  {r.extras.map((x) => (
                    <span key={x.item.id} className="calc-extra" title={`${(x.chance * 100).toFixed(2)}% ${x.when}`}>
                      <ItemIcon icon={x.item.icon} name={x.item.name} size={16} />
                      {x.perHour >= 10 ? formatNumber(Math.round(x.perHour)) : x.perHour.toFixed(2)}
                    </span>
                  ))}
                </td>
              </tr>
              {open === r.id ? (
                <tr className="calc-breakdown-row">
                  <td colSpan={9}>
                    <Breakdown stats={r.breakdown} />
                  </td>
                </tr>
              ) : null}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function fmt(v: number): string {
  return Math.abs(v) < 1 && v !== 0 ? `${(v * 100).toFixed(2).replace(/\.?0+$/, "")}%` : `${Math.round(v * 1000) / 1000}`;
}

/** Every stat: value, formula, and each modifier total with its sources. */
function Breakdown({ stats }: { stats: StatBreakdownInfo[] }) {
  return (
    <div className="breakdown">
      {stats.map((s) => (
        <div className="breakdown-stat" key={s.name}>
          <div className="breakdown-head">
            <strong>{s.name}</strong> = {Math.round(s.value * 1000) / 1000}
            <span className="breakdown-formula">{s.formula}</span>
          </div>
          {s.parts.map((p) => (
            <div className="breakdown-part" key={p.stat}>
              <span className="breakdown-part-name">
                {p.stat}: <strong>{p.total === 0 ? "0" : fmt(p.total)}</strong>
              </span>
              {p.entries.length === 0 ? <span className="breakdown-none">no modifiers</span> : null}
              {p.entries.map((e, i) => (
                <span key={i} className={e.notCounted ? "breakdown-entry breakdown-entry--skipped" : "breakdown-entry"} title={e.notCounted}>
                  {e.value > 0 ? "+" : ""}
                  {fmt(e.value)} {e.kind}: {e.source}
                  {e.notCounted ? " (not counted)" : ""}
                </span>
              ))}
            </div>
          ))}
        </div>
      ))}
    </div>
  );
}
