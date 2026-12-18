import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { ScenarioAssumptions } from '../finance/projection';

/** Shapes returned by the .NET API under /api. Dates are ISO yyyy-mm-dd strings. */

export type AccountType = 'investment' | 'savings' | 'cash' | 'property' | 'loan';

/** Also the chart's stacking order, bottom first; loans are drawn below zero. */
export const ACCOUNT_TYPES: readonly AccountType[] = [
  'investment',
  'savings',
  'cash',
  'property',
  'loan',
];

/** The kinds an account can have; homes are kept under Bolig instead. */
export const ACCOUNT_KINDS: readonly AccountType[] = ACCOUNT_TYPES.filter((t) => t !== 'property');

export interface Me {
  email: string;
  name: string | null;
  currency: string;
  /** Places scenario events and the FIRE age on a timeline. */
  birthDate: string | null;
  /** The welcome guide was finished or skipped; until then it opens on sign-in. */
  onboarded: boolean;
  /** The "getting started" checklist on the overview was hidden. */
  checklistHidden: boolean;
  /** Example data is loaded and can be removed. */
  hasDemo: boolean;
}

export interface Account {
  id: string;
  name: string;
  type: AccountType;
  archived: boolean;
  /** Valued from its transactions; balances can't be entered by hand. */
  tracked: boolean;
  /** Latest balance entered by hand, and its date. For a loan: what is owed. */
  balance: number | null;
  balanceDate: string | null;
  /** How an investment account is taxed. */
  taxType: AccountTaxType;
  /** The broker's id for the account (Saxo's "Konto ID") once an import has linked it. */
  brokerAccountId?: string | null;
}

/** Frie midler, aktiesparekonto, or pension (left out of the tax page). */
export type AccountTaxType = 'normal' | 'stockSavings' | 'pension';

/** Shares (sold: realisation), funds on SKAT's list (lager, aktieindkomst), other funds (lager, kapitalindkomst). */
export type TaxCategory = 'realized' | 'positiveList' | 'capitalIncome';

export interface TaxLine {
  instrumentId: string;
  name: string;
  isin: string | null;
  symbol: string | null;
  category: TaxCategory;
  /** The user's own choice, SKAT's list, or a guess from the name and kind. */
  categorySource: 'choice' | 'list' | 'guess';
  onPositiveList: boolean;
  /** What it adds to the year's income: gain on sales or the year's change, plus dividends. */
  amount: number;
  realized: number;
  dividends: number;
  soldQuantity: number;
  lastSale: string | null;
  quantity: number;
  startValue: number | null;
  endValue: number | null;
  priceMissing: boolean;
}

export interface TaxResult {
  year: number;
  asOf: string;
  yearComplete: boolean;
  /** False when the year's limits aren't known yet and the latest ones were used. */
  rulesKnown: boolean;
  totalTax: number;
  withheldDividendTax: number;
  shareIncome: {
    realized: number;
    lager: number;
    dividends: number;
    total: number;
    carriedLossUsed: number;
    taxable: number;
    lossToCarry: number;
    limit: number;
    limitLeft: number;
    tax: number;
  };
  capitalIncome: { total: number; ratePct: number; tax: number };
  stockSavings: {
    return: number;
    taxBeforeCarry: number;
    carriedTaxUsed: number;
    tax: number;
    negativeTaxToCarry: number;
    depositCap: number;
    accounts: {
      accountId: string;
      name: string;
      startValue: number;
      endValue: number;
      netDepositsInYear: number;
      return: number;
      totalNetDeposits: number;
      priceMissing: boolean;
    }[];
  };
  lines: TaxLine[];
}

export interface TaxSettings {
  married: boolean;
  carriedLoss: number;
  stockSavingsCarriedTax: number;
  capitalIncomeRatePct: number;
}

export interface TaxReport {
  currency: string;
  result: TaxResult;
  settings: TaxSettings;
  positiveList: { fetchedAt: string | null; source: string | null; listYear: number | null };
  accounts: { id: string; name: string; taxType: AccountTaxType; archived: boolean }[];
}

