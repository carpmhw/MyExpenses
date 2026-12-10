import { describe, expect, it } from 'vitest'
import { effectScope } from 'vue'
import { useUnreadPeriodSummaries } from '../../src/composables/useUnreadPeriodSummaries'
import { createFetchMock, jsonResponse } from '../support/deferred'

/** 讓出一個 macrotask，使 mock 回應與後續的畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

// 模擬後端：標記已讀後未讀數量遞減。
function mockUnreadApi(initialCount: number) {
  let count = initialCount
  return createFetchMock(input => {
    if (String(input).endsWith('/read')) {
      count--
      return new Response(null, { status: 204 })
    }
    return jsonResponse({ unreadCount: count, latest: null })
  })
}

describe('useUnreadPeriodSummaries', () => {
  it('shares one request between consumers and updates both after marking read', async () => {
    const fetchMock = mockUnreadApi(2)
    const sidebarScope = effectScope()
    const cardScope = effectScope()
    const sidebar = sidebarScope.run(() => useUnreadPeriodSummaries())!
    const card = cardScope.run(() => useUnreadPeriodSummaries())!
    await flush()

    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(sidebar.unreadCount.value).toBe(2)

    await card.markReadMutation.submit(7)
    await flush()

    expect(String(fetchMock.mock.calls[1][0])).toBe('/api/period-summaries/7/read')
    expect(sidebar.unreadCount.value).toBe(1)
    expect(card.unreadCount.value).toBe(1)
    sidebarScope.stop()
    cardScope.stop()
  })

  it('drops the shared data once every consumer is gone', async () => {
    const fetchMock = mockUnreadApi(1)
    const first = effectScope()
    first.run(() => useUnreadPeriodSummaries())
    await flush()
    first.stop()

    const second = effectScope()
    const state = second.run(() => useUnreadPeriodSummaries())!
    // 重新登入後不可先沿用前一個 session 的未讀資料。
    expect(state.unreadCount.value).toBe(0)
    await flush()
    expect(fetchMock).toHaveBeenCalledTimes(2)
    second.stop()
  })

  it('lets any consumer recover from a failed first load for everyone', async () => {
    let fail = true
    createFetchMock(() => fail
      ? jsonResponse({ detail: '暫時失敗' }, 500)
      : jsonResponse({ unreadCount: 3, latest: null }))
    const sidebarScope = effectScope()
    const cardScope = effectScope()
    const sidebar = sidebarScope.run(() => useUnreadPeriodSummaries())!
    const card = cardScope.run(() => useUnreadPeriodSummaries())!
    await flush()
    expect(card.status.value).toBe('error')

    fail = false
    await card.retry()

    expect(sidebar.unreadCount.value).toBe(3)
    sidebarScope.stop()
    cardScope.stop()
  })
})
