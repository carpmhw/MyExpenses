import type { PeriodSummaryPeriod, PeriodSummaryUnavailableReason } from '../types'

/** 列表、單份報告與摘要卡片共用同一套期間名稱。 */
export function formatPeriodSummaryTitle(period: Pick<PeriodSummaryPeriod, 'periodType' | 'year' | 'month'>): string {
  return period.periodType === 'Year'
    ? `${period.year} 年度年報`
    : `${period.year} 年 ${period.month} 月月報`
}

/** 淨值取不到時的原因說明；呼叫端須與「不可用」併陳，不得以 0 代替。 */
export function formatPeriodSummaryUnavailableReason(reason: PeriodSummaryUnavailableReason): string {
  return {
    MissingStartSnapshot: '缺少期初淨值資料',
    MissingEndSnapshot: '缺少期末淨值資料',
    IncompatibleNetWorthBasis: '淨資產基準不同，無法比較差額',
  }[reason]
}
