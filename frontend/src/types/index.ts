/** 伺服器保存的固定預設；兩類獨立且允許未設定。 */
export interface TransactionDefaults {
  defaultBankAccountId: number | null
  defaultCreditCardId: number | null
}

/** 範本對應的記帳類型；一般收支與刷卡的可填欄位互斥。 */
export type TransactionTemplateKind = 'Income' | 'Expense' | 'CreditCard'

/** 範本參照狀態：Unset 可套用預設值，Invalid 必須由使用者重選或清除。 */
export type TemplateReferenceState = 'Unset' | 'Valid' | 'Invalid'

/** 新增或整筆取代範本的內容；不適用該類型的欄位必須為 null。 */
export interface TransactionTemplateRequest {
  name: string
  kind: TransactionTemplateKind
  amount: number | null
  categoryId: number | null
  paymentMethodId: number | null
  cardId: number | null
  description: string | null
  notes: string | null
  periods: number | null
}

export interface TransactionTemplate extends TransactionTemplateRequest {
  id: number
  references: { category: TemplateReferenceState; paymentMethod: TemplateReferenceState; card: TemplateReferenceState }
  createdAt: string
  updatedAt: string
}

/** 週期規則的記帳類型；刷卡規則每期確認時建立一筆單期刷卡。 */
export type RecurringRuleKind = 'Income' | 'Expense' | 'CreditCard'

/** 間隔單位；季、半年、年以 3、6、12 個月表示。 */
export type RecurringIntervalUnit = 'Week' | 'Month'

/** 規則狀態：Ended 為已過截止日，Terminated 為使用者終止。 */
export type RecurringRuleStatus = 'Active' | 'Paused' | 'Ended' | 'Terminated'

export type RecurringOccurrenceStatus = 'Confirmed' | 'Skipped'

/** 參照狀態與範本相同：Invalid 須在確認時重新選擇。 */
export interface RecurringReferences { category: TemplateReferenceState; paymentMethod: TemplateReferenceState; card: TemplateReferenceState }

/** 新增規則或預覽回溯待辦；建立後只有金額與描述可改。 */
export interface RecurringRuleRequest {
  kind: RecurringRuleKind
  amount: number
  description: string
  categoryId: number | null
  paymentMethodId: number | null
  cardId: number | null
  notes: string | null
  isSubscription: boolean
  startDate: string
  intervalUnit: RecurringIntervalUnit
  intervalCount: number
  endDate: string | null
}

/** 修改金額與描述，隔天生效。 */
export interface RecurringRuleChangeRequest { amount: number; description: string }

/** 本曆年費用：計畫值依目前規則延續推估（排除略過），實際值為已入帳金額，兩者分列。 */
export interface RecurringAnnualEstimate {
  year: number
  plannedAmount: number
  plannedCount: number
  basis: { amount: number; count: number }[]
  actualAmount: number
  actualCount: number
}

export interface RecurringRule {
  id: number
  kind: RecurringRuleKind
  categoryId: number | null
  paymentMethodId: number | null
  cardId: number | null
  notes: string | null
  isSubscription: boolean
  startDate: string
  intervalUnit: RecurringIntervalUnit
  intervalCount: number
  endDate: string | null
  terminatedOn: string | null
  status: RecurringRuleStatus
  /** 今天生效的金額與描述。 */
  amount: number
  description: string
  /** 隔天起生效、尚未套用的修改。 */
  scheduledChange: { effectiveFrom: string; amount: number; description: string } | null
  references: RecurringReferences
  pendingCount: number
  /** 今天之後第一個有效日期；已到期者列在待辦。 */
  nextDueDate: string | null
  annualEstimate: RecurringAnnualEstimate
  createdAt: string
  updatedAt: string
}

/** 儲存前預覽：回溯起日會立即產生的待辦數量。 */
export interface RecurringRulePreview { pendingCount: number; firstPendingDate: string | null; nextDueDate: string | null }

/** 一期待確認項目，內容為該到期日生效的規則版本。 */
export interface RecurringPendingItem {
  ruleId: number
  dueDate: string
  kind: RecurringRuleKind
  isSubscription: boolean
  amount: number
  description: string
  categoryId: number | null
  paymentMethodId: number | null
  cardId: number | null
  notes: string | null
  references: RecurringReferences
}

export interface RecurringPendingPage { items: RecurringPendingItem[]; total: number; page: number; pageSize: number }

export interface RecurringHistoryItem {
  ruleId: number
  dueDate: string
  status: RecurringOccurrenceStatus
  processedAtUtc: string
  description: string
  transactionId: number | null
  installmentId: number | null
  /** false 代表來源已刪除；該期不會重新成為待辦。 */
  sourceAvailable: boolean
}

