import { describe, expect, it } from 'vitest'
import { describeDueDate, getPresetRange, matchDateRangePreset, validateDateRange } from '../../src/utils/dateRange'

describe('date range presets on the system calendar', () => {
  it('uses Monday as the first day of the week and full calendar ranges across a year boundary', () => {
    const today = '2026-01-05'
    expect(getPresetRange('today', today)).toEqual({ start: '2026-01-05', end: '2026-01-05' })
    expect(getPresetRange('thisWeek', today)).toEqual({ start: '2026-01-05', end: '2026-01-11' })
    expect(getPresetRange('thisWeek', '2026-01-04')).toEqual({ start: '2025-12-29', end: '2026-01-04' })
    expect(getPresetRange('thisMonth', today)).toEqual({ start: '2026-01-01', end: '2026-01-31' })
    expect(getPresetRange('lastMonth', today)).toEqual({ start: '2025-12-01', end: '2025-12-31' })
    expect(getPresetRange('last30Days', today)).toEqual({ start: '2025-12-07', end: '2026-01-05' })
    expect(getPresetRange('thisYear', today)).toEqual({ start: '2026-01-01', end: '2026-12-31' })
  })

  it('handles leap years', () => {
    expect(getPresetRange('thisMonth', '2028-02-10')).toEqual({ start: '2028-02-01', end: '2028-02-29' })
    expect(getPresetRange('lastMonth', '2028-03-31')).toEqual({ start: '2028-02-01', end: '2028-02-29' })
    expect(getPresetRange('last30Days', '2028-03-01')).toEqual({ start: '2028-02-01', end: '2028-03-01' })
    expect(getPresetRange('thisWeek', '2028-02-29')).toEqual({ start: '2028-02-28', end: '2028-03-05' })
  })

  it('recognises a preset from its dates and falls back to custom', () => {
    expect(matchDateRangePreset({ start: '2025-12-01', end: '2025-12-31' }, '2026-01-05')).toBe('lastMonth')
    expect(matchDateRangePreset({ start: '2026-01-05', end: '2026-01-05' }, '2026-01-05')).toBe('today')
    expect(matchDateRangePreset({ start: '2026-01-02', end: '2026-01-03' }, '2026-01-05')).toBe('custom')
  })
})

describe('date range validation', () => {
  it('rejects malformed dates, reversed ranges and ranges beyond the page limit', () => {
    expect(validateDateRange({ start: '2026-02-30', end: '2026-03-01' }, 1)).toBe('請輸入有效的起迄日。')
    expect(validateDateRange({ start: '', end: '2026-03-01' }, 1)).toBe('請輸入有效的起迄日。')
    expect(validateDateRange({ start: '2026-03-02', end: '2026-03-01' }, 1)).toBe('起日不可晚於迄日。')
    expect(validateDateRange({ start: '2025-02-28', end: '2026-03-01' }, 1)).toBe('日期區間最多 1 年。')
    expect(validateDateRange({ start: '2021-02-28', end: '2026-03-01' }, 5)).toBe('日期區間最多 5 年。')
  })

  it('accepts exactly the maximum period, including a whole leap year', () => {
    expect(validateDateRange({ start: '2025-03-01', end: '2026-03-01' }, 1)).toBeNull()
    expect(validateDateRange({ start: '2028-01-01', end: '2028-12-31' }, 1)).toBeNull()
    expect(validateDateRange({ start: '2027-02-28', end: '2028-02-29' }, 1)).toBeNull()
    expect(validateDateRange({ start: '2021-03-01', end: '2026-03-01' }, 5)).toBeNull()
  })
})

describe('bill due date description', () => {
  it('describes overdue, today, within three days and four days ahead', () => {
    const today = '2026-02-27'
    expect(describeDueDate('2026-02-26', today)).toEqual({ text: '已逾期 1 天', tone: 'overdue' })
    expect(describeDueDate('2026-02-27', today)).toEqual({ text: '今日到期', tone: 'soon' })
    expect(describeDueDate('2026-02-28', today)).toEqual({ text: '即將到期（剩餘 1 天）', tone: 'soon' })
    expect(describeDueDate('2026-03-02', today)).toEqual({ text: '即將到期（剩餘 3 天）', tone: 'soon' })
    expect(describeDueDate('2026-03-03', today)).toEqual({ text: '剩餘 4 天', tone: 'normal' })
    expect(describeDueDate('2027-01-01', '2026-12-31')).toEqual({ text: '即將到期（剩餘 1 天）', tone: 'soon' })
  })
})
