export type TransactionType =
  | 'Expense'
  | 'Income'
  | 'Transfer'
  | 'Savings'
  | 'InvestmentContribution'
  | 'InvestmentSale'
  | 'BalanceAdjustment';
/** Day-to-day money vs investing vs moving money between own accounts — reported separately. */
export type TransactionFlow = 'Everyday' | 'Investment' | 'Movement';
export type InvestmentAssetKind = 'Stock' | 'Etf' | 'Crypto' | 'Fund' | 'Bond' | 'Other';
export type AssetPriceSource = 'Manual' | 'Trading212' | 'InteractiveBrokers' | 'Portfolio';
export type InstrumentProvider = 'Trading212' | 'InteractiveBrokers' | 'Portfolio';

/** The types an entry can be given by hand: balance adjustments are booked from an account's difference. */
export const FLOW_TYPES: Record<TransactionFlow, TransactionType[]> = {
  Everyday: ['Expense', 'Income'],
  Investment: ['InvestmentContribution', 'InvestmentSale'],
  Movement: ['Transfer', 'Savings'],
};

export function flowOf(type: TransactionType): TransactionFlow {
  if (type === 'Expense' || type === 'Income') return 'Everyday';
  if (type === 'InvestmentContribution' || type === 'InvestmentSale') return 'Investment';
  return 'Movement';
}

export interface InvestmentAsset {
  kind: InvestmentAssetKind;
  symbol: string;
  name: string | null;
  isin: string | null;
  quantity: number | null;
  unitPrice: number | null;
  priceSource: AssetPriceSource | null;
}

export interface InstrumentMatch {
  provider: InstrumentProvider;
  brokerSymbol: string;
  symbol: string;
  name: string;
  isin: string | null;
  currency: string;
  assetClass: AssetClass;
  exchange: string | null;
}

export interface ProviderState {
  provider: InstrumentProvider;
  configured: boolean;
  message: string | null;
}

export interface InstrumentSearchResult {
  items: InstrumentMatch[];
  providers: ProviderState[];
}

export interface InstrumentQuote {
  provider: InstrumentProvider;
  date: string;
  price: number;
  currency: string;
  basis: 'trade' | 'close' | 'current';
}

export interface InstrumentQuoteResult {
  quote: InstrumentQuote | null;
  message: string | null;
}
export type ExpenseNature = 'Fixed' | 'Variable';
export type AccountKind =
  | 'Bank'
  | 'Cash'
  | 'CreditCard'
  | 'Savings'
  | 'Broker'
  | 'Loan'
  | 'Other'
  /** Someone the owner shares costs with: the balance is what they owe (+) or are owed (−). */
  | 'Person';
export type DataSource =
  | 'Manual'
  | 'Recurring'
  | 'Xlsx'
  | 'Csv'
  | 'Json'
  | 'Trading212'
  | 'InteractiveBrokers'
  | 'Binance'
  | 'InterestEstimate';
export type InterestPayout = 'Monthly' | 'Daily';
export type BucketGroup = 'Investment' | 'Savings';
export type AllocationStatus = 'Todo' | 'Done' | 'Partial' | 'NotApplicable';
export type BudgetTarget = 'Bucket' | 'ExpensePool' | 'Category';
export type BudgetMode = 'PercentOfIncome' | 'FixedAmount' | 'Remainder';
export type Frequency = 'Daily' | 'Weekly' | 'Monthly' | 'Yearly';

export interface Account {
  id: string;
  name: string;
  kind: AccountKind;
  currency: string;
  institution: string | null;
  identifierMasked: string | null;
  openingBalance: number;
  openingBalanceOn: string;
  balance: number;
  isManual: boolean;
  isLiability: boolean;
  archived: boolean;
  /** Only on savings and bank accounts. */
  interest?: AccountInterest | null;
  /** Money that can only be spent on one thing (meal card, flexible benefits): shown apart in net worth. */
  restrictedUse?: boolean;
  /** Broker accounts: the allocation bucket their synced deposits count towards. */
  allocationBucketId?: string | null;
  /** Linked bank accounts: the day of the bank balance shown; absent until the bank reported one. */
  bankBalanceOn?: string | null;
  /** How much more the bank had that day than the records (negative: less); absent when they agree. */
  recordsDifference?: number | null;
  /** A linked bank brings this account's movements to the inbox. */
  fedByBank?: boolean;
}

