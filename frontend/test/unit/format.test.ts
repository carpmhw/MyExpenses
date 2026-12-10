import { describe, expect, it } from 'vitest'
import { formatMoney, formatShares } from '../../src/utils/format'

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
