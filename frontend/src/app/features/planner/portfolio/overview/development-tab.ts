import { Skeleton } from '../../../../shared/skeleton';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { Portfolio } from '../../../../core/api/planner-api';
import { I18n } from '../../../../core/i18n/i18n';
import { CurrencySettings } from '../../../../core/settings/currency';
import { LineChart, LineSeries } from '../../../../shared/line-chart';
import { PeriodPicker } from './period-picker';
import { PortfolioPeriod, securityRows } from './portfolio-period';
import { SecurityRowView } from './security-row';

/** The "Udvikling" tab: the value now, its chart over the period, key figures and every position. */
@Component({
  selector: 'app-development-tab',
  imports: [Skeleton, LineChart, PeriodPicker, SecurityRowView],
  templateUrl: './development-tab.html',
  styleUrl: './development-tab.scss',
})
export class DevelopmentTab {
  protected readonly i18n = inject(I18n);
  private readonly currencySettings = inject(CurrencySettings);
  protected readonly period = inject(PortfolioPeriod);

  readonly portfolio = input.required<Portfolio>();
  /** Totals across accounts, as on the page. */
  readonly unrealized = input(0);
  readonly cash = input(0);
  readonly pricesAsOf = input<string | null>(null);
  readonly open = output<string>();
  /** Opens the Papirer tab (heat map and account filter). */
  readonly seeAll = output<void>();

  protected readonly chart = signal<'value' | 'return' | 'gain'>('value');
  protected readonly chartKinds = ['value', 'return', 'gain'] as const;

  protected readonly currency = computed(() => this.portfolio().currency);
  private readonly points = computed(() => this.period.history.value()?.points ?? []);
  /** On "1d" the chart follows today's 5-minute prices, when there are any. */
  private readonly intraday = computed(() => {
    if (this.period.range() !== 'd1') return null;
    const day = this.period.intraday.value();
    return day && day.points.length >= 2 ? day : null;
  });
  protected readonly loading = computed(
    () =>
      this.period.history.isLoading() ||
      (this.period.range() === 'd1' && this.period.intraday.isLoading()),
  );
  protected readonly dates = computed(() => {
    const day = this.intraday();
    return day ? day.points.map((p) => p.time) : this.points().map((p) => p.date);
  });
  /** Value, return in percent and gain in money per point, measured from the period's start. */
  private readonly lines = computed(() => {
    const day = this.intraday();
    if (day) {
      const prev = day.previousClose;
      return {
        value: day.points.map((p) => p.value),
        return: day.points.map((p) => (prev > 0 ? (p.value / prev - 1) * 100 : 0)),
        gain: day.points.map((p) => p.value - prev),
      };
    }
    const pts = this.points();
    const start = pts.length ? pts[0].value - pts[0].netDeposits : 0;
    return {
      value: pts.map((p) => p.value),
      return: pts.map((p) => p.returnPct),
      gain: pts.map((p) => p.value - p.netDeposits - start),
    };
  });
  protected readonly series = computed<LineSeries[]>(() => {
    const h = this.i18n.t().planner.portfolioPage.history;
    const kind = this.chart();
    const label =
      kind === 'value' ? h.valueSeries : kind === 'return' ? h.returnSeries : h.gainSeries;
    // Gain shares the value line's colour; return keeps its own.
    return [{ key: kind === 'return' ? 'return' : 'value', label, values: this.lines()[kind] }];
  });
  protected readonly chartFormat = computed(() =>
    this.chart() === 'return'
      ? this.percent
      : this.chart() === 'gain'
        ? this.signedAxis
        : this.money,
  );
  /** Times of day on the "1d" chart, dates otherwise. */
  protected readonly xLabel = computed(() => {
    if (!this.intraday()) return null;
    const dates = this.dates();
    const locale = this.i18n.locale();
    return (i: number, short: boolean) =>
      new Intl.DateTimeFormat(locale, {
        hour: '2-digit',
        minute: '2-digit',
        ...(short ? {} : { day: 'numeric', month: 'short' }),
      }).format(new Date(dates[i]));
  });
  protected readonly returnPct = computed(() => this.points().at(-1)?.returnPct ?? null);
  /** The headline's change: today's live move on "1d", the period's gain otherwise. */
  protected readonly headGain = computed(() => {
    const day = this.intraday();
    return day ? day.points[day.points.length - 1].value - day.previousClose : this.period.gain();
  });
  protected readonly headPct = computed(() => {
    const day = this.intraday();
    if (!day) return this.returnPct();
    return day.previousClose > 0 ? (this.headGain()! / day.previousClose) * 100 : null;
  });

  protected readonly rows = computed(() => {
    const h = this.period.history.value();
    return h ? securityRows(h, null) : [];
  });
  protected readonly dividends = computed(() => this.rows().reduce((s, r) => s + r.dividends, 0));
  /** Every position held at the end of the period, largest first. */
  protected readonly held = computed(() => this.rows().filter((r) => !r.sold));
  /** Sold during the period, so their gain still adds up. */
  protected readonly sold = computed(() => this.rows().filter((r) => r.sold));

  protected money = (value: number, compact = false) =>
    this.currencySettings.format(value, { compact, currency: this.currency() });
  protected signedAxis = (value: number, compact = false) =>
    (Math.round(value) > 0 ? '+' : '') + this.money(value, compact);
  protected percent = (value: number) => this.i18n.percent(value, Math.abs(value) < 10 ? 1 : 0);

  protected signedMoney(value: number) {
    const rounded = Math.round(value);
    return (rounded > 0 ? '+' : '') + this.money(rounded === 0 ? 0 : value);
  }

  protected signedPct(value: number) {
    return (value > 0 ? '+' : '') + this.i18n.percent(value, 1);
  }

  protected tone(value: number | null) {
    if (value === null) return '';
    const v = Math.round(value * 10);
    return v > 0 ? 'up' : v < 0 ? 'down' : '';
  }
}