/** Interest picture of a savings/bank account; all amounts are server-calculated. */
export interface AccountInterest {
  annualRatePercent: number | null;
  withholdingPercent: number | null;
  rateEffectiveFrom: string | null;
  payout: InterestPayout;
  yearToDate: number;
  yearToDateEstimated: number;
  /** Part of the balance that is still an estimate. */
  estimatedInBalance: number;
  /** This year's interest counts from this day (the account or its rate is newer than 1 January). */
  accruingSince?: string | null;
}

export interface InterestRate {
  id: string;
  effectiveFrom: string;
  annualRatePercent: number;
  withholdingPercent: number;
}

export type InterestMonthStatus = 'Estimated' | 'Confirmed' | 'Corrected';

export interface InterestMonth {
  id: string;
  accountId: string;
  accountName: string;
  institution: string | null;
  /** yyyy-MM */
  month: string;
  currency: string;
  estimatedAmount: number;
  estimatedGross: number;
  status: InterestMonthStatus;
  actualAmount: number | null;
}

export interface Category {
  id: string;
  key: string;
  name: string;
  type: 'Expense' | 'Income';
  defaultNature: ExpenseNature | null;
  parentId: string | null;
  isSystem: boolean;
  color: string | null;
  icon: string | null;
  archived: boolean;
  /** A built-in category the owner renamed: its name replaces the translated label. */
  renamed: boolean;
}

export interface Bucket {
  id: string;
  key: string;
  name: string;
  group: BucketGroup;
  isSystem: boolean;
  archived: boolean;
}

export interface Transaction {
  id: string;
  type: TransactionType;
  /** An expense given back: money in, the category's spending down. */
  isRefund?: boolean;
  occurredOn: string;
  amount: number;
  currency: string;
  fxRate: number;
  baseAmount: number;
  accountId: string;
  accountName: string;
  counterAccountId: string | null;
  counterAccountName: string | null;
  categoryId: string | null;
  categoryKey: string | null;
  categoryName: string | null;
  nature: ExpenseNature | null;
  bucketId: string | null;
  bucketName: string | null;
  goalId: string | null;
  description: string | null;
  notes: string | null;
  source: DataSource;
  editable: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
  flow: TransactionFlow;
  asset: InvestmentAsset | null;
  /** Category lines of a split expense/income (empty when it has one category). */
  splits: TransactionSplit[];
  /** Only when the list is filtered by category and this row is split: the part in that category. */
  categoryAmount?: number | null;
  /** A shared expense: each person's part. */
  shares?: TransactionShare[];
  /** A person's share: the expense it is part of. */
  sharedFromId?: string | null;
  /** A balance adjustment that raises the account's balance; otherwise it lowers it. */
  raisesBalance?: boolean;
}

export interface TransactionShare {
  transactionId: string;
  personId: string;
  personName: string;
  amount: number;
}

/** A part of an expense, for someone who exists or for someone new, by name. */
export type ShareRequest =
  { personId: string; amount: number } | { newPersonName: string; amount: number };

/** A person's part of an expense and what is still to be paid of it. */
export interface OpenShare {
  shareId: string;
  expenseId: string;
  on: string;
  description: string | null;
  categoryName: string | null;
  paidFrom: string;
  expenseAmount: number;
  amount: number;
  outstanding: number;
}

export interface PersonMovement {
  transactionId: string;
  on: string;
  kind: 'share' | 'paidYou' | 'youPaid' | 'theyPaid' | 'other';
  /** + they owe more, − they owe less. */
  amount: number;
  description: string | null;
  otherAccount: string | null;
}

export interface SharedPerson {
  id: string;
  name: string;
  /** + they owe the owner, − the owner owes them. */
  balance: number;
  owedSince: string | null;
  open: OpenShare[];
  recent: PersonMovement[];
  /** What was owed before the app (+ they owed the owner, − the owner owed them). */
  openingBalance?: number;
  openingBalanceOn?: string | null;
  /** Added while sharing one expense: archived by itself once settled, unless the owner keeps them. */
  isTemporary: boolean;
}

