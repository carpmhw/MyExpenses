import type { CurrencyCode } from '../types'

/** 以 zh-TW locale 格式化支援幣別，null 表示目前無法換算。 */
export function formatCurrency(amount: number | null | undefined, currencyCode: CurrencyCode): string {
  if (amount === null || amount === undefined) return '不可用'

  return new Intl.NumberFormat('zh-TW', {
    style: 'currency',
    currency: currencyCode,
  }).format(amount)
}

/**
 * 以 NT$ 前綴顯示金額，最多兩位小數。
 * 後端衍生金額（股價 × 股數、台帳均價分攤）刻意保留完整精度，捨入只在顯示層做；
 * 不補零，維持整數金額原本的外觀。
 */
export function formatMoney(amount: number): string {
  return `NT$ ${amount.toLocaleString(undefined, { maximumFractionDigits: 2 })}`
}

/**
 * 格式化股數，1000 股以上顯示為張數。
 */
export function formatShares(shares: number): string {
  if (shares >= 1000) {
    const lots = Math.floor((shares / 1000) * 100) / 100
    return `${lots.toLocaleString(undefined, { maximumFractionDigits: 2 })} 張`
  }
  return `${shares.toLocaleString()} 股`
}