export interface AccountBalance {
  date: string;
  balance: number;
}

/** A home under Bolig: its latest value, what its loans owe today, and the difference. */
export interface Home {
  id: string;
  name: string;
  archived: boolean;
  value: number | null;
  valueDate: string | null;
  owed: number;
  equity: number;
  loans: Mortgage[];
}

/** A loan's terms; with a rate and an end date it is paid down as an annuity. */
export interface MortgageTerms {
  interestPct: number | null;
  /** Bidragssats per year, a cost on what is owed. */
  contributionPct: number | null;
  endDate: string | null;
  /** Only interest is paid until this date (afdragsfrihed). */
  interestOnlyUntil: string | null;
}

export interface Mortgage extends MortgageTerms {
  id: string;
  name: string;
  archived: boolean;
  /** Worked out for today from the latest statement and the terms. */
  owed: number | null;
  statement: number | null;
  statementDate: string | null;
  /** This month's payment. */
  payment: { interest: number; contribution: number; repayment: number } | null;
}

export type SaveMortgage = MortgageTerms & { name: string; archived: boolean };

export interface HomeValuation {
  date: string;
  value: number;
}

export interface Goal {
  name: string;
  targetAmount: number;
  targetDate: string | null;
  expectedAnnualReturnPct: number | null;
}

export interface SeriesPoint {
  date: string;
  total: number;
  byType: Partial<Record<AccountType, number>>;
}

export interface AccountValue {
  id: string;
  name: string;
  type: AccountType;
  value: number;
  tracked: boolean;
  balanceDate: string | null;
  /** For a home: its value and what its loans owe, the two parts of its equity. */
  homeValue?: number | null;
  homeLoan?: number | null;
  /** For a home: each loan with what is owed today and its terms, so a projection can pay it down. */
  loans?: (MortgageTerms & { name: string; owed: number })[] | null;
}

/** A saved "what if" for the future; the projection is calculated in the browser. */
export interface Scenario extends ScenarioAssumptions {
  id: string;
  name: string;
}

export type SaveScenario = Omit<Scenario, 'id'>;

export interface Dashboard {
  currency: string;
  /**
   * Today: the portfolio at live prices plus each other account's latest balance; a home at its
   * equity and a loan as a negative amount.
   */
  latest: SeriesPoint | null;
  /** Change since changeSince, a month ago. */
  change: number | null;
  changeSince: string | null;
  series: SeriesPoint[];
  accounts: AccountValue[];
  goal: { goal: Goal; current: number; remaining: number; progressPct: number } | null;
  /**
   * Put aside per month over the last year (or the shorter time there is data for): money put into
   * investment accounts, and growth of savings and cash. Null parts have under a month of history.
   */
  pace?: {
    since: string;
    investedPerMonth: number | null;
    savedPerMonth: number | null;
    /** The money in and out behind it, newest first; only amounts going in count. */
    entries?: PaceEntry[];
  } | null;
}

/** A day's net deposits into the investments, or the change between two entered savings balances. */
export interface PaceEntry {
  date: string;
  kind: 'investment' | 'savings';
  account: string;
  amount: number;
}

export type TransactionType =
  | 'buy'
  | 'sell'
  | 'dividend'
  | 'deposit'
  | 'withdrawal'
  | 'fee'
  | 'tax'
  | 'interest'
  | 'securityIn'
  | 'securityOut'
  | 'other'
  /** A corrected GAK; booked from the holding, not the transaction form. */
  | 'costCorrection';

export const TRANSACTION_TYPES: readonly TransactionType[] = [
  'buy',
  'sell',
  'dividend',
  'deposit',
  'withdrawal',
  'fee',
  'tax',
  'interest',
  'securityIn',
  'securityOut',
  'other',
];

/** Types that move shares and so need a share or fund and a quantity. */
export const SHARE_TYPES: ReadonlySet<TransactionType> = new Set([
  'buy',
  'sell',
  'securityIn',
  'securityOut',
]);