export interface RecurringHistoryPage { items: RecurringHistoryItem[]; total: number; page: number; pageSize: number }

/** 確認草稿；只套用這一次，不回寫規則。 */
export interface RecurringConfirmRequest {
  amount: number
  date: string
  description: string
  categoryId: number | null
  paymentMethodId: number | null
  cardId: number | null
  notes: string | null
}

export interface RecurringOccurrenceResult {
  ruleId: number
  dueDate: string
  status: RecurringOccurrenceStatus
  transactionId: number | null
  installmentId: number | null
  replayed: boolean
}

export interface Category {
  id: number
  name: string
  type: 'Income' | 'Expense'
  icon: string
  color: string
  sortOrder: number
}

export interface Transaction {
  id: number
  type: 'Income' | 'Expense'
  amount: number
  date: string
  description: string | null
  notes: string | null
  categoryId: number
  paymentMethodId: number | null
  createdAt: string
  category: Category
  paymentMethod: PaymentMethod | null
}

export interface TransactionListSummary {
  totalAmount: number
  totalIncome: number
  totalExpense: number
  count: number
  dailyAverage: number
  maxAmount: number
}

export interface TransactionListResponse extends PaginatedResponse<Transaction> {
  summary: TransactionListSummary
}

export type InstallmentStatus = 'Active' | 'PaidOff'

export interface Installment {
  id: number
  transactionId: number | null
  cardId: number | null
  totalAmount: number
  periods: number
  perPeriod: number
  remainingPeriods: number
  status: InstallmentStatus
  purchaseDate: string
  createdAt: string
  description: string | null
  /** 使用者指定的支出類別；null 代表未分類，舊 API 回應可能缺少此欄。 */
  categoryId?: number | null
  categoryName?: string | null
  transaction: Transaction | null
  card: CreditCard | null
  payments: InstallmentPayment[]
}

export interface InstallmentPayment {
  id: number
  installmentId: number
  period: number
  amount: number
  paidDate: string | null
  dueDate: string | null
  isPaid: boolean
  /** 由網路匯款結清時的匯款識別；不可直接取消或改實繳日。 */
  linkedWithdrawalId?: number | null
}

export interface InstallmentListSummary {
  totalCount: number
  activeCount: number
  dueAmount: number
  duePaymentCount: number
}

export interface InstallmentListResponse extends PaginatedResponse<Installment> {
  summary: InstallmentListSummary
}

export interface InstallmentCommandResponse {
  id: number
  transactionId: number | null
  cardId: number | null
  totalAmount: number
  periods: number
  perPeriod: number
  remainingPeriods: number
  status: InstallmentStatus
  purchaseDate: string
  createdAt: string
  description: string | null
  categoryId?: number | null
  categoryName?: string | null
  transaction: Pick<Transaction, 'id' | 'type' | 'amount' | 'date' | 'description' | 'notes' | 'categoryId' | 'paymentMethodId' | 'createdAt'> | null
  card: Pick<CreditCard, 'id' | 'bankName' | 'lastFourDigits' | 'cardNetwork' | 'statementDay' | 'dueDay' | 'creditLimit'> | null
  payments: InstallmentPayment[]
}

export interface InstallmentPurchaseRequest {
  transaction: {
    type: 'Expense'
    amount: number
    date?: string
    description: string
    notes?: string | null
    categoryId?: number
    categoryCode?: string
    category?: string
    paymentMethodId?: number
    paymentMethodCode?: string
    paymentMethod?: string
  }
  installment: {
    cardId: number
    periods: number
  }
}

export interface InstallmentPurchaseResponse {
  transaction: InstallmentCommandResponse['transaction']
  installment: InstallmentCommandResponse
}

export interface StandaloneInstallmentRequest {
  transactionId: number | null
  cardId: number | null
  totalAmount: number
  periods: number
  purchaseDate: string
  description: string | null
  /** 只在使用者選了分類時送出；省略維持未分類與舊冪等雜湊。 */
  categoryId?: number
}

export interface UpdateInstallmentScheduleRequest {
  cardId?: number | null
  totalAmount?: number
  periods?: number
  purchaseDate?: string
  description?: string | null
}

export type ConsumptionSource = 'all' | 'ordinary' | 'credit_card'

/** 跨來源消費的單筆來源資料；sourceType 與 sourceId 合起來才是唯一識別。 */
export interface ConsumptionItem {
  sourceType: 'ordinary' | 'credit_card'
  sourceId: number
  date: string
  amount: number
  description: string | null
  notes: string | null
  categoryId: number | null
  categoryName: string | null
  categorySystemCode: string | null
  paymentMethodId: number | null
  paymentMethodName: string | null
  card: { id: number; bankName: string; lastFourDigits: string } | null
  transactionId: number | null
}