export interface SharingOverview {
  owedToYou: number;
  youOwe: number;
  people: SharedPerson[];
}

export interface SettleRequest {
  direction: 'received' | 'paid';
  /** Null: settled with money the app does not track (cash, an account not in the app). */
  accountId: string | null;
  amount: number;
  on: string;
  description?: string | null;
}

export interface TransactionSplit {
  categoryId: string;
  categoryKey: string;
  categoryName: string;
  amount: number;
  baseAmount: number;
  nature: ExpenseNature | null;
  note: string | null;
}

/** A split line as sent to the API (amount in the transaction's currency). */
export interface SplitLineRequest {
  categoryId: string;
  amount: number;
  note?: string | null;
}

export interface TransactionRequest {
  type: TransactionType;
  isRefund?: boolean;
  occurredOn: string;
  amount: number;
  currency?: string | null;
  accountId: string;
  categoryId?: string | null;
  nature?: ExpenseNature | null;
  counterAccountId?: string | null;
  bucketId?: string | null;
  goalId?: string | null;
  fxRate?: number | null;
  description?: string | null;
  notes?: string | null;
  asset?: InvestmentAsset | null;
  splits?: SplitLineRequest[] | null;
  /** People's parts of a shared expense: null keeps them, empty removes them. */
  shares?: ShareRequest[] | null;
}

export interface Page<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

export interface QuickAddDefaults {
  accountId: string | null;
  recentExpenseCategories: string[];
  recentIncomeCategories: string[];
}

export interface AuditEntry {
  action: 'Created' | 'Updated' | 'Deleted' | 'Restored';
  atUtc: string;
  actor: string;
  changes: string;
}

export interface BucketLine {
  bucketId: string;
  name: string;
  isInvestment: boolean;
  target: number | null;
  actual: number;
  difference: number | null;
  /** Part of `actual` that comes from deposits synced at a linked broker. */
  fromBrokers?: number;
  /** Paid with a linked broker's card: already taken off `actual`. */
  spent?: number;
  /** Deposits synced at a linked broker that wait to be recorded (not part of `actual`). */
  pending?: number;
}

export type BrokerMovementState = 'Pending' | 'Recorded' | 'Ignored';

/** A synced deposit (positive) or withdrawal (negative) on a broker account, as the owner reviews it. */
export interface BrokerMovement {
  id: string;
  accountId: string;
  broker: string;
  bucketId: string | null;
  on: string;
  amount: number;
  currency: string;
  baseAmount: number;
  /** What the broker called it (e.g. DEPOSIT, TRANSFER). */
  kind: string | null;
  state: BrokerMovementState;
  transactionId: string | null;
  /** Recorded as an expense paid with the broker's card. */
  cardPayment?: boolean;
  /** The type of the transaction that records it, while it does. */
  recordedAs?: TransactionType | null;
}

/** What a card payment out of a broker may be: a recurring item to confirm, or an expense already recorded. */
export interface CardPaymentCandidates {
  recurring: {
    expectedId: string;
    name: string;
    dueOn: string;
    amount: number;
    currency: string;
    shared: boolean;
  }[];
  expenses: {
    transactionId: string;
    on: string;
    description: string | null;
    categoryKey: string | null;
    categoryName: string | null;
    amount: number;
    account: string;
    recurring: boolean;
    shared: boolean;
  }[];
}

/** Exactly one of the three: the recurring occurrence, the existing expense, or a new expense's category. */
export interface CardPaymentRequest {
  expectedId?: string | null;
  transactionId?: string | null;
  categoryId?: string | null;
  description?: string | null;
}

export interface MonthlySummary {
  period: { year: number; month: number };
  income: number;
  fixedExpenses: number;
  variableExpenses: number;
  totalExpenses: number;
  invested: number;
  saved: number;
  netBalance: number;
  freeCashFlow: number;
  /** Capital repaid on loans that month (transfers into loan accounts). */
  debtRepaid?: number;
  savingsRate: number | null;
  investmentRate: number | null;
  savingsOnlyRate: number | null;
  expenseBudget: number | null;
  expenseBudgetBalance: number | null;
  investmentTarget: number | null;
  savingsTarget: number | null;
  unallocated: number | null;
  status: 'Positive' | 'Negative';
  buckets: BucketLine[];
  transactionCount: number;
}