/** Types that take money out of the account; their amount is stored as a negative number. */
export const OUTFLOW_TYPES: ReadonlySet<TransactionType> = new Set([
  'buy',
  'withdrawal',
  'fee',
  'tax',
]);

export interface Position {
  instrumentId: string;
  name: string;
  isin: string | null;
  symbol: string | null;
  currency: string | null;
  quantity: number;
  price: number | null;
  priceDate: string | null;
  value: number;
  costBasis: number;
  gain: number;
  gainPct: number | null;
  dayChange: number | null;
  dividends: number;
  realizedGain: number;
  weightPct: number;
  priceMissing: boolean;
}

export interface AccountPortfolio {
  accountId: string;
  accountName: string;
  archived: boolean;
  value: number;
  marketValue: number;
  cash: number;
  costBasis: number;
  unrealizedGain: number;
  realizedGain: number;
  dividends: number;
  netDeposits: number;
  growth: number;
  dayChange: number;
  pricesAsOf: string | null;
  transactionCount: number;
  positions: Position[];
}

export interface Portfolio {
  currency: string;
  asOf: string;
  value: number;
  dayChange: number;
  accounts: AccountPortfolio[];
}

export interface HistoryPoint {
  date: string;
  value: number;
  netDeposits: number;
  /** Time-weighted return in percent since the start of the period. */
  returnPct: number;
}

/** How one security did in one account over the period; sold during the period means quantity 0. */
export interface SecurityPeriod {
  accountId: string;
  instrumentId: string;
  name: string;
  symbol: string | null;
  quantity: number;
  value: number;
  /** Value change less what was bought, plus what was sold or paid out. */
  gain: number;
  /** Value at the start plus what went in, the base for a percentage. */
  invested: number;
  /** Dividends paid in the period, after withholding tax. */
  dividends: number;
}

/** A daily close in the security's own currency. */
export interface PricePoint {
  date: string;
  close: number;
}

/** A buy or sell of one security; price is per share in its own currency, amount in the user's. */
export interface Trade {
  date: string;
  type: 'buy' | 'sell';
  quantity: number;
  price: number | null;
  amount: number;
  accountName: string;
}

export interface AccountPeriod {
  accountId: string;
  name: string;
  value: number;
  gain: number;
}

/** Today's portfolio value in 5-minute steps (for the "1d" chart). */
export interface PortfolioIntraday {
  currency: string;
  previousClose: number;
  points: { time: string; value: number }[];
}

export interface PortfolioHistory {
  currency: string;
  firstDate: string | null;
  from: string;
  to: string;
  points: HistoryPoint[];
  accounts: AccountPeriod[];
  securities: SecurityPeriod[];
}

export interface Transaction {
  id: string;
  accountId: string;
  date: string;
  type: TransactionType;
  instrumentId: string | null;
  instrumentName: string | null;
  isin: string | null;
  symbol: string | null;
  quantity: number;
  price: number | null;
  amount: number;
  note: string | null;
  source: string;
}

export interface InstrumentRef {
  id?: string | null;
  isin?: string | null;
  symbol?: string | null;
  name?: string | null;
}

export interface SaveTransaction {
  date: string;
  type: TransactionType;
  instrument: InstrumentRef | null;
  quantity: number | null;
  price: number | null;
  amount: number;
  note: string | null;
}

export interface SymbolMatch {
  symbol: string;
  name: string;
  exchange: string | null;
  type: string | null;
}

/** Where a broker account seen for the first time goes: an existing account, or a new one (accountId null). */
export interface ImportMapping {
  brokerAccount: string | null;
  accountId: string | null;
  name: string | null;
  taxType: AccountTaxType | null;
}