/** 消費查詢的涵蓋說明；未分類欄位在舊 API 不存在，缺少時代表不可用而不是零。 */
export interface ConsumptionCoverage {
  creditCardCategoriesAvailable: boolean
  categoryNote: string
  recognitionNote: string
  completenessNote: string
  uncategorizedCount?: number
  uncategorizedAmount?: number
}

export interface ConsumptionQueryResponse extends PaginatedResponse<ConsumptionItem> {
  basis: 'consumption'
  period: { startDate: string; endDate: string }
  timeZoneId: string
  filters: { source: ConsumptionSource; categoryId: number | null; search: string | null }
  summary: { totalAmount: number; ordinaryAmount: number; creditCardAmount: number; count: number }
  coverage: ConsumptionCoverage
  warnings: string[]
}

export interface CreditCard {
  id: number
  bankName: string
  lastFourDigits: string
  cardNetwork: string | null
  statementDay: number
  dueDay: number
  creditLimit: number
  notes: string | null
  createdAt: string
  updatedAt: string
}

/** 依卡片與截止年月彙總的未繳期款群組；dueMonth 為 null 表示未定期限（系統估算，非銀行正式帳單）。 */
export interface UnpaidPaymentGroup {
  cardId: number | null
  cardBankName: string | null
  cardLastFourDigits: string | null
  dueMonth: string | null
  earliestDueDate: string | null
  count: number
  amount: number
}

/**
 * 完整未繳群組與兩項合計。recentThrough 為後端以系統時區業務日算出的下月末（YYYY-MM-DD），
 * recentAmount 為截止日不晚於該日（含逾期）的未繳合計；舊版後端不回傳這兩欄，前端須視為近期金額不可用。
 */
export interface UnpaidPaymentGroupsResponse {
  items: UnpaidPaymentGroup[]
  groupCount: number
  paymentCount: number
  totalAmount: number
  recentThrough?: string
  recentAmount?: number
}

export interface UnpaidPaymentItem {
  paymentId: number
  installmentId: number
  period: number
  periods: number
  amount: number
  dueDate: string | null
  description: string | null
  purchaseDate: string
  transactionId: number | null
  cardId: number | null
}

export interface UnpaidPaymentItemsResponse {
  cardId: number | null
  dueMonth: string | null
  items: UnpaidPaymentItem[]
  count: number
  totalAmount: number
}

export type CurrencyCode = 'TWD' | 'USD' | 'JPY' | 'CNY' | 'HKD'

export interface BankAccount {
  id: number
  bankName: string
  accountNumber: string
  balance: number
  accountType: string
  currencyCode: CurrencyCode
  createdAt: string
  updatedAt: string
}

export interface BankAccountListItem extends BankAccount {
  convertedBalance: number | null
}

export interface BankAccountListResponse extends PaginatedResponse<BankAccountListItem> {
  baseCurrency: CurrencyCode
  totalBalanceInBaseCurrency: number | null
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  conversionAvailable: boolean
}

export type StockInstrumentType = 'Stock' | 'StockEtf' | 'BondEtf'
export type StockMarket = 'Unknown' | 'Twse' | 'Tpex'

export interface Stock {
  id: number
  name: string
  symbol: string
  market: StockMarket
  instrumentType: StockInstrumentType
  shares: number
  buyPrice: number
  currentPrice: number
  broker: string | null
  lastPriceUpdate: string | null
}

export interface StockMetadataUpdateRequest {
  name: string
  market: StockMarket
  currentPrice: number
  lastPriceUpdate: string | null
}

export interface StockListItem extends Stock {
  grossMarketValue: number
  buyCommission: number
  sellCommission: number
  securitiesTransactionTax: number
  estimatedNetSellValue: number
  estimatedGainLoss: number
  hasLedger: boolean
}

export interface StockOption {
  id: number
  name: string
  symbol: string
  broker: string | null
  shares: number
  hasLedger: boolean
}

export type StockOptionsStatus = 'idle' | 'loading' | 'ready' | 'error'

export interface StockListResponse extends PaginatedResponse<StockListItem> {
  totalEstimatedNetSellValue: number
  totalEstimatedGainLoss: number
}

export type StockTransactionType = 'OpeningBalance' | 'Buy' | 'Sell' | 'Dividend' | 'StockDividend'
export type EditableStockTransactionType = 'Buy' | 'Sell' | 'Dividend' | 'StockDividend'

export interface StockTransaction {
  id: number
  stockId: number
  type: StockTransactionType
  tradeDate: string
  sequence: number
  shares: number | null
  price: number | null
  fee: number
  tax: number
  cashAmount: number | null
  openingMarketValue: number | null
  notes: string | null
  createdAtUtc: string
  updatedAtUtc: string
}