export interface MonthlyAverage {
  months: number;
  income: number;
  totalExpenses: number;
  fixedExpenses: number;
  variableExpenses: number;
  invested: number;
  saved: number;
  netBalance: number;
  savingsRate: number | null;
}

export interface MonthlyComparison {
  current: MonthlySummary;
  previous: MonthlySummary;
  trailingAverage: MonthlyAverage;
  /** The month tracking started in, part-way through: the day it started. */
  partialFrom?: string | null;
}

export interface AnnualRow {
  month: MonthlySummary;
  cumulativeInvested: number;
  cumulativeSaved: number;
  hasIncome: boolean;
}

export interface AnnualSummary {
  year: number;
  months: AnnualRow[];
  totals: {
    income: number;
    expenseBudget: number;
    fixedExpenses: number;
    variableExpenses: number;
    totalExpenses: number;
    invested: number;
    saved: number;
    netBalance: number;
    freeCashFlow: number;
    averageMonthlySavingsRate: number | null;
    weightedSavingsRate: number | null;
    weightedInvestmentRate: number | null;
    weightedSavingsOnlyRate: number | null;
  };
}

export interface Overview {
  year: number;
  income: number;
  totalExpenses: number;
  invested: number;
  saved: number;
  netBalance: number;
  averageMonthlySavingsRate: number | null;
  weightedSavingsRate: number | null;
  pendingExpected: number;
  /** Day-to-day money only; never includes investments. */
  everyday: {
    income: number;
    expenses: number;
    fixedExpenses: number;
    variableExpenses: number;
    netBalance: number;
  };
  investments: {
    purchases: number;
    sales: number;
    netInvested: number;
    investmentRate: number | null;
  };
}

export interface CategoryLine {
  categoryId: string;
  key: string;
  name: string;
  parentId: string | null;
  color: string | null;
  nature: ExpenseNature | null;
  actual: number;
  budget: number | null;
  variance: number | null;
  status: 'none' | 'under' | 'near' | 'over';
  previousMonth: number;
  trailingAverage: number;
}

export interface TrendPoint {
  period: string;
  income: number;
  expenses: number;
  invested: number;
  saved: number;
  netBalance: number;
  savingsRate: number | null;
}

export interface BudgetItem {
  target: BudgetTarget;
  mode: BudgetMode;
  value: number;
  bucketId: string | null;
  categoryId: string | null;
}

export interface Budget {
  id: string;
  effectiveFrom: string;
  note: string | null;
  items: BudgetItem[];
}

export interface Goal {
  id: string;
  name: string;
  targetAmount: number;
  targetDate: string | null;
  startingAmount: number;
  manualCurrentAmount: number | null;
  currentAmount: number;
  progress: number;
  remaining: number;
  monthlyNeeded: number | null;
  icon: string | null;
  achieved: boolean;
  archived: boolean;
  /** The cash account whose balance is the progress, when the goal follows one. */
  accountId?: string | null;
  accountName?: string | null;
}

export interface Recurring {
  id: string;
  name: string;
  type: TransactionType;
  amount: number;
  currency: string;
  accountId: string;
  counterAccountId: string | null;
  categoryId: string | null;
  nature: ExpenseNature | null;
  bucketId: string | null;
  description: string | null;
  frequency: Frequency;
  interval: number;
  dayOfMonth: number | null;
  startOn: string;
  endOn: string | null;
  nextDueOn: string;
  isActive: boolean;
  splits: SplitLineRequest[];
  /** People who share each occurrence, as a percentage of its amount. */
  shares?: { personId: string; percent: number }[];
}

/** Whether a pending entry needs the owner, waits for the bank's movement, or waited for one that never came. */
export type ExpectedState = 'ToConfirm' | 'WaitingForBank' | 'NotSeen';

export interface Expected {
  id: string;
  recurringTransactionId: string;
  name: string;
  type: TransactionType;
  dueOn: string;
  amount: number;
  currency: string;
  status: 'Pending' | 'Confirmed' | 'Skipped';
  transactionId: string | null;
  splits?: SplitLineRequest[] | null;
  state?: ExpectedState;
  bankLastReadOn?: string | null;
}

