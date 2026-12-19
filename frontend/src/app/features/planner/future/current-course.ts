import { Component, computed, inject, input, signal } from '@angular/core';
import { Dashboard, SeriesPoint, today } from '../../../core/api/planner-api';
import { project } from '../../../core/finance/projection';
import { I18n } from '../../../core/i18n/i18n';
import { CurrencySettings } from '../../../core/settings/currency';
import { readStorage, writeStorage } from '../../../core/storage';
import { DecimalInput } from '../../../shared/decimal-input';
import { MoneyPipe } from '../../../shared/money.pipe';
import { formatDecimal, parseDecimal } from '../../../shared/parse-decimal';
import { LineChart, LineSeries } from '../../../shared/line-chart';
import { startingPoint } from './future-data';

const RATES_KEY = 'firecalc.courseRates';
const AMOUNTS_KEY = 'firecalc.courseAmounts';
const YEARS = [1, 2, 5, 10];
const DEFAULT_RATES = { investmentReturnPct: 7, savingsReturnPct: 1, homeGrowthPct: 2 };
type RateKey = keyof typeof DEFAULT_RATES;
type AmountKey = 'invested' | 'saved';

/**
 * "If you keep going as now": today's net worth carried forward 10 years with the last year's pace of
 * saving, so it needs no setup. The rates and the monthly amounts can be adjusted, and are remembered on
 * this device.
 */
@Component({
  selector: 'app-current-course',
  imports: [MoneyPipe, DecimalInput, LineChart],
  templateUrl: './current-course.html',
  styleUrl: './current-course.scss',
})
export class CurrentCourse {
  readonly dashboard = input.required<Dashboard>();

  protected readonly i18n = inject(I18n);
  private readonly currencySettings = inject(CurrencySettings);

  protected readonly rates = signal<Record<RateKey, number>>(this.readRates());
  protected readonly rateFields = [
    { key: 'investmentReturnPct', label: 'investmentReturn' },
    { key: 'savingsReturnPct', label: 'savingsReturn' },
    { key: 'homeGrowthPct', label: 'homeGrowth' },
  ] as const;

  /** Monthly amounts typed in by the user, in place of the ones worked out from the last year. */
  protected readonly amounts = signal<Partial<Record<AmountKey, number>>>(
    this.readJson(AMOUNTS_KEY),
  );
  protected readonly amountFields = [
    { key: 'invested', label: 'investedPerMonth' },
    { key: 'saved', label: 'savedPerMonth' },
  ] as const;

  protected readonly currency = computed(() => this.dashboard().currency);
  protected readonly pace = computed(() => {
    const p = this.dashboard().pace;
    if (!p || (p.investedPerMonth === null && p.savedPerMonth === null)) return null;
    return { invested: p.investedPerMonth ?? 0, saved: p.savedPerMonth ?? 0 };
  });
  /** What the projection adds each month: the user's amounts, else the last year's pace. */
  protected readonly monthly = computed(() => {
    const pace = this.pace();
    const own = this.amounts();
    return {
      invested: own.invested ?? pace?.invested ?? 0,
      saved: own.saved ?? pace?.saved ?? 0,
    };
  });
  /** The deposits behind the pace, split into investments and savings, shown on request. */
  protected readonly showEntries = signal(false);
  protected readonly entryGroups = computed(() => {
    const entries = this.dashboard().pace?.entries ?? [];
    return (['investment', 'savings'] as const)
      .map((kind) => {
        const list = entries.filter((e) => e.kind === kind);
        const counted = list.filter((e) => e.amount > 0).reduce((sum, e) => sum + e.amount, 0);
        return { kind, entries: list, counted };
      })
      .filter((g) => g.entries.length > 0);
  });
  protected readonly edited = computed(() => Object.keys(this.amounts()).length > 0);