export interface StockTransactionListItem {
  id: number
  stockId: number
  stockName: string
  symbol: string
  market: StockMarket
  broker: string | null
  type: StockTransactionType
  tradeDate: string
  sequence: number
  shares: number | null
  price: number | null
  fee: number
  tax: number
  cashAmount: number | null
  openingMarketValue: number | null
  notes: string | null
  grossAmount: number
  netCashFlow: number
  allocatedCostBasis: number | null
  realizedGainLoss: number
  netDividend: number
  remainingShares: number
  remainingCostBasis: number
  executionAveragePrice: number
}

export interface StockTransactionListResponse {
  items: StockTransactionListItem[]
  total: number
  page: number
  pageSize: number
}

export interface StockLedgerTransactionRequest {
  stockId: number
  type: StockTransactionType
  tradeDate: string
  shares?: number | null
  price?: number | null
  fee?: number
  tax?: number
  cashAmount?: number | null
  openingMarketValue?: number | null
  notes?: string | null
}

export interface StockTransactionCostEstimateRequest {
  stockId: number
  type: 'Buy' | 'Sell'
  shares: number
  price: number
}

export interface StockTransactionCostEstimateResponse {
  grossAmount: number
  fee: number
  tax: number
}

export interface StockLedgerBlockingStock {
  stockId: number
  symbol: string
  reason: string
  code: string
  buyPrice: number
  currentPrice: number
}

export interface StockLedgerInitializationResponse {
  initializedCount: number
  skippedCount: number
  blockingCount: number
  totalCount: number
  blockingStocks: StockLedgerBlockingStock[]
}

export interface StockPositionRequest {
  name: string
  symbol: string
  market: StockMarket
  instrumentType: StockInstrumentType
  shares: number
  buyPrice: number
  currentPrice: number
  tradeDate: string
  initialTransactionType: 'Buy' | 'OpeningBalance'
  broker?: string | null
  fee?: number
  tax?: number
  openingMarketValue?: number | null
  notes?: string | null
}

export interface StockLedgerProjection {
  remainingShares: number
  remainingCostBasis: number
  executionAveragePrice: number
}

export interface StockLedgerResult {
  projection: StockLedgerProjection
  realizedGainLoss: number
  netDividendIncome: number
  entries: unknown[]
  remainingShares: number
  remainingCostBasis: number
  executionAveragePrice: number
}

export interface StockPositionResponse {
  stock: Stock
  transaction: StockTransaction
  replay: StockLedgerResult
}

export type StockPerformanceUnavailableReason =
  | 'None'
  | 'NoHoldings'
  | 'NoLedgerHistory'
  | 'IncompleteLedgerCoverage'
  | 'PeriodBeforeTrackingStart'
  | 'InsufficientCashFlows'
  | 'NoCashFlowSignChange'
  | 'MissingTerminalValue'
  | 'MissingOpeningValue'
  | 'NoConvergence'
  | 'NonFiniteResult'
  | 'InsufficientHistoricalPrices'
  | 'ZeroDenominator'
  | 'InvalidPeriod'

export interface StockPerformanceMetric {
  value: number | null
  unavailableReason: StockPerformanceUnavailableReason
}

export type StockPerformanceOpeningValuationSource = 'None' | 'HistoricalRawClose' | 'Unavailable'

export interface StockPerformanceSummary {
  currentGrossMarketValue: number
  remainingCostBasis: number
  realizedGainLoss: number
  unrealizedGainLoss: number
  netDividendIncome: number
  totalGainLoss: number
}

export interface StockPerformanceDataQuality {
  activeInstrumentCount: number
  ledgerManagedInstrumentCount: number
  priceObservationCount: number
  priceCoverage: number
  trackingStartReason: StockPerformanceUnavailableReason
  hasIncompleteLedgerCoverage: boolean
}

export interface StockPerformanceMonthlyPoint {
  month: string
  endingMarketValue: number
  netContribution: number
  realizedGainLoss: number
  dividendIncome: number
  cumulativeTwr: number | null
}

export interface StockPerformanceInstrumentBreakdown {
  stockId: number
  name: string
  symbol: string
  market: StockMarket
  broker: string | null
  currentShares: number
  grossMarketValue: number
  remainingCostBasis: number
  realizedGainLoss: number
  unrealizedGainLoss: number
  dividendIncome: number
  totalGainLoss: number
  isClosed: boolean
}

