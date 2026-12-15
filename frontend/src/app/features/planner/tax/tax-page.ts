import { Skeleton } from '../../../shared/skeleton';
import { httpResource } from '@angular/common/http';
import { Component, computed, effect, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import {
  AccountTaxType,
  PlannerApi,
  TaxCategory,
  TaxLine,
  TaxReport,
} from '../../../core/api/planner-api';
import { I18n } from '../../../core/i18n/i18n';
import { CurrencySettings } from '../../../core/settings/currency';
import { DecimalInput } from '../../../shared/decimal-input';
import { formatDecimal, parseDecimal } from '../../../shared/parse-decimal';

/** The first year the API knows the limits for. */
const FIRST_YEAR = 2024;

/**
 * An estimate of the year's Danish tax on investments: aktieindkomst (shares when sold, funds on SKAT's
 * positive list on lager), kapitalindkomst (other funds on lager) and the aktiesparekonto. The maths is
 * in the API; this page shows it and lets the user correct what the transactions can't tell.
 */
@Component({
  selector: 'app-tax-page',
  imports: [Skeleton, RouterLink, NgTemplateOutlet, DecimalInput],
  templateUrl: './tax-page.html',
  styleUrl: './tax-page.scss',
})
export class TaxPage {
  protected readonly i18n = inject(I18n);
  private readonly api = inject(PlannerApi);
  private readonly currencySettings = inject(CurrencySettings);

  protected readonly currentYear = new Date().getFullYear();
  protected readonly years = Array.from(
    { length: Math.min(3, this.currentYear - FIRST_YEAR + 1) },
    (_, i) => this.currentYear - Math.min(2, this.currentYear - FIRST_YEAR) + i,
  );
  protected readonly year = signal(this.currentYear);
  protected readonly report = httpResource<TaxReport>(() => `/api/tax/${this.year()}`);
  /** Kept while the next year loads, so the page doesn't jump. */
  protected readonly data = computed(() => (this.report.hasValue() ? this.report.value() : null));

  /** The security whose tax category is being changed. */
  protected readonly editing = signal<string | null>(null);
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly categories: readonly TaxCategory[] = [
    'realized',
    'positiveList',
    'capitalIncome',
  ];
  protected readonly taxTypes: readonly AccountTaxType[] = ['normal', 'stockSavings', 'pension'];

  protected readonly carriedLoss = signal('');
  protected readonly carriedTax = signal('');
  protected readonly capitalRate = signal('');

  private readonly lines = computed(() => this.data()?.result.lines ?? []);
  /** Lines that change the year's aktieindkomst: sales, dividends and funds on lager. */
  protected readonly shareLines = computed(() =>
    this.lines().filter(
      (l) =>
        l.category === 'positiveList' ||
        (l.category === 'realized' && (l.amount !== 0 || l.soldQuantity > 0)),
    ),
  );
  protected readonly unsold = computed(() =>
    this.lines().filter((l) => l.category === 'realized' && l.amount === 0 && l.soldQuantity === 0),
  );
  protected readonly capitalLines = computed(() =>
    this.lines().filter((l) => l.category === 'capitalIncome'),
  );
  protected readonly showUnsold = signal(false);

  /** Shares of the total for the coloured bar: aktieindkomst, kapitalindkomst, aktiesparekonto. */
  protected readonly parts = computed(() => {
    const r = this.data()?.result;
    if (!r) return [];
    const parts = [
      { key: 'share', value: r.shareIncome.tax },
      { key: 'capital', value: Math.max(0, r.capitalIncome.tax) },
      { key: 'savings', value: r.stockSavings.tax },
    ];
    const sum = parts.reduce((s, p) => s + p.value, 0);
    return sum > 0 ? parts.map((p) => ({ ...p, pct: (p.value / sum) * 100 })) : [];
  });

  /** How far the taxable aktieindkomst has come towards the 42 % limit. */
  protected readonly limitPct = computed(() => {
    const s = this.data()?.result.shareIncome;
    return s && s.limit > 0 ? Math.min(100, (s.taxable / s.limit) * 100) : 0;
  });

  protected readonly hasAnything = computed(() => {
    const d = this.data();
    return !!d && (d.result.lines.length > 0 || d.result.stockSavings.accounts.length > 0);
  });

  constructor() {
    effect(() => {
      const d = this.data();
      if (!d) return;
      const lang = this.i18n.lang();
      this.carriedLoss.set(
        d.settings.carriedLoss ? formatDecimal(d.settings.carriedLoss, lang) : '',
      );
      this.carriedTax.set(
        d.settings.stockSavingsCarriedTax
          ? formatDecimal(d.settings.stockSavingsCarriedTax, lang)
          : '',
      );
      this.capitalRate.set(formatDecimal(d.settings.capitalIncomeRatePct, lang));
    });
  }

  protected selectYear(year: number) {
    this.editing.set(null);
    this.year.set(year);
  }

  protected money = (value: number) =>
    this.currencySettings.format(value, { currency: this.data()?.currency });

  protected signed(value: number) {
    const rounded = Math.round(value);
    return (
      (rounded > 0 ? '+' : rounded < 0 ? '−' : '') +
      this.currencySettings.format(Math.abs(rounded), { currency: this.data()?.currency })
    );
  }

  protected tone(value: number) {
    const v = Math.round(value);
    return v > 0 ? 'up' : v < 0 ? 'down' : '';
  }

  protected quantity(value: number) {
    return this.i18n.number(value, 4);
  }

  /** "1. jan. 10.000 kr. → i dag 12.000 kr." for funds on lager. */
  protected lagerDetail(line: TaxLine) {
    const p = this.i18n.t().planner.taxPage;
    const r = this.data()!.result;
    const from =
      line.startValue === null ? p.boughtInYear : `${p.valueStart} ${this.money(line.startValue)}`;
    const end = r.yearComplete ? p.valueEndYear : p.valueEnd;
    const to = line.endValue === null ? p.soldOut : `${end} ${this.money(line.endValue)}`;
    return p.change(from, to);
  }

  protected tagLabel(line: TaxLine) {
    return this.i18n.t().planner.taxPage.tags[line.category];
  }

  protected sourceLabel(line: TaxLine) {
    return this.i18n.t().planner.taxPage.sources[line.categorySource];
  }

  protected categoryLabel(category: TaxCategory) {
    return this.i18n.t().planner.taxPage.categories[category];
  }

  protected toggle(line: TaxLine) {
    this.editing.update((id) => (id === line.instrumentId ? null : line.instrumentId));
  }

  protected setCategory(line: TaxLine, category: TaxCategory | null) {
    return this.run(() => this.api.setTaxCategory(line.instrumentId, category));
  }

  protected setMarried(married: boolean) {
    if (this.data()?.settings.married === married) return;
    return this.run(() => this.api.saveTaxSettings(this.year(), { married }));
  }

  protected saveNumbers() {
    const d = this.data();
    if (!d) return;
    const lang = this.i18n.lang();
    const carriedLoss = parseDecimal(this.carriedLoss(), lang) ?? 0;
    const stockSavingsCarriedTax = parseDecimal(this.carriedTax(), lang) ?? 0;
    const capitalIncomeRatePct =
      parseDecimal(this.capitalRate(), lang) ?? d.settings.capitalIncomeRatePct;
    const s = d.settings;
    if (
      carriedLoss === s.carriedLoss &&
      stockSavingsCarriedTax === s.stockSavingsCarriedTax &&
      capitalIncomeRatePct === s.capitalIncomeRatePct
    )
      return;
    return this.run(() =>
      this.api.saveTaxSettings(this.year(), {
        carriedLoss,
        stockSavingsCarriedTax,
        capitalIncomeRatePct,
      }),
    );
  }

  protected setTaxType(account: TaxReport['accounts'][number], taxType: AccountTaxType) {
    if (account.taxType === taxType) return;
    return this.run(() =>
      this.api.updateAccount(account.id, {
        name: account.name,
        type: 'investment',
        archived: account.archived,
        taxType,
      }),
    );
  }

  private async run(action: () => Promise<unknown>) {
    this.saving.set(true);
    this.error.set(null);
    try {
      await action();
      this.report.reload();
    } catch {
      this.error.set(this.i18n.t().planner.taxPage.saveError);
    } finally {
      this.saving.set(false);
    }
  }
}
