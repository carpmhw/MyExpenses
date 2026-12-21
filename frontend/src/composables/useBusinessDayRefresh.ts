import { onMounted, onUnmounted } from 'vue'
import { useTimeZone } from './useTimeZone'

const DAY_CHECK_INTERVAL_MS = 60_000

/**
 * 回到前景，或系統時區的業務日跨日時呼叫 refresh。待辦由後端按需計算，
 * 頁面長時間開著也要在午夜後看到新到期的項目；隱藏中的分頁不刷新，回到前景時再補一次。
 * 必須在元件 setup 內呼叫。
 */
export function useBusinessDayRefresh(refresh: () => unknown): void {
  const timeZone = useTimeZone()
  let lastDay = timeZone.getToday()
  let timer: ReturnType<typeof setInterval> | undefined

  /** 業務日改變才刷新，避免每分鐘都發請求。 */
  function checkDay(): void {
    const today = timeZone.getToday()
    if (today === lastDay) return
    lastDay = today
    if (document.visibilityState === 'visible') void refresh()
  }

  /** 回到前景一律刷新：期間可能在其他裝置處理過待辦。 */
  function handleVisibilityChange(): void {
    if (document.visibilityState !== 'visible') return
    lastDay = timeZone.getToday()
    void refresh()
  }

  onMounted(() => {
    document.addEventListener('visibilitychange', handleVisibilityChange)
    timer = setInterval(checkDay, DAY_CHECK_INTERVAL_MS)
  })
  onUnmounted(() => {
    document.removeEventListener('visibilitychange', handleVisibilityChange)
    clearInterval(timer)
  })
}
