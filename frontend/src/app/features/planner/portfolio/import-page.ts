import { HttpErrorResponse, httpResource } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  Account,
  AccountTaxType,
  ImportMapping,
  ImportResult,
  PlannerApi,
} from '../../../core/api/planner-api';
import { Auth } from '../../../core/auth/auth';
import { I18n } from '../../../core/i18n/i18n';
import { CurrencySettings } from '../../../core/settings/currency';

/** Uploads a Nordnet or Saxo transaction export: preview first, then import (/planner/portfolio/import). */
@Component({
  selector: 'app-import-page',
  imports: [RouterLink],
  templateUrl: './import-page.html',
  styleUrl: './import-page.scss',
})
export class ImportPage {
  protected readonly i18n = inject(I18n);
  private readonly currencySettings = inject(CurrencySettings);
  private readonly api = inject(PlannerApi);
  private readonly auth = inject(Auth);

  protected readonly accounts = httpResource<Account[]>(() => '/api/accounts');
  protected readonly investmentAccounts = computed(() =>
    (this.accounts.value() ?? []).filter((a) => a.type === 'investment'),
  );

  protected readonly file = signal<{ name: string; data: ArrayBuffer } | null>(null);
  protected readonly preview = signal<ImportResult | null>(null);
  protected readonly done = signal<ImportResult | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  /** The person's choices for broker accounts seen for the first time, by broker account ('' = the whole file). */
  protected readonly mapping = signal<Record<string, ImportMapping>>({});
  protected readonly taxTypes: AccountTaxType[] = ['normal', 'stockSavings', 'pension'];

  /** Broker accounts in the file the app hasn't seen before. */
  protected readonly firstTime = computed(() =>
    (this.preview()?.accounts ?? []).filter((a) => a.firstTime),
  );

  protected key(brokerAccount: string | null) {
    return brokerAccount ?? '';
  }

  /** Accounts a new broker account can go to: not linked to another one, and not picked for another row. */
  protected choices(brokerAccount: string | null) {
    const own = this.key(brokerAccount);
    const taken = new Set(
      Object.entries(this.mapping())
        .filter(([k, m]) => k !== own && m.accountId)
        .map(([, m]) => m.accountId),
    );
    return this.investmentAccounts().filter(
      (a) => !a.brokerAccountId && !taken.has(a.id),
    );
  }

  protected async chooseFile(input: HTMLInputElement) {
    const f = input.files?.[0];
    this.preview.set(null);
    this.done.set(null);
    this.mapping.set({});
    this.file.set(f ? { name: f.name, data: await f.arrayBuffer() } : null);
    if (f) await this.send(false);
  }

  /** Picks an existing account ('new' for a new one) and refreshes the preview, whose counts depend on it. */
  protected async chooseTarget(brokerAccount: string | null, value: string) {
    const current = this.mapping()[this.key(brokerAccount)];
    this.update(brokerAccount, {
      accountId: value === 'new' ? null : value,
      name: current?.name ?? null,
      taxType: current?.taxType ?? null,
    });
    await this.send(false);
  }

  protected setName(brokerAccount: string | null, name: string) {
    this.update(brokerAccount, { name });
  }

  protected async setTaxType(brokerAccount: string | null, taxType: AccountTaxType) {
    this.update(brokerAccount, { taxType });
    await this.send(false);
  }

  private update(brokerAccount: string | null, change: Partial<ImportMapping>) {
    const key = this.key(brokerAccount);
    const empty: ImportMapping = { brokerAccount, accountId: null, name: null, taxType: null };
    this.mapping.update((all) => ({ ...all, [key]: { ...(all[key] ?? empty), ...change } }));
  }

  /** Fills in the server's suggestion for rows the person hasn't touched, so the form shows what will happen. */
  private remember(result: ImportResult) {
    for (const a of result.accounts.filter((x) => x.firstTime)) {
      const key = this.key(a.brokerAccount);
      const current = this.mapping()[key];
      if (current && current.accountId) continue;
      this.update(a.brokerAccount, {
        accountId: a.isNew ? null : a.accountId,
        name: current?.name ?? (a.isNew ? a.accountName : null),
        taxType: current?.taxType ?? a.taxType,
      });
    }
  }

  protected send(commit: boolean) {
    const file = this.file();
    if (!file) return;
    return this.run(async () => {
      const mapping = Object.values(this.mapping());
      const result = await this.api.importTransactions(file.data, commit, mapping);
      if (commit) {
        this.done.set(result);
        this.preview.set(null);
        this.file.set(null);
        this.mapping.set({});
        this.accounts.reload();
      } else {
        this.remember(result);
        this.preview.set(result);
      }
    });
  }

  protected amount(value: number) {
    return this.currencySettings.format(value, { currency: this.auth.user()?.currency ?? 'DKK' });
  }

  private async run(action: () => Promise<void>) {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (e) {
      const t = this.i18n.t().planner;
      const bad = e instanceof HttpErrorResponse && e.status === 400;
      this.error.set(bad ? t.importPage.badFile : t.error);
    } finally {
      this.busy.set(false);
    }
  }
}