export interface AllocationCheck {
  bucketId: string;
  status: AllocationStatus;
}

export interface Me {
  authenticated: boolean;
  setupRequired: boolean;
  email: string | null;
  mfaEnabled: boolean;
  mfaSatisfied: boolean;
  /** The desktop app: no setup token, two-factor authentication optional. */
  desktop?: boolean;
  /** The desktop app's MCP server for AI clients on this computer (while the app is open). */
  mcpUrl?: string | null;
}

export interface ImportPreview {
  id: string;
  status: 'Previewed' | 'Committed' | 'RolledBack' | 'Failed';
  fileName: string;
  workbookCategories: { label: string; categoryId: string }[];
  preview: {
    mapping: {
      year: number;
      mainAccountId: string | null;
      investmentAccountId: string | null;
      savingsAccountId: string | null;
      categories: Record<string, string>;
      importBudget: boolean;
    };
    transactions: {
      externalId: string;
      month: number;
      type: TransactionType;
      occurredOn: string;
      amount: number;
      categoryId: string | null;
      nature: ExpenseNature | null;
      bucketId: string | null;
      description: string | null;
    }[];
    checks: { month: number; bucketId: string; status: AllocationStatus }[];
    budget: { stocks: number; crypto: number; travel: number; otherSavings: number } | null;
    reconciliation: {
      month: number;
      measure: string;
      workbook: number | null;
      imported: number;
      matches: boolean;
    }[];
    unmappedCategories: string[];
    errors: string[];
    warnings: string[];
    canCommit: boolean;
    reconciled: boolean;
  };
}

export interface ImportSummary {
  id: string;
  kind: string;
  fileName: string;
  status: ImportPreview['status'];
  created: number;
  skipped: number;
  createdAtUtc: string;
  committedAtUtc: string | null;
  rolledBackAtUtc: string | null;
}

// ---- Investments

export type AssetClass = 'Stock' | 'Etf' | 'Bond' | 'Fund' | 'Crypto' | 'Cash' | 'Other';
/** 'Manual' = coins entered by hand (an exchange account or wallet), priced from public quotes. */
export type Broker = 'Trading212' | 'InteractiveBrokers' | 'Binance' | 'Demo' | 'Manual';

export interface CoinMatch {
  id: string;
  symbol: string;
  name: string;
}

export type RewardKind = 'Staking' | 'Earn' | 'Airdrop' | 'Other';

export interface HoldingReward {
  id: string;
  receivedOn: string;
  quantity: number;
  kind: RewardKind;
  note: string | null;
  /** EUR value on the day received (counted as income). */
  valueBase: number | null;
}

export interface ManualHolding {
  id: string;
  accountId: string;
  location: string;
  securityId: string;
  coinId: string;
  symbol: string;
  name: string;
  quantity: number;
  averagePrice: number;
  heldSince: string;
  notes: string | null;
  rewardQuantity: number;
  rewards: HoldingReward[];
}

export interface ManualHoldingsView {
  holdings: ManualHolding[];
  locations: string[];
  pricesEnabled: boolean;
}

/** Period a return is measured over: the portfolio page's selector. */
export type ReturnPeriod = '1M' | 'YTD' | '1Y' | 'ALL';

/**
 * What a day change compares with: the previous trading day's close (shares, ETFs), the price 24 hours ago
 * (coins, quoted around the clock) or both (a total).
 */
export type DayChangeBasis = 'PreviousClose' | 'Rolling24Hours' | 'Mixed';

/**
 * Return over a period. ALL: value minus net contributions since `from` (the first deposit, trade or valuation).
 * 1M/YTD/1Y: `percent` is time-weighted (deposits don't distort it) and `gain` is the value change minus money put
 * in during the period. `partial`: history starts after the period's start, at `from`.
 */
export interface PeriodReturn {
  period: ReturnPeriod;
  gain: number | null;
  percent: number | null;
  from: string | null;
  partial: boolean;
  timeWeighted: boolean;
  /** Crypto wallets: the coins' gain over their cost, not a return since a date. */
  costBased?: boolean;
}