  /** Month by month for 10 years; ages don't matter here, so the projection starts at age 0. */
  private readonly points = computed(() => {
    const now = today();
    const monthly = this.monthly();
    const { points } = project(
      startingPoint(this.dashboard()),
      {
        ...this.rates(),
        monthlySavings: monthly.invested,
        monthlyToSavings: monthly.saved,
        inflationPct: 0,
        fireAge: 1000,
        withdrawalPct: 0,
        yearlySpending: 0,
        events: [],
      },
      now,
      now,
      10,
    );
    return points;
  });

  protected readonly cards = computed(() => {
    const points = this.points();
    const start = points[0].netWorth;
    return YEARS.map((years) => {
      const p = points[Math.min(points.length - 1, years * 12)];
      return { years, value: p.netWorth, change: p.netWorth - start };
    });
  });

  /** The overview's history followed by the projection, a point a quarter, in the overview's shape. */
  protected readonly series = computed<SeriesPoint[]>(() => {
    const history = this.dashboard().series;
    const future = this.points()
      .filter((_, i) => i > 0 && i % 3 === 0)
      .map((p) => ({
        date: p.date,
        total: p.netWorth,
        byType: {
          investment: p.investments,
          savings: p.savings,
          ...(p.homeEquity !== 0 ? { property: p.homeEquity } : {}),
          ...(p.loans !== 0 ? { loan: p.loans } : {}),
        },
      }));
    return [...history, ...future];
  });

  protected readonly today = today();

  /** History as a solid line and the projection dashed, joined at the last known point. */
  protected readonly chartDates = computed(() => this.series().map((p) => p.date));
  protected readonly chartSeries = computed<LineSeries[]>(() => {
    const points = this.series();
    const t = this.i18n.t().chart;
    const lastPast = points.reduce((last, p, i) => (p.date <= this.today ? i : last), 0);
    return [
      {
        key: 'value',
        label: t.netWorth,
        values: points.map((p, i) => (i <= lastPast ? p.total : null)),
      },
      {
        key: 's0',
        label: t.projected,
        dashed: true,
        values: points.map((p, i) => (i >= lastPast ? p.total : null)),
      },
    ];
  });
  protected readonly chartFormat = (value: number, compact: boolean) =>
    this.currencySettings.format(value, { compact, currency: this.currency() });

  protected money(value: number) {
    return this.currencySettings.format(value, { currency: this.currency() });
  }

  protected signed(value: number) {
    const text = this.money(value);
    return value > 0 ? `+${text}` : text;
  }

  protected rateText(key: RateKey) {
    return formatDecimal(this.rates()[key], this.i18n.lang());
  }

  protected setRate(key: RateKey, raw: string) {
    const value = parseDecimal(raw, this.i18n.lang());
    if (value === null || value < -50 || value > 50) return;
    this.rates.update((r) => ({ ...r, [key]: value }));
    writeStorage(RATES_KEY, JSON.stringify(this.rates()));
  }

  protected amountText(key: AmountKey) {
    // The last year's pace is shown in whole kroner; the user's own amount as typed.
    const value = this.amounts()[key] ?? Math.round(this.monthly()[key]);
    return formatDecimal(value, this.i18n.lang());
  }

  protected setAmount(key: AmountKey, raw: string) {
    const value = parseDecimal(raw, this.i18n.lang());
    if (value === null || Math.abs(value) > 10_000_000) return;
    this.amounts.update((a) => ({ ...a, [key]: value }));
    writeStorage(AMOUNTS_KEY, JSON.stringify(this.amounts()));
  }

  /** Goes back to the amounts worked out from the last year. */
  protected resetAmounts() {
    this.amounts.set({});
    writeStorage(AMOUNTS_KEY, '{}');
  }

  private readRates(): Record<RateKey, number> {
    return { ...DEFAULT_RATES, ...this.readJson(RATES_KEY) };
  }

  private readJson(key: string) {
    try {
      const value = JSON.parse(readStorage(key) ?? '{}');
      return value && typeof value === 'object' ? value : {};
    } catch {
      return {};
    }
  }
}
