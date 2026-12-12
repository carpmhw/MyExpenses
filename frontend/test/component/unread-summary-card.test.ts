import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import Dashboard from '../../src/pages/dashboard/index.vue'
import type { PeriodSummaryUnreadItem } from '../../src/types'
import { createFetchMock, jsonResponse } from '../support/deferred'
import { createTestRouter } from '../support/render'

/** 讓出一個 macrotask，使 mock 回應與後續的畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

const unreadItem: PeriodSummaryUnreadItem = {
  id: 5,
  periodType: 'Month',
  year: 2026,
  month: 11,
  isBackfilled: false,
  income: 50000,
  expense: 30000,
  netWorthDifference: 12000,
  netWorthDifferenceUnavailableReason: null,
  topExpenseCategory: { name: '餐飲', amount: 9000 },
}

const unmounts: Array<() => void> = []

/** 掛載 Dashboard；unread 回應由各案例控制，其餘查詢一律回成功的空資料。 */
async function mountDashboard(unread: () => Response, markRead = () => new Response(null, { status: 204 })) {
  const fetchMock = createFetchMock(input => {
    const url = String(input)
    if (url.endsWith('/read')) return markRead()
    if (url.endsWith('/period-summaries/unread')) return unread()
    if (url.includes('/credit-card-bills')) return jsonResponse([])
    if (url.includes('/dashboard-summary')) return jsonResponse({
      totalWithdrawals: 0, withdrawalCount: 0, totalExpenses: 0, expenseCount: 0, disposableBalance: 0,
      installmentDueAmount: 0, installmentDuePaymentCount: 0, activeInstallmentCount: 0,
      previousDisposableBalance: 0, baseCurrency: 'TWD', exchangeRateUpdatedAt: null,
      exchangeRateIsStale: false, conversionAvailable: true,
    })
    return jsonResponse({ items: [], total: 0, page: 1, pageSize: 50 })
  })
  const router = createTestRouter([
    { path: '/dashboard', component: { template: '<div />' } },
    { path: '/summaries/:id', component: { template: '<div />' } },
  ])
  await router.push('/dashboard')
  const wrapper = mount(Dashboard, {
    global: {
      plugins: [router],
      provide: {
        timeZone: { timeZoneId: { value: 'Asia/Taipei' }, isReady: { value: true }, loadError: { value: false }, getToday: () => '2026-12-01', formatDateTime: (value: string) => value },
      },
    },
  })
  unmounts.push(() => wrapper.unmount())
  await flush()
  await flush()
  const markCalls = () => fetchMock.mock.calls.filter(call => String(call[0]).endsWith('/read'))
  const card = () => wrapper.find('[data-testid="unread-summary-card"]')
  return { wrapper, router, markCalls, card }
}

/** 模擬後端：標記已讀後不再有未讀報告。 */
function unreadApi(item: PeriodSummaryUnreadItem) {
  let isRead = false
  return {
    unread: () => jsonResponse(isRead ? { unreadCount: 0, latest: null } : { unreadCount: 1, latest: item }),
    markRead: () => {
      isRead = true
      return new Response(null, { status: 204 })
    },
  }
}

describe('dashboard unread period summary card', () => {
  beforeEach(() => { unmounts.length = 0 })
  // 共用未讀查詢以引用計數決定生命週期，不卸載會把前一案例的資料帶到下一案例。
  afterEach(() => {
    unmounts.forEach(unmount => unmount())
    vi.unstubAllGlobals()
  })

  it('summarises the latest unread report', async () => {
    const api = unreadApi(unreadItem)
    const { card } = await mountDashboard(api.unread)
    const text = card().text()

    expect(text).toContain('2026 年 11 月總結')
    expect(text).toContain('NT$ 50,000')
    expect(text).toContain('NT$ 30,000')
    expect(text).toContain('+NT$ 12,000')
    expect(text).toContain('餐飲')
    expect(text).toContain('NT$ 9,000')
    expect(text).not.toContain('補產生')
  })

  it('titles a backfilled annual report and omits a missing top category', async () => {
    const api = unreadApi({ ...unreadItem, periodType: 'Year', year: 2026, month: null, isBackfilled: true, topExpenseCategory: null })
    const { card } = await mountDashboard(api.unread)

    expect(card().text()).toContain('2026 年度總結')
    expect(card().text()).toContain('補產生')
    expect(card().text()).not.toContain('支出最多分類')
  })

  it('shows nothing when there is no unread report', async () => {
    const { wrapper, card } = await mountDashboard(() => jsonResponse({ unreadCount: 0, latest: null }))

    expect(card().exists()).toBe(false)
    expect(wrapper.text()).not.toContain('未讀報告')
  })

  it('says unavailable instead of zero when net worth cannot be compared', async () => {
    const api = unreadApi({ ...unreadItem, netWorthDifference: null, netWorthDifferenceUnavailableReason: 'MissingEndSnapshot' })
    const { card } = await mountDashboard(api.unread)
    const netWorth = card().get('[data-testid="unread-summary-net-worth"]').text()

    expect(netWorth).toContain('不可用')
    expect(netWorth).toContain('缺少期末淨值資料')
    expect(netWorth).not.toContain('NT$ 0')
  })

  it('keeps the rest of the dashboard usable when the query fails, and recovers on retry', async () => {
    let fail = true
    const { wrapper, card } = await mountDashboard(() => fail
      ? jsonResponse({ detail: '失敗' }, 500)
      : jsonResponse({ unreadCount: 1, latest: unreadItem }))

    expect(wrapper.text()).toContain('未讀報告載入失敗')
    expect(wrapper.text()).toContain('本月可支配餘額')
    expect(wrapper.findAll('[data-testid="dashboard-activity-card"]')).toHaveLength(3)

    fail = false
    await wrapper.get('[data-testid="unread-summary-error"] button').trigger('click')
    await flush()

    expect(card().text()).toContain('2026 年 11 月總結')
    expect(wrapper.text()).not.toContain('未讀報告載入失敗')
  })

  it('opens the full report and marks it read', async () => {
    const api = unreadApi(unreadItem)
    const { card, router, markCalls } = await mountDashboard(api.unread, api.markRead)

    await card().get('a').trigger('click')
    await flush()

    expect(router.currentRoute.value.path).toBe('/summaries/5')
    expect(markCalls().map(call => String(call[0]))).toEqual(['/api/period-summaries/5/read'])
  })

  it('marks the report read and hides the card when closed', async () => {
    const api = unreadApi(unreadItem)
    const { card, router, markCalls } = await mountDashboard(api.unread, api.markRead)

    await card().get('button[aria-label="關閉總結摘要"]').trigger('click')
    await flush()

    expect(markCalls()).toHaveLength(1)
    expect(card().exists()).toBe(false)
    expect(router.currentRoute.value.path).toBe('/dashboard')
  })

  it('keeps the card with an explanation when closing cannot be saved', async () => {
    const api = unreadApi(unreadItem)
    const { card } = await mountDashboard(api.unread, () => jsonResponse({}, 500))

    await card().get('button[aria-label="關閉總結摘要"]').trigger('click')
    await flush()

    expect(card().text()).toContain('無法標記為已讀')
  })
})