export interface PortfolioSummary {
  totalValue: number;
  marketValue: number;
  cash: number;
  netContributions: number;
  totalReturn: number;
  totalReturnPercent: number | null;
  realizedPnl: number;
  unrealizedPnl: number;
  dividends: number;
  fees: number;
  positions: number;
  lastSyncUtc: string | null;
  accounts: AccountTotal[];
  dayChange: number | null;
  dayChangePercent: number | null;
  /** First deposit, trade or valuation of the scope. */
  since?: string | null;
  periodReturn?: PeriodReturn | null;
  dayChangeBasis?: DayChangeBasis;
}

/** One account of the portfolio (a broker account or a crypto wallet), as its own scoped summary would show it. */
export interface AccountTotal {
  accountId: string;
  name: string;
  broker: Broker;
  marketValue: number;
  cash: number;
  netContributions: number;
  totalReturn: number;
  totalReturnPercent: number | null;
  dayChange: number | null;
  dayChangePercent: number | null;
  positions: number;
  since?: string | null;
  periodReturn?: PeriodReturn | null;
  dayChangeBasis?: DayChangeBasis;
}

export interface PositionLine {
  securityId: string;
  symbol: string;
  isin: string | null;
  name: string;
  currency: string;
  assetClass: AssetClass;
  quantity: number;
  averagePrice: number;
  lastPrice: number;
  marketValueBase: number;
  costBase: number;
  unrealizedPnlBase: number;
  unrealizedPnlPercent: number | null;
  portfolioWeight: number;
  holdings: {
    accountId: string;
    accountName: string;
    broker: Broker;
    quantity: number;
    averagePrice: number;
  }[];
  /** Change since the previous recorded close (EUR) — coins: over 24 hours; null until a reference price exists. */
  dayChangeBase: number | null;
  dayChangePercent: number | null;
  dayChangeBasis?: DayChangeBasis;
}

export interface AllocationLine {
  assetClass: AssetClass;
  value: number;
  actual: number;
  target: number | null;
  difference: number | null;
}

export interface DividendSummary {
  totalNetBase: number;
  byMonth: { period: string; amount: number }[];
  bySecurity: { symbol: string; name: string; amount: number }[];
  items: {
    paidOn: string;
    symbol: string;
    name: string;
    broker: Broker;
    gross: number;
    withholdingTax: number;
    net: number;
    currency: string;
    netBase: number;
    withholdingDerived: boolean;
  }[];
}

/** The last 12 months of dividends by calendar month, for every position (payers or not). */
export interface DividendCalendar {
  from: string;
  to: string;
  rows: {
    securityId: string;
    symbol: string;
    name: string;
    assetClass: AssetClass;
    marketValueBase: number;
    portfolioWeight: number;
    /** January … December. */
    months: number[];
    total: number;
    yield: number | null;
  }[];
  /** Totals for January … December. */
  months: number[];
  total: number;
  monthlyAverage: number;
}

export interface PerformanceReport {
  from: string;
  to: string;
  timeWeightedReturn: number | null;
  moneyWeightedReturn: number | null;
  startValue: number;
  endValue: number;
  netFlows: number;
  gain: number;
  series: { date: string; value: number; netContributions: number }[];
  /** History before this day was reconstructed from transactions and public closing prices. */
  reconstructedBefore: string | null;
  /** Reconstructed days on which a holding was valued at a trade price instead of a closing price. */
  estimatedDays: number;
}

export type ManualAssetKind =
  'RealEstate' | 'Vehicle' | 'Crypto' | 'Pension' | 'Other' | 'Loan' | 'Mortgage' | 'OtherDebt';

export interface ManualAsset {
  id: string;
  name: string;
  kind: ManualAssetKind;
  currency: string;
  isLiability: boolean;
  currentValue: number | null;
  valuedOn: string | null;
  history: { date: string; value: number }[];
}

