import type { StockInstrumentType, StockListItem, StockMarket, StockOption } from '../types'

export const STOCK_INSTRUMENT_TYPE_OPTIONS: { value: StockInstrumentType; label: string }[] = [
  { value: 'Stock', label: '股票' },
  { value: 'StockEtf', label: '股票型 ETF' },
  { value: 'BondEtf', label: '債券 ETF' },
]

export const STOCK_MARKET_OPTIONS: { value: StockMarket; label: string }[] = [
  { value: 'Unknown', label: '待辨識' },
  { value: 'Twse', label: '上市' },
  { value: 'Tpex', label: '上櫃' },
]

// Formats stock instrument type values for Taiwan stock and ETF labels.
export function formatStockInstrumentType(value: StockInstrumentType | undefined | null): string {
  return STOCK_INSTRUMENT_TYPE_OPTIONS.find((option) => option.value === value)?.label ?? '股票'
}

// 將交易市場 enum 轉成股票管理頁使用的中文標籤。
export function formatStockMarket(value: StockMarket | undefined | null): string {
  return STOCK_MARKET_OPTIONS.find((option) => option.value === value)?.label ?? '待辨識'
}

/** 格式化交易 selector 使用的股票、名稱與券商辨識文字。 */
export function formatStockOption(stock: Pick<StockOption | StockListItem, 'symbol' | 'name' | 'broker'>): string {
  const broker = stock.broker?.trim() || '未設定券商'
  return `${stock.symbol} ${stock.name}｜${broker}`
}

/** 將績效 metric 的不可用原因轉成中文說明，股票績效報表與年報共用。 */
export function formatPerformanceUnavailableReason(reason: string): string {
  return {
    NoHoldings: '目前沒有持股',
    NoLedgerHistory: '尚無 Ledger 歷史',
    IncompleteLedgerCoverage: 'Ledger 覆蓋不完整',
    PeriodBeforeTrackingStart: '期間早於績效追蹤起點',
    InsufficientCashFlows: '現金流不足',
    NoCashFlowSignChange: '現金流沒有正負變化',
    MissingTerminalValue: '缺少期末價值',
    MissingOpeningValue: '缺少期初估值',
    NoConvergence: '計算未收斂',
    NonFiniteResult: '結果不是有限數值',
    InsufficientHistoricalPrices: '歷史價格不足',
    ZeroDenominator: '分母為零',
    InvalidPeriod: '期間無效',
  }[reason] ?? '資料不足'
}