export interface StockPerformanceReport {
  dateStart: string
  dateEnd: string
  trackingStartDate: string | null
  hasSyntheticOpeningBalances: boolean
  terminalValuationSource: string
  ledgerCoverage: StockPerformanceMetric
  summary: StockPerformanceSummary
  twr: StockPerformanceMetric
  xirr: StockPerformanceMetric
  xirrOpeningValue: number | null
  xirrOpeningValuationSource: StockPerformanceOpeningValuationSource
  monthlyPoints: StockPerformanceMonthlyPoint[]
  instrumentBreakdown: StockPerformanceInstrumentBreakdown[]
  dataQuality: StockPerformanceDataQuality
}

export interface StockStructureSummary {
  holdingCount: number
  totalEstimatedBuyCost: number
  totalGrossMarketValue: number
  totalEstimatedNetSellValue: number
  totalEstimatedGainLoss: number
  estimatedGainLossPercentage: number | null
}

export interface StockStructureInsight {
  code: string
  severity: 'Warning' | 'Info'
  message: string
  affectedName: string | null
  observedPercentage: number | null
  thresholdPercentage: number | null
  affectedCount: number | null
  amount: number | null
}

export interface StockStructureAllocation {
  key: string
  label: string
  value: number
  percentage: number | null
}

export interface StockStructureConcentration {
  top1Percentage: number | null
  top3Percentage: number | null
  top5Percentage: number | null
  hhi: number | null
  effectiveHoldingCount: number | null
}

export interface StockStructureDataQuality {
  holdingCount: number
  positivePriceCount: number
  missingLastPriceUpdateCount: number
  stalePriceCount: number
  positivePriceCoverage: number | null
  oldestLastPriceUpdateUtc: string | null
  latestLastPriceUpdateUtc: string | null
  staleAfterHours: number
  generatedAtUtc: string
}

export interface StockStructureHolding {
  id: number
  name: string
  symbol: string
  instrumentType: StockInstrumentType
  shares: number
  buyPrice: number
  currentPrice: number
  broker: string | null
  grossMarketValue: number
  buyCommission: number
  sellCommission: number
  securitiesTransactionTax: number
  estimatedBuyCost: number
  estimatedNetSellValue: number
  estimatedGainLoss: number
  allocationPercentage: number | null
}

export interface StockStructureReport {
  summary: StockStructureSummary
  insights: StockStructureInsight[]
  symbolAllocations: StockStructureAllocation[]
  instrumentTypeAllocations: StockStructureAllocation[]
  brokerAllocations: StockStructureAllocation[]
  marketAllocations: StockStructureAllocation[]
  concentration: StockStructureConcentration
  dataQuality: StockStructureDataQuality
  holdings: StockStructureHolding[]
  availableBrokers: string[]
  availableInstrumentTypes: StockInstrumentType[]
  generatedAt: string
}

export type StockMarketRiskUnavailableReason =
  | 'NoHoldings'
  | 'UnknownMarket'
  | 'BlankSymbol'
  | 'NonPositiveGrossValue'
  | 'InsufficientHistory'
  | 'NoEligibleInstruments'
  | 'CoverageBelowThreshold'
  | 'InsufficientCommonDates'
  | 'NotEnoughEligibleInstruments'
  | 'NonFiniteResult'
  | 'InvalidPeriod'

export type HistoricalPriceSyncStatus = 'Success' | 'ProviderError' | 'InvalidResponse' | 'NoData' | 'AmbiguousMarket'

export interface StockMarketRiskMetric {
  value: number | null
  unavailableReason: StockMarketRiskUnavailableReason | null
}

export interface StockMarketRiskInstrument {
  name: string
  symbol: string
  market: StockMarket
  grossMarketValue: number
  originalWeight: number
  renormalizedWeight: number
  observations: number
  annualizedVolatility: number | null
  exclusionReason: StockMarketRiskUnavailableReason | null
}

export interface StockMarketRiskVolatilityRanking {
  name: string
  symbol: string
  market: StockMarket
  grossMarketValue: number
  weight: number
  annualizedVolatility: number
  observations: number
}

export interface StockMarketRiskCorrelationLabel {
  name: string
  symbol: string
  market: StockMarket
}

export interface StockMarketRiskCorrelationMatrix {
  labels: StockMarketRiskCorrelationLabel[]
  values: (number | null)[][]
  commonObservationCount: number
  unavailableReason: StockMarketRiskUnavailableReason | null
}

export interface StockMarketRiskSyncWarning {
  symbol: string
  market: StockMarket
  status: HistoricalPriceSyncStatus
  safeMessage: string | null
  lastAttemptedAtUtc: string | null
  lastSucceededAtUtc: string | null
  latestTradingDate: string | null
}

export interface StockMarketRiskContribution {
  name: string
  symbol: string
  market: StockMarket
  grossMarketValue: number
  weight: number
  componentVolatilityContribution: number
  contributionPercentage: number
}