export interface NetWorthHistory {
  current: {
    date: string;
    assets: number;
    liabilities: number;
    netWorth: number;
    cash: number;
    investments: number;
    manualAssets: number;
    /** Restricted-use balances (meal card, benefits), part of the assets. */
    restricted?: number;
    /** What people owe the owner for shared costs, part of the assets. */
    receivable?: number;
    lines: {
      group: 'cash' | 'restricted' | 'investments' | 'manual' | 'liability' | 'receivable';
      name: string;
      value: number;
    }[];
  };
  changeSinceStart: number | null;
  changeSinceStartPercent: number | null;
  startDate: string | null;
  series: { date: string; assets: number; liabilities: number; netWorth: number }[];
}

// ---- Integrations

export interface ProviderInfo {
  kind: Broker;
  name: string;
  fields: { key: string; label: string; secret: boolean; required: boolean; hint: string | null }[];
  setupHint: string;
}

export interface SyncJob {
  id: string;
  trigger: 'Scheduled' | 'Manual' | 'CsvImport';
  outcome: 'Running' | 'Succeeded' | 'PartiallySucceeded' | 'Failed';
  startedAtUtc: string;
  finishedAtUtc: string | null;
  imported: number;
  updated: number;
  ignored: number;
  errors: string[];
}

export interface Connection {
  id: string;
  kind: Broker;
  displayName: string;
  accountId: string;
  status: 'Active' | 'NeedsAttention' | 'Disabled';
  lastError: string | null;
  lastSuccessfulSyncUtc: string | null;
  credentialsExpireOn: string | null;
  lastJob: SyncJob | null;
}

// ---- Loans

export type LoanRateType = 'Fixed' | 'Variable';
export type PrepaymentMode = 'ReduceTerm' | 'ReducePayment';

export interface Instalment {
  number: number;
  date: string;
  annualRatePercent: number;
  payment: number;
  interest: number;
  principal: number;
  prepaid: number;
  balance: number;
  /** Bank charges on top of interest + capital: commission, Imposto do Selo, insurance. */
  fee?: number;
  stampDuty?: number;
  insurance?: number;
  /** What leaves the account: payment + charges. */
  total?: number;
}

export interface LoanSummary {
  accountId: string;
  accountName: string;
  principal: number;
  firstPaymentOn: string;
  termMonths: number;
  rateType: LoanRateType;
  revisionMonths: number | null;
  indexName: string | null;
  spreadPercent: number | null;
  outstanding: number;
  paidOffShare: number;
  instalmentsPaid: number;
  instalmentsLeft: number;
  next: Instalment | null;
  endDate: string | null;
  interestPaid: number;
  interestLeft: number;
  currentRatePercent: number;
  nextRevision: string | null;
  /** Bank account the instalments are paid from (each one is then proposed for booking). */
  paymentAccountId?: string | null;
  pendingInstalments?: number;
  monthlyFee?: number;
  stampDuty?: boolean;
  monthlyInsurance?: number;
  /** How interest is counted: equal months, or real days over 360 like most banks. */
  dayCount?: 'Monthly' | 'Actual360';
}

export interface LoanDetail {
  summary: LoanSummary;
  rates: {
    id: string;
    effectiveFrom: string;
    annualRatePercent: number;
    indexRatePercent: number | null;
  }[];
  prepayments: { id: string; on: string; amount: number; mode: PrepaymentMode }[];
  plan: Instalment[];
}

export interface PrepaymentSimulation {
  endDateBefore: string | null;
  endDateAfter: string | null;
  monthsSaved: number;
  paymentBefore: number;
  paymentAfter: number;
  interestBefore: number;
  interestAfter: number;
  interestSaved: number;
}

/** Coins sent from an exchange to other wallets and the cost they carried when they left. */
export interface SentCoins {
  connection: string;
  asset: string;
  quantity: number;
  cost: number;
  averageCost: number;
  lastSentOn: string;
}

/** Which list of the bank inbox: waiting for a decision, ignored, or linked automatically. */
export type InboxList = 'New' | 'Ignored' | 'AutoLinked';
export type MovementDirection = 'In' | 'Out';
/** Where a suggestion came from: a rule learned from earlier confirmations, the AI, or nothing. */
export type SuggestionSource = 'Rule' | 'Ai' | 'None';

export interface InboxTransaction {
  id: string;
  occurredOn: string;
  description: string | null;
  amount: number;
}