export interface ImportResult {
  committed: boolean;
  rows: number;
  new: number;
  duplicates: number;
  /** Rows found in another account and moved to the one their broker account belongs to. */
  moved: number;
  /** Where each broker account in the file goes (Saxo exports can hold the ASK and the depot). */
  accounts: {
    brokerAccount: string | null;
    accountId: string | null;
    accountName: string;
    isNew: boolean;
    taxType: AccountTaxType;
    new: number;
    moved: number;
    duplicates: number;
    /** Not seen before: the person can say where it goes. */
    firstTime: boolean;
  }[];
  skipped: { line: number; reason: string }[];
  otherTypes: string[];
  preview: {
    line: number;
    date: string;
    type: TransactionType;
    rawType: string;
    name: string | null;
    quantity: number;
    amount: number;
    /** The broker account the row belongs to (Saxo's Konto ID), when the file says. */
    brokerAccount: string | null;
  }[];
}

/** An app such as Claude that the user let read their data over MCP. */
export interface AppConnection {
  id: string;
  clientName: string;
  createdAt: string;
  lastUsedAt: string | null;
}

/** The app asking for access on the approval page, and the site it returns to. */
export interface OAuthClientInfo {
  name: string;
  redirectHost: string;
  /** False when the return address isn't a known app such as Claude, so the page warns. */
  known: boolean;
}

/** The authorization request's query, passed on from the approval page. */
export interface AuthorizeRequest {
  clientId: string | null;
  redirectUri: string | null;
  responseType: string | null;
  codeChallenge: string | null;
  codeChallengeMethod: string | null;
  state: string | null;
  approve: boolean;
}

/** Writes to the planner API. Reads use httpResource in the pages so they stay signal-based. */
@Injectable({ providedIn: 'root' })
export class PlannerApi {
  private readonly http = inject(HttpClient);

  /** Approves or declines an app; the answer is where to send the browser next. */
  authorizeApp(body: AuthorizeRequest) {
    return firstValueFrom(this.http.post<{ redirectUrl: string }>('/api/oauth/authorize', body));
  }