export interface StockMarketRiskReport {
  periodMonths: 3 | 6 | 12
  scenarioDescription: string
  calculationDate: string
  dataCutoffDate: string | null
  portfolioAnnualizedVolatility: StockMarketRiskMetric
  portfolioMaximumDrawdown: StockMarketRiskMetric
  eligibleMarketValueCoverage: number
  eligibleMarketValueCoverageMetric: StockMarketRiskMetric
  coverageThreshold: number
  commonObservationCount: number
  totalHoldingCount: number
  includedInstruments: StockMarketRiskInstrument[]
  excludedInstruments: StockMarketRiskInstrument[]
  volatilityRanking: StockMarketRiskVolatilityRanking[]
  correlationMatrix: StockMarketRiskCorrelationMatrix
  syncWarnings: StockMarketRiskSyncWarning[]
  riskContributions: StockMarketRiskContribution[]
}

export interface StockValueTrendPoint {
  month: string
  snapshotDate: string
  name: string
  totalStockValue: number
  basis: 'AssetsOnly' | 'AssetsMinusLiabilities'
}

export interface PaymentMethod {
  id: number
  name: string
  systemCode?: string | null
  icon: string
  sortOrder: number
  color: string
}

export type WithdrawalKind = 'Atm' | 'CardTransfer'

/** 提款回應內的扣款帳戶現況；updatedAt 供帳戶表單偵測過期資料。 */
export interface WithdrawalBankAccount {
  id: number
  bankName: string
  accountNumber: string
  currencyCode: CurrencyCode
  balance: number
  updatedAt: string
}

export interface WithdrawalPaymentLink {
  installmentPaymentId: number
  installmentId: number
  period: number
  periods: number
  amount: number
  dueDate: string | null
  description: string | null
}

export interface Withdrawal {
  id: number
  kind: WithdrawalKind
  amount: number
  date: string
  description: string | null
  bankAccountId: number
  bankAccount: WithdrawalBankAccount
  /** 是否已同步扣帳；升級前的歷史提款為 false，編刪不影響餘額。 */
  balanceApplied: boolean
  appliedCurrencyCode: CurrencyCode | null
  cardId: number | null
  card: { id: number; bankName: string; lastFourDigits: string } | null
  dueMonth: string | null
  /** 勾選合計與差額；ATM 及未關聯期款的匯款為 null。 */
  selectedTotal: number | null
  difference: number | null
  /** 匯款結清的期款；CardTransfer 為空陣列時代表未關聯期款。 */
  payments: WithdrawalPaymentLink[]
}

/** 建立提款或網路匯款的命令；不含同步旗標，由後端決定。 */
export interface CreateWithdrawalRequest {
  kind: WithdrawalKind
  amount: number
  date: string
  bankAccountId: number
  description?: string | null
  cardId?: number
  dueMonth?: string
  /** 網路匯款必填；空陣列代表只記錄扣款，此時不可帶 expectedSelectedTotal 與 confirmedDifference。 */
  installmentPaymentIds?: number[]
  expectedSelectedTotal?: number
  confirmedDifference?: number
  confirmedResultingBalance?: number
}

export interface UpdateWithdrawalRequest {
  amount: number
  date: string
  bankAccountId: number
  description?: string | null
  confirmedResultingBalance?: number
}

export interface WithdrawalListSummary {
  totalAmount: number
  count: number
  averageAmount: number
  maxAmount: number
  baseCurrency: CurrencyCode
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  conversionAvailable: boolean
  totalAmountInBaseCurrency: number
  atmAmount: number
  atmCount: number
  cardTransferAmount: number
  cardTransferCount: number
}

export interface WithdrawalListResponse extends PaginatedResponse<Withdrawal> {
  summary: WithdrawalListSummary
}

export interface MonthlyTrend {
  month: string
  income: number
  expense: number
}

export interface CategoryDistribution {
  categoryId: number
  categoryName: string
  color: string
  icon: string
  total: number
  percentage: number
}

export interface NetWorth {
  totalAssets: number
  totalLiabilities: number
  netWorth: number
  totalBankBalance: number
  baseCurrency: CurrencyCode
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  conversionAvailable: boolean
  bankAccounts: {
    bankName: string
    accountNumber: string
    currencyCode: CurrencyCode
    balance: number
    convertedBalance: number
  }[]
  stocks: { name: string; symbol: string; instrumentType: StockInstrumentType; shares: number; currentPrice: number; grossMarketValue: number; estimatedNetSellValue: number }[]
}

export interface ForecastPayment {
  cardBankName: string
  description: string | null
  period: number
  amount: number
  dueDate: string
}

export interface MonthlyForecast {
  month: string
  totalAmount: number
  payments: ForecastPayment[]
}

