// SPDX-License-Identifier: MIT
import type { PlanSale, PlanStep } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
import { formatNumber } from "../lib/format";
import { goldProgress, planHours, qty, type LiveInfo } from "./plannerLogic";
import { updateGoal, usePlan } from "./planStore";

const amount = (n: number) => formatNumber(Math.round(n * 100) / 100);

export function SalePicker({ step, preview = false }: { step: PlanStep; preview?: boolean }) {
  const { lookup } = useGameData();
  const { goals, sellByDefault } = usePlan();
  const goal = goals.find(g => g.id === step.goalId);
  const groups = new Map<string, PlanSale[]>();
  for (const sale of step.sales ?? []) {
    const group = groups.get(sale.activity) ?? [];
    group.push(sale);
    groups.set(sale.activity, group);
  }
  if (!goal) return null;
  return <div className="classic-sales" data-help="classic.sales">
    {[...groups].map(([key, rows]) => {
      const current = goal.sellOverrides?.[key];
      const checked = (id: string) => current?.[id] ?? sellByDefault.includes(id);
      const change = (selection?: Record<string, boolean>) => {
        const overrides = { ...goal.sellOverrides };
        if (selection) overrides[key] = selection;
        else delete overrides[key];
        updateGoal(goal.id, { sellOverrides: overrides });
      };
      const all = (on: boolean) => change(Object.fromEntries(rows.map(r => [r.item, on])));
      const hourly = preview && rows.some(r => r.perHour > 0);
      const value = (r: PlanSale) => (hourly ? r.perHour : r.sold + r.stock) * r.price;
      return <section key={key}>
        <div className="classic-sales-head">
          <strong>{groups.size > 1 ? `Sell drops from ${rows[0].name}` : "Sell drops from this activity"}</strong>
          <button type="button" onClick={() => all(true)} data-help="classic.sellAll">Sell all</button>
          <button type="button" onClick={() => all(false)} data-help="classic.keepAll">Keep all</button>
          <button type="button" disabled={!current} onClick={() => change()} data-help="classic.resetSales">Reset</button>
        </div>
        <div className="classic-sale-hint">Tick items to sell for this goal{hourly ? " · Hourly estimates" : ""}</div>
        <div className="classic-sale-items">
          {rows.map(r => {
            const item = lookup(r.item, "Item");
            const name = item?.name ?? r.item;
            const on = checked(r.item);
            return <label key={r.item} className="classic-sale" data-help="classic.sellItem">
              <input type="checkbox" checked={on} aria-label={`Sell ${name}`}
                onChange={() => change({ ...current, [r.item]: !on })} />
              <ItemIcon name={name} icon={item?.icon} size={19} />
              <span className="classic-sale-name" title={name}>{name}</span>
              <span>×{amount(hourly ? r.perHour : on ? r.sold + r.stock : r.made)}</span>
              <strong>{on ? `${amount(value(r))} GP` : "Keep"}</strong>
            </label>;
          })}
        </div>
        <div className="classic-sale-total">{hourly ? "Sale value per hour" : "Planned sales"} · {amount(rows.reduce((sum, r) => sum + (checked(r.item) ? value(r) : 0), 0))} GP</div>
        {!hourly && rows.map(r => {
          if (!checked(r.item)) return null;
          const notes = [];
          if (r.stock > 0) notes.push(`${amount(r.stock)} from bank`);
          if (r.keep > 0 && r.made > r.sold + 1e-6) notes.push(`${amount(r.made - r.sold)} kept for the plan`);
          return notes.length ? <div key={r.item} className="classic-sale-hint">
            {lookup(r.item, "Item")?.name ?? r.item} · {notes.join(" · ")}
          </div> : null;
        })}
      </section>;
    })}
  </div>;
}

export function GoldSummary({ step, live }: { step: PlanStep; live?: LiveInfo }) {
  const g = step.gold;
  if (!g || (!g.target && !g.sales)) return null;
  const progress = live && goldProgress(step, live);
  const target = g.target;
  const remaining = target && progress ? Math.max(0, target - progress.total) : undefined;
  const bankSales = (step.sales ?? []).reduce((n, r) => n + r.stock * r.price, 0);
  const rate = step.totalHours > 0 ? (g.net - bankSales) / step.totalHours : 0;
  return <div className="classic-gold" data-help="classic.gold">
    {target && progress && <div>
      <strong>{progress.earned >= target ? "Goal reached" : progress.total >= target ? "Ready to sell" : `${amount(remaining!)} GP left`}</strong>
      <span>{g.countBank ? "Wallet" : "Wallet change"} {amount(progress.earned)} GP</span>
      <span>Sellable now {amount(progress.sellable)} GP</span>
      {remaining && rate > 0 ? <span>~{planHours(remaining / rate)} left</span> : null}
    </div>}
    {!step.reached && target ? <div className="planner-error">{step.notes[0] ?? "Choose a source of GP."}</div> :
      <div>
        <strong>Plan · {amount(g.net)} GP</strong>
        {g.direct > 0 && <span>Direct {amount(g.direct)}</span>}
        {g.sales > 0 && <span>Sales {amount(g.sales)}{bankSales > 0 && ` (${amount(bankSales)} banked)`}</span>}
        {g.spent > 0 && <span>Costs −{amount(g.spent)}</span>}
        {rate > 0 && <span>~{amount(rate)} GP/h</span>}
        {target && step.hours > 0 ? <span>{qty(step.segments.reduce((n, s) => n + s.actions, 0))} actions · {planHours(step.totalHours)}</span> : null}
      </div>}
  </div>;
}
