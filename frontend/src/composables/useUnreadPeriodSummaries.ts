import { computed, effectScope, onScopeDispose, type EffectScope } from 'vue'
import { api } from '../api'
import type { PeriodSummaryUnreadResponse } from '../types'
import { useAsyncMutation } from './useAsyncMutation'
import { useAsyncQuery, type AsyncQueryState } from './useAsyncQuery'

interface SharedUnreadQuery {
  scope: EffectScope
  query: AsyncQueryState<PeriodSummaryUnreadResponse>
  consumers: number
}

let shared: SharedUnreadQuery | null = null

/**
 * 側邊欄紅點與 Dashboard 卡片共用同一個未讀查詢，避免兩處各自請求而不同步。
 * 查詢只在有使用者（皆位於登入後版面）時存在；全部卸載（登出、session 過期）即丟棄，
 * 下一個 session 不會沿用舊資料。必須在 setup 或 effect scope 內呼叫。
 */
export function useUnreadPeriodSummaries() {
  if (!shared) {
    // 獨立 scope：查詢的生命週期由引用計數決定，不綁在第一個呼叫它的元件上。
    const scope = effectScope(true)
    const query = scope.run(() => useAsyncQuery<PeriodSummaryUnreadResponse>({
      key: () => ({ resource: 'period-summary-unread' }),
      query: ({ signal }) => api.periodSummaries.unread({ signal }),
    }))!
    shared = { scope, query, consumers: 0 }
  }
  const current = shared
  current.consumers++
  onScopeDispose(() => {
    if (--current.consumers > 0) return
    current.scope.stop()
    shared = null
  })

  // 每個使用端各有一個 mutation：submit 會合併進行中的呼叫，跨使用端共用會吞掉另一份報告的標記。
  const markReadMutation = useAsyncMutation<number, void>({
    mutate: id => api.periodSummaries.markRead(id),
    onSuccess: () => current.query.refresh(),
  })

  return {
    status: current.query.status,
    // 首次查詢失敗時任一使用端重試，紅點與卡片會一起恢復。
    retry: current.query.retry,
    // 讓取得較新資料的頁面（總結報告列表）同步紅點與卡片。
    refresh: current.query.refresh,
    latest: computed(() => current.query.data.value?.latest ?? null),
    unreadCount: computed(() => current.query.data.value?.unreadCount ?? 0),
    markReadMutation,
  }
}
