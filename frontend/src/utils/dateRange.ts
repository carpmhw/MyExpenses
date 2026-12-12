import { addCalendarDays, addCalendarYears } from './timezone'

export interface DateRange {
  start: string
  end: string
}

export type DateRangePreset = 'today' | 'thisWeek' | 'thisMonth' | 'lastMonth' | 'last30Days' | 'thisYear' | 'custom'

export const dateRangePresetOptions: { value: DateRangePreset; label: string }[] = [
  { value: 'today', label: '今天' },
  { value: 'thisWeek', label: '本週' },
  { value: 'thisMonth', label: '本月' },
  { value: 'lastMonth', label: '上月' },
  { value: 'last30Days', label: '近 30 天' },
  { value: 'thisYear', label: '今年' },
  { value: 'custom', label: '自訂' },
]

const DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/

// 組出 YYYY-MM-DD；月份與日期以日曆數字處理，不經過時間點換算。
function formatParts(year: number, month: number, day: number): string {
  return `${year}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`
}

// 取得某年某月的最後一天，使用 Date.UTC 只為了日曆運算，避免主機時區影響。
function lastDayOfMonth(year: number, month: number): number {
  return new Date(Date.UTC(year, month, 0)).getUTCDate()
}

/** 判斷字串是否為實際存在的日曆日期（拒絕 2026-02-30 這類溢位日期）。 */
export function isValidDateOnly(value: string): boolean {
  if (!DATE_PATTERN.test(value)) return false
  const [year, month, day] = value.split('-').map(Number)
  return month >= 1 && month <= 12 && day >= 1 && day <= lastDayOfMonth(year, month)
}

/**
 * 依系統時區的「今天」計算日期捷徑。週一為週首；本週、本月、今年取完整日曆區間（可含未來日），
 * 近 30 天含今天共 30 天。呼叫端負責以 TimeZoneService 對應的時區取得 today，這裡只做日曆運算。
 */
export function getPresetRange(preset: Exclude<DateRangePreset, 'custom'>, today: string): DateRange {
  const [year, month, day] = today.split('-').map(Number)
  switch (preset) {
    case 'today':
      return { start: today, end: today }
    case 'thisWeek': {
      const weekday = new Date(Date.UTC(year, month - 1, day)).getUTCDay()
      const start = addCalendarDays(today, -((weekday + 6) % 7))
      return { start, end: addCalendarDays(start, 6) }
    }
    case 'thisMonth':
      return { start: formatParts(year, month, 1), end: formatParts(year, month, lastDayOfMonth(year, month)) }
    case 'lastMonth': {
      const previousYear = month === 1 ? year - 1 : year
      const previousMonth = month === 1 ? 12 : month - 1
      return { start: formatParts(previousYear, previousMonth, 1), end: formatParts(previousYear, previousMonth, lastDayOfMonth(previousYear, previousMonth)) }
    }
    case 'last30Days':
      return { start: addCalendarDays(today, -29), end: today }
    case 'thisYear':
      return { start: formatParts(year, 1, 1), end: formatParts(year, 12, 31) }
  }
}

/** 找出與起迄日完全相符的捷徑，沒有則視為自訂。 */
export function matchDateRangePreset(range: DateRange, today: string): DateRangePreset {
  for (const option of dateRangePresetOptions) {
    if (option.value === 'custom') continue
    const candidate = getPresetRange(option.value, today)
    if (candidate.start === range.start && candidate.end === range.end) return option.value
  }
  return 'custom'
}

/**
 * 驗證日期區間並回傳可顯示的錯誤；null 表示可送出。
 * 期間上限以「迄日往前推 N 個日曆年」為最早起日，與快照頁既有規則一致，閏日自動收斂到 2/28。
 */
export function validateDateRange(range: DateRange, maxYears: number): string | null {
  if (!isValidDateOnly(range.start) || !isValidDateOnly(range.end)) return '請輸入有效的起迄日。'
  if (range.start > range.end) return '起日不可晚於迄日。'
  if (range.start < addCalendarYears(range.end, -maxYears)) return `日期區間最多 ${maxYears} 年。`
  return null
}

/** 兩個日曆日期相差的天數（後者減前者）；以 UTC 日曆計算，不受主機時區或夏令時間影響。 */
export function calendarDaysBetween(from: string, to: string): number {
  const toUtc = (value: string) => {
    const [year, month, day] = value.slice(0, 10).split('-').map(Number)
    return Date.UTC(year, month - 1, day)
  }
  return Math.round((toUtc(to) - toUtc(from)) / 86400000)
}

export type DueDateTone = 'overdue' | 'soon' | 'normal'

/**
 * 以系統業務日描述帳單截止日：逾期顯示天數，今天與三天內為即將到期，其餘顯示剩餘天數。
 * 文字本身即傳達狀態，顏色只作輔助。
 */
export function describeDueDate(dueDate: string, today: string): { text: string; tone: DueDateTone } {
  const days = calendarDaysBetween(today, dueDate)
  if (days < 0) return { text: `已逾期 ${-days} 天`, tone: 'overdue' }
  if (days === 0) return { text: '今日到期', tone: 'soon' }
  if (days <= 3) return { text: `即將到期（剩餘 ${days} 天）`, tone: 'soon' }
  return { text: `剩餘 ${days} 天`, tone: 'normal' }
}