export interface MonthlySummary {
  totalIncome: number
  totalExpense: number
  totalBankBalance: number
  baseCurrency: CurrencyCode
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  conversionAvailable: boolean
}

export interface DashboardSummary {
  totalWithdrawals: number
  withdrawalCount: number
  totalExpenses: number
  expenseCount: number
  disposableBalance: number
  installmentDueAmount: number
  installmentDuePaymentCount: number
  activeInstallmentCount: number
  previousDisposableBalance: number
  baseCurrency: CurrencyCode
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  conversionAvailable: boolean
}

export interface BankDetail {
  bankName: string
  accountNumber: string
  accountType: string
  currencyCode: CurrencyCode
  balance: number
  exchangeRate: number
  baseCurrencyCode: CurrencyCode
  convertedBalance: number
}

export interface StockDetail {
  name: string
  symbol: string
  instrumentType: StockInstrumentType
  shares: number
  buyPrice: number
  currentPrice: number
  marketValue: number
  gainLoss: number
}

export interface SnapshotBatch {
  id: number
  name: string
  snapshotDate: string
  notes: string | null
  totalAssets: number
  totalLiabilities: number | null
  totalNetWorth: number
  netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
  totalBankBalance: number
  totalStockValue: number
  totalStockCost: number
  bankDetails: BankDetail[]
  stockDetails: StockDetail[]
  exchangeRateUpdatedAt: string | null
  exchangeRateIsStale: boolean
  /** 是否被總結報告引用為月結快照。 */
  isMonthEnd: boolean
}

export interface AutoSnapshotConfig {
  id: number
  isEnabled: boolean
  frequency: 'Daily' | 'Weekly' | 'Monthly'
  dayOfWeek: number | null
  dayOfMonth: number | null
  timeOfDay: string
  lastRunAt: string | null
}

export type ScheduledJobKey = 'AutomaticSnapshot' | 'StockPriceUpdate' | 'HistoricalMarketDataSync' | 'PeriodSummary'
export type ScheduledJobExecutionStatus = 'Running' | 'Succeeded' | 'PartiallySucceeded' | 'Failed' | 'Canceled' | 'Interrupted'

export interface ScheduledJobExecutionSummary {
  id: number
  jobKey: ScheduledJobKey
  scheduledForUtc: string
  scheduleTimeZoneId: string
  scheduledLocalDate: string
  status: ScheduledJobExecutionStatus
  startedAtUtc: string
  completedAtUtc: string | null
  attemptCount: number
  targetCount: number | null
  succeededCount: number
  failedCount: number
  affectedCount: number
  resultCode: string | null
  safeMessage: string | null
}

export interface ScheduleOverviewItem {
  jobKey: ScheduledJobKey
  displayName: string
  configurationSource: string
  isEnabled: boolean
  frequencyDescription: string
  scheduleTimeZoneId: string
  nextRunAtUtc: string | null
  latestExecution: ScheduledJobExecutionSummary | null
}

export interface ScheduleExecutionQuery {
  jobKey?: ScheduledJobKey | string
  status?: ScheduledJobExecutionStatus | string
  dateStart?: string
  dateEnd?: string
  page?: number
  pageSize?: number
}

export interface ScheduleExecutionHistoryResponse extends PaginatedResponse<ScheduledJobExecutionSummary> {}

export interface TrendPoint {
  id: number
  date: string
  name: string
  totalAssets: number
  totalLiabilities: number | null
  totalNetWorth: number
  netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
  totalBankBalance: number
  totalStockValue: number
  totalStockCost: number
}

export interface SnapshotListResponse extends PaginatedResponse<SnapshotBatch> {}

export interface NetWorthTrendPoint {
  month: string
  snapshotDate: string
  name: string
  totalAssets: number
  totalLiabilities: number
  netWorth: number
}

export interface SnapshotDiff {
  old: number
  new: number
  change: number
  changePercent: number
}

export interface CompareBankDetail {
  bankName: string
  accountNumber: string
  oldBalance: number
  newBalance: number
  oldCurrencyCode: CurrencyCode | null
  newCurrencyCode: CurrencyCode | null
  oldConvertedBalance: number
  newConvertedBalance: number
  currencyChanged: boolean
  change: number
  changePercent: number
}

export interface CompareStockDetail {
  name: string
  symbol: string
  oldShares: number
  newShares: number
  oldPrice: number
  newPrice: number
  oldValue: number
  newValue: number
  change: number
  changePercent: number
}