  disconnectApp(id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/oauth/connections/${id}`));
  }

  createAccount(body: { name: string; type: AccountType }) {
    return firstValueFrom(this.http.post<Account>('/api/accounts', body));
  }

  updateAccount(
    id: string,
    body: { name: string; type: AccountType; archived: boolean; taxType?: AccountTaxType },
  ) {
    return firstValueFrom(this.http.put<Account>(`/api/accounts/${id}`, body));
  }

  deleteAccount(id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/accounts/${id}`));
  }

  saveBalance(accountId: string, body: AccountBalance) {
    return firstValueFrom(
      this.http.put<AccountBalance>(`/api/accounts/${accountId}/balances`, body),
    );
  }

  deleteBalance(accountId: string, date: string) {
    return firstValueFrom(this.http.delete<void>(`/api/accounts/${accountId}/balances/${date}`));
  }

  createHome(name: string) {
    return firstValueFrom(this.http.post<Home>('/api/homes', { name }));
  }

  updateHome(id: string, body: { name: string; archived: boolean }) {
    return firstValueFrom(this.http.put<void>(`/api/homes/${id}`, body));
  }

  deleteHome(id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/homes/${id}`));
  }

  saveHomeValue(homeId: string, body: HomeValuation) {
    return firstValueFrom(this.http.put<HomeValuation>(`/api/homes/${homeId}/values`, body));
  }

  deleteHomeValue(homeId: string, date: string) {
    return firstValueFrom(this.http.delete<void>(`/api/homes/${homeId}/values/${date}`));
  }

  createMortgage(homeId: string, body: SaveMortgage) {
    return firstValueFrom(this.http.post<{ id: string }>(`/api/homes/${homeId}/loans`, body));
  }

  updateMortgage(homeId: string, id: string, body: SaveMortgage) {
    return firstValueFrom(this.http.put<void>(`/api/homes/${homeId}/loans/${id}`, body));
  }

  deleteMortgage(homeId: string, id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/homes/${homeId}/loans/${id}`));
  }

  saveMortgageBalance(homeId: string, id: string, body: AccountBalance) {
    return firstValueFrom(
      this.http.put<AccountBalance>(`/api/homes/${homeId}/loans/${id}/balances`, body),
    );
  }

  deleteMortgageBalance(homeId: string, id: string, date: string) {
    return firstValueFrom(
      this.http.delete<void>(`/api/homes/${homeId}/loans/${id}/balances/${date}`),
    );
  }

  saveGoal(body: Goal) {
    return firstValueFrom(this.http.put<Goal>('/api/goal', body));
  }

  deleteGoal() {
    return firstValueFrom(this.http.delete<void>('/api/goal'));
  }

  saveProfile(body: { birthDate: string | null }) {
    return firstValueFrom(this.http.put<Me>('/api/me/profile', body));
  }

  /** Only the fields sent are changed. */
  saveOnboarding(body: { onboarded?: boolean; checklistHidden?: boolean }) {
    return firstValueFrom(this.http.put<Me>('/api/me/onboarding', body));
  }

  /** Loads a made-up household with two years of history, named in the given language. */
  loadDemo(lang: string) {
    return firstValueFrom(this.http.post<Me>('/api/demo', null, { params: { lang } }));
  }

  /** Removes everything the example data added, and nothing else. */
  removeDemo() {
    return firstValueFrom(this.http.delete<Me>('/api/demo'));
  }

  createScenario(body: SaveScenario) {
    return firstValueFrom(this.http.post<Scenario>('/api/scenarios', body));
  }

  updateScenario(id: string, body: SaveScenario) {
    return firstValueFrom(this.http.put<Scenario>(`/api/scenarios/${id}`, body));
  }

  deleteScenario(id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/scenarios/${id}`));
  }

  createTransaction(accountId: string, body: SaveTransaction) {
    return firstValueFrom(
      this.http.post<Transaction>(`/api/accounts/${accountId}/transactions`, body),
    );
  }

  updateTransaction(id: string, body: SaveTransaction) {
    return firstValueFrom(this.http.put<Transaction>(`/api/transactions/${id}`, body));
  }

  deleteTransaction(id: string) {
    return firstValueFrom(this.http.delete<void>(`/api/transactions/${id}`));
  }

  /** Sets how many shares the account now holds; the API books the difference as a buy or sale. */
  setHolding(
    accountId: string,
    body: {
      instrument: InstrumentRef;
      quantity: number;
      unitPrice: number | null;
      date?: string | null;
      averagePrice?: number | null;
    },
  ) {
    return firstValueFrom(
      this.http.put<{ quantity: number; change: number; amount: number }>(
        `/api/accounts/${accountId}/holdings`,
        body,
      ),
    );
  }

  /**
   * Imports a broker export; Saxo's is an .xlsx (a zip, starting "PK"), Nordnet's a CSV. Without commit the
   * server only answers what it would import. The mapping says where broker accounts seen for the first time go;
   * accounts that don't exist yet are created.
   */
  importTransactions(file: ArrayBuffer, commit: boolean, mapping: ImportMapping[] = []) {
    const head = new Uint8Array(file.slice(0, 2));
    const broker = head[0] === 0x50 && head[1] === 0x4b ? 'saxo' : 'nordnet';
    return firstValueFrom(
      this.http.post<ImportResult>(`/api/import/${broker}`, file, {
        params: mapping.length ? { commit, mapping: JSON.stringify(mapping) } : { commit },
        headers: { 'Content-Type': 'application/octet-stream' },
      }),
    );
  }

  searchInstruments(q: string) {
    return firstValueFrom(
      this.http.get<SymbolMatch[]>('/api/instruments/search', { params: { q } }),
    );
  }

  updateInstrument(id: string, body: { symbol: string | null }) {
    return firstValueFrom(this.http.put<unknown>(`/api/instruments/${id}`, body));
  }

  saveTaxSettings(year: number, body: Partial<TaxSettings>) {
    return firstValueFrom(this.http.put<TaxSettings>(`/api/tax/${year}/settings`, body));
  }

  /** Null goes back to the automatic guess. */
  setTaxCategory(instrumentId: string, category: TaxCategory | null) {
    return firstValueFrom(
      this.http.put<void>(`/api/tax/instruments/${instrumentId}`, { category }),
    );
  }
}

/** Today's date as yyyy-mm-dd in the visitor's time zone. */
export function today(): string {
  const d = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}
