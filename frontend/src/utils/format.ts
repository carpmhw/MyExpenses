import type { CurrencyCode } from '../types'

/** 遮蔽時取代金額的文字；不含任何位數資訊，讀屏也只會讀到遮蔽字元。 */
export const MASKED_AMOUNT = '••••••'

// 遮蔽判斷由 usePrivacyMode 註冊（同 configureApiSession 的反轉相依），讓本檔維持無 runtime 依賴，
// Node test runner 也能直接載入；判斷函式讀取 Vue ref，因此模板中的金額會隨切換自動重繪。
let isAmountHidden: () => boolean = () => false

/** 由隱私模式註冊目前是否遮蔽金額。 */
export function configureAmountMask(resolver: () => boolean): void {
  isAmountHidden = resolver
}

/**
 * 格式化支援幣別，null 表示目前無法換算。
 * 新臺幣與 formatMoney 一致（NT$ 前綴、最多兩位小數、不補零）；外幣保留幣別符號，
 * 小數位至少為該幣別慣例、最多保留到六位，避免把外幣原有精度捨去。只影響顯示，不改寫原始值。
 */
export function formatCurrency(amount: number | null | undefined, currencyCode: CurrencyCode): string {
  if (amount === null || amount === undefined) return '不可用'
  if (isAmountHidden()) return MASKED_AMOUNT
  if (currencyCode === 'TWD') return formatMoney(amount)

  return new Intl.NumberFormat('zh-TW', {
    style: 'currency',
    currency: currencyCode,
    maximumFractionDigits: 6,
  }).format(amount)
}

/**
 * 以 NT$ 前綴顯示金額，最多兩位小數。
 * 後端衍生金額（股價 × 股數、台帳均價分攤）刻意保留完整精度，捨入只在顯示層做；
 * 不補零，維持整數金額原本的外觀。
 */
export function formatMoney(amount: number): string {
  // 金額隱私模式由共用呈現層處理：所有經此格式化的文字、可存取名稱、提示與刻度都輸出遮蔽字元。
  if (isAmountHidden()) return MASKED_AMOUNT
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
