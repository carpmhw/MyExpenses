import { describe, expect, it } from 'vitest'
import { formatCurrency, formatMoney, formatShares } from '../../src/utils/format'

describe('formatMoney', () => {
  // 驗證後端未捨入的衍生金額（如股價 × 股數）最多只顯示兩位小數，不會出現第三位。
  it('limits unrounded amounts to two decimal places', () => {
    expect(formatMoney(1234.5678)).toBe('NT$ 1,234.57')
    expect(formatMoney(-1234.5678)).toBe('NT$ -1,234.57')
  })

  // 驗證整數金額維持原本不補小數的外觀。
  it('keeps whole amounts without decimals', () => {
    expect(formatMoney(1234)).toBe('NT$ 1,234')
  })
})

describe('formatShares', () => {
  // 驗證整數張數在換算後維持正確單位與數值。
  it('formats the exact one-lot boundary', () => {
    expect(formatShares(1000)).toBe('1 張')
  })

  // 驗證超過一張且會進位的股數只截斷，不會四捨五入。
  it('truncates large holdings instead of rounding', () => {
    expect(formatShares(1299)).toBe('1.29 張')
    expect(formatShares(1999.99)).toBe('1.99 張')
  })

  // 驗證格式化只產生文字，不會修改來源股數。
  it('does not mutate the source share count', () => {
    const shares = 1299

    formatShares(shares)

    expect(shares).toBe(1299)
  })

  // 驗證一張以下的持股維持以股數顯示。
  it('keeps holdings below one lot as shares', () => {
    expect(formatShares(999)).toBe('999 股')
  })
})

describe('formatCurrency', () => {
  // 新臺幣與 formatMoney 一致：NT$ 前綴、最多兩位小數且不補零。
  it('formats TWD like formatMoney without padding zeros', () => {
    expect(formatCurrency(1855, 'TWD')).toBe('NT$ 1,855')
    expect(formatCurrency(1234.5678, 'TWD')).toBe('NT$ 1,234.57')
  })

  // 外幣保留幣別符號與原有精度，不因幣別慣例而捨去小數。
  it('keeps the currency symbol and original precision for foreign currencies', () => {
    expect(formatCurrency(1234.5, 'USD')).toBe('US$1,234.50')
    expect(formatCurrency(1234.5678, 'USD')).toBe('US$1,234.5678')
    expect(formatCurrency(1500.25, 'JPY')).toBe('¥1,500.25')
    expect(formatCurrency(1500, 'JPY')).toBe('¥1,500')
  })

  // 缺值顯示不可用，而不是零。
  it('shows unavailable for a missing amount', () => {
    expect(formatCurrency(null, 'TWD')).toBe('不可用')
    expect(formatCurrency(undefined, 'USD')).toBe('不可用')
  })

  // 格式化不改寫原始數值。
  it('does not change the source value', () => {
    const amount = 1234.5678
    formatCurrency(amount, 'TWD')
    expect(amount).toBe(1234.5678)
  })
})