export interface SnapshotCompareResult {
  snapshot1: {
    id: number
    date: string
    name: string
    totalAssets: number
    totalLiabilities: number | null
    totalNetWorth: number
    netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
    totalBankBalance: number
    totalStockValue: number
    totalStockCost: number
  }
  snapshot2: {
    id: number
    date: string
    name: string
    totalAssets: number
    totalLiabilities: number | null
    totalNetWorth: number
    netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
    totalBankBalance: number
    totalStockValue: number
    totalStockCost: number
  }
  differences: {
    netWorth: SnapshotDiff
    netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
    assets: SnapshotDiff
    liabilities: SnapshotDiff | null
    bankBalance: SnapshotDiff
    stockValue: SnapshotDiff
    bankDetails: CompareBankDetail[]
    stockDetails: CompareStockDetail[]
  }
}

export interface User {
  id: number
  email: string
  displayName: string
  isTwoFactorEnabled: boolean
}

export interface SystemTimeZoneSettings {
  timeZoneId: string
}

export interface ApiToken {
  id: number
  name: string
  prefix: string
  scopes: string[] | null
  createdAt: string
  lastUsedAt: string | null
  expiresAt: string | null
  isRevoked: boolean
}

export interface AuthResponse {
  token?: string
  requiresTwoFactor?: boolean
  tempToken?: string
  user?: User
}

export interface TwoFactorSetupResponse {
  secret: string
  uri: string
}

export interface PaginatedResponse<T> {
  items: T[]
  total: number
  page: number
  pageSize: number
}

export interface ExchangeRateResponse {
  base: string
  rates: Record<string, number>
  updatedAt: string
  isStale: boolean
  warning?: string
}

// 期間總結報告；金額皆為 TWD，取不到的值為 null 而非 0。
export type PeriodSummaryPeriodType = 'Month' | 'Year'
export type PeriodSummaryUnavailableReason =
  | 'MissingStartSnapshot'
  | 'MissingEndSnapshot'
  | 'IncompatibleNetWorthBasis'

export interface PeriodSummaryIncomeExpense {
  income: number
  expense: number
  balance: number
}

export interface PeriodSummaryCategory {
  categoryId: number
  name: string
  amount: number
  percentage: number
  previousMonthAmount: number | null
}

export interface PeriodSummaryCardAmount {
  cardId: number | null
  bankName: string | null
  lastFourDigits: string | null
  amount: number
}

export interface PeriodSummarySnapshotValue {
  snapshotId: number
  snapshotDate: string
  netWorth: number
  netWorthBasis: 'AssetsOnly' | 'AssetsMinusLiabilities'
  bankBalance: number
  stockValue: number
}

export interface PeriodSummaryNetWorthPoint {
  snapshot: PeriodSummarySnapshotValue | null
  unavailableReason: PeriodSummaryUnavailableReason | null
}

export interface PeriodSummaryContent {
  schemaVersion: number
  incomeExpense: PeriodSummaryIncomeExpense
  differenceFromPreviousMonth: PeriodSummaryIncomeExpense | null
  topCategories: PeriodSummaryCategory[]
  creditCard: { total: number; cards: PeriodSummaryCardAmount[] }
  installments: { due: number; paid: number; unpaid: number; nextMonthDue: number | null }
  netWorth: {
    start: PeriodSummaryNetWorthPoint
    end: PeriodSummaryNetWorthPoint
    difference: { netWorth: number; bankBalance: number; stockValue: number } | null
    differenceUnavailableReason: PeriodSummaryUnavailableReason | null
  }
  investment: { realizedGainLoss: number; dividendIncome: number }
  annual: {
    months: { month: number; income: number; expense: number }[]
    twr: StockPerformanceMetric
    xirr: StockPerformanceMetric
    monthlyReportDifference: { income: number; expense: number } | null
  } | null
}

export interface PeriodSummaryPeriod {
  id: number
  periodType: PeriodSummaryPeriodType
  year: number
  /** 年報為 null。 */
  month: number | null
  isBackfilled: boolean
}

export interface PeriodSummaryListItem extends PeriodSummaryPeriod {
  generatedAtUtc: string
  isRead: boolean
  income: number
  expense: number
}

export interface PeriodSummaryListResponse extends PaginatedResponse<PeriodSummaryListItem> {
  nextScheduledAtUtc: string
}

export interface PeriodSummaryDetail extends PeriodSummaryPeriod {
  generatedAtUtc: string
  readAtUtc: string | null
  schemaVersion: number
  content: PeriodSummaryContent
}

export interface PeriodSummaryUnreadItem extends PeriodSummaryPeriod {
  income: number
  expense: number
  netWorthDifference: number | null
  netWorthDifferenceUnavailableReason: PeriodSummaryUnavailableReason | null
  topExpenseCategory: { name: string; amount: number } | null
}

export interface PeriodSummaryUnreadResponse {
  unreadCount: number
  latest: PeriodSummaryUnreadItem | null
}