/** A booked bank movement waiting in the inbox; it counts nowhere until confirmed or linked. */
export interface InboxItem {
  id: string;
  accountId: string;
  accountName: string;
  bookedOn: string;
  amount: number;
  currency: string;
  direction: MovementDirection;
  description: string | null;
  counterparty: string | null;
  suggestedType: TransactionType;
  suggestedCategoryId: string | null;
  suggestedCounterAccountId: string | null;
  suggestionSource: SuggestionSource;
  isFlagged: boolean;
  duplicateCandidates: InboxTransaction[];
  linkedTransaction: InboxTransaction | null;
  match?: InboxMatch | null;
  /** Several things it could equally be: the owner picks one. */
  matchCandidates?: InboxMatch[];
}

/** What a movement is taken for. `id` is the entry, the transaction already recorded, or the person, by `kind`. */
export interface InboxMatch {
  kind: 'Recurring' | 'AlreadyRecorded' | 'Person';
  id: string;
  name: string;
  dueOn: string | null;
  showsMonth: boolean;
  expectedAmount: number | null;
  expectedCurrency: string | null;
  difference: number | null;
  tolerancePercent: number | null;
  /** What the person owes now (negative: the owner owes them), and after this payment. */
  balance: number | null;
  balanceAfter: number | null;
}

export interface InboxOptions {
  entries: InboxMatch[];
  people: InboxMatch[];
}

export interface InboxConfirmRequest {
  type?: TransactionType;
  categoryId?: string | null;
  nature?: ExpenseNature | null;
  counterAccountId?: string | null;
  description?: string | null;
  fxRate?: number | null;
  /** The recurring entry this movement fulfils. */
  expectedId?: string;
}

/** A merchant rule learned from confirmations: later movements from the merchant get its type and category. */
export interface CategoryRule {
  id: string;
  merchantKey: string;
  type: TransactionType;
  categoryId: string | null;
  nature: ExpenseNature | null;
  counterAccountId: string | null;
  hits: number;
  lastUsed: string;
}

export interface CategoryRuleRequest {
  type: TransactionType;
  categoryId: string | null;
  nature: ExpenseNature | null;
  counterAccountId: string | null;
}

/** The owner's inbox preferences. AI category suggestions are off until the owner turns them on. */
export interface InboxSettings {
  aiSuggestionsEnabled: boolean;
  amountTolerancePercent: number;
  matchWindowDays: number;
}

/** Whether the owner's bank provider application is set up. The key itself is never returned. */
export interface BankProvider {
  configured: boolean;
  applicationId: string | null;
}

export interface BankInstitution {
  name: string;
  country: string;
  logo: string | null;
  maxConsentDays: number;
}

export type BankConnectionStatus = 'Pending' | 'Active' | 'NeedsAttention' | 'Paused';

/** A shared bank account: only the last four characters of its IBAN. */
export interface BankAccount {
  id: string;
  name: string | null;
  maskedIban: string | null;
  currency: string;
  appAccountId: string | null;
  syncFrom: string;
  lastBookedOn: string | null;
}

/** One consent at one bank. Never carries the provider session or keys. */
export interface BankConnection {
  id: string;
  displayName: string;
  bank: string;
  country: string;
  provider: 'Demo' | 'EnableBanking';
  status: BankConnectionStatus;
  consentExpiresOn: string | null;
  lastSync: string | null;
  lastError: string | null;
  accounts: BankAccount[];
}

/** Maps a bank account to an existing app account, or to a new one created from it. */
export type MapBankAccountRequest = { syncFrom: string | null } & (
  { appAccountId: string } | { createAccount: { name: string; type: AccountKind } }
);

/** What the inbox does with one movement of a statement file. */
export type InboxAdmission = 'New' | 'Known' | 'Pending' | 'Invalid';

export interface StatementRow {
  bookedOn: string;
  description: string | null;
  amount: number;
  currency: string;
  direction: 'In' | 'Out';
  status: InboxAdmission;
}

export interface StatementPreview {
  bank: string;
  rows: StatementRow[];
  new: number;
  alreadyKnown: number;
}

/** `linked` movements matched a transaction typed by hand, so they skip the inbox. */
export interface StatementImportResult {
  added: number;
  linked: number;
  skipped: number;
}
