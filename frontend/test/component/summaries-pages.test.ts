import { mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { describe, expect, it } from 'vitest'
import { effectScope } from 'vue'
import { useUnreadPeriodSummaries } from '../../src/composables/useUnreadPeriodSummaries'
import ListPage from '../../src/pages/summaries/index.vue'
import DetailPage from '../../src/pages/summaries/detail.vue'
import type { PeriodSummaryContent, PeriodSummaryDetail, PeriodSummaryListItem } from '../../src/types'
import { createFetchMock, deferred, jsonResponse } from '../support/deferred'

/** 讓出一個 macrotask，使 mock 回應與後續的畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

/** 掛載總結報告頁面，使用 memory router 避免依賴實際 App Shell。 */
async function mountPage(path: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/summaries', component: ListPage },
      { path: '/summaries/:id', component: DetailPage },
    ],
  })
  await router.push(path)
  await router.isReady()
  const wrapper = mount({ template: '<router-view />' }, { global: { plugins: [router] } })
  return { wrapper, router }
}

/** 建立列表回應。 */
function listResponse(items: PeriodSummaryListItem[]) {
  return {
    items,
    total: items.length,
    page: 1,
    pageSize: 20,
    nextScheduledAtUtc: '2026-12-31T15:50:00Z',
  }
}

const listItem: PeriodSummaryListItem = {
  id: 1,
  periodType: 'Month',
  year: 2026,
  month: 11,
  isBackfilled: false,
  generatedAtUtc: '2026-11-30T15:50:00Z',
  isRead: true,
  income: 50000,
  expense: 30000,
}

/** 建立完整的月報內容，個別測試只覆寫要驗證的區塊。 */
function monthContent(overrides: Partial<PeriodSummaryContent> = {}): PeriodSummaryContent {
  const snapshot = {
    snapshotId: 9,
    snapshotDate: '2026-11-28',
    netWorth: 900000,
    netWorthBasis: 'AssetsMinusLiabilities' as const,
    bankBalance: 600000,
    stockValue: 300000,
  }
  return {
    schemaVersion: 1,
    incomeExpense: { income: 50000, expense: 30000, balance: 20000 },
    differenceFromPreviousMonth: { income: 1000, expense: -500, balance: 1500 },
    topCategories: [{ categoryId: 1, name: '餐飲', amount: 12000, percentage: 40, previousMonthAmount: 11000 }],
    creditCard: { total: 8000, cards: [{ cardId: 1, bankName: '玉山', lastFourDigits: '1234', amount: 8000 }] },
    installments: { due: 3000, paid: 1000, unpaid: 2000, nextMonthDue: 2500 },
    netWorth: {
      start: { snapshot: { ...snapshot, snapshotDate: '2026-10-31', netWorth: 850000 }, unavailableReason: null },
      end: { snapshot, unavailableReason: null },
      difference: { netWorth: 50000, bankBalance: 40000, stockValue: 10000 },
      differenceUnavailableReason: null,
    },
    investment: { realizedGainLoss: 700, dividendIncome: 300 },
    annual: null,
    ...overrides,
  }
}

/** 建立單份報告回應。 */
function detail(overrides: Partial<PeriodSummaryDetail> = {}): PeriodSummaryDetail {
  return {
    id: 1,
    periodType: 'Month',
    year: 2026,
    month: 11,
    isBackfilled: false,
    generatedAtUtc: '2026-11-30T15:50:00Z',
    readAtUtc: '2026-12-01T00:00:00Z',
    schemaVersion: 1,
    content: monthContent(),
    ...overrides,
  }
}

/** 掛載單份報告頁並回傳 fetch 紀錄。 */
async function mountDetail(report: PeriodSummaryDetail) {
  const fetchMock = createFetchMock(input => {
    const url = String(input)
    if (url.endsWith('/read')) return new Response(null, { status: 204 })
    if (url.endsWith('/unread')) return jsonResponse({ unreadCount: 0, latest: null })
    return jsonResponse(report)
  })
  const { wrapper } = await mountPage(`/summaries/${report.id}`)
  await flush()
  await flush()
  const markCalls = () => fetchMock.mock.calls.filter(call => String(call[0]).endsWith('/read'))
  return { wrapper, markCalls }
}

describe('period summary list page', () => {
  it('shows loading until the list resolves', async () => {
    const pending = deferred<Response>()
    createFetchMock(() => pending.promise)
    const { wrapper } = await mountPage('/summaries')

    expect(wrapper.text()).toContain('載入中...')
    pending.resolve(jsonResponse(listResponse([])))
    await flush()
    wrapper.unmount()
  })

  it('explains when the first monthly report will be generated, in the system time zone', async () => {
    createFetchMock(() => jsonResponse(listResponse([])))
    const { wrapper } = await mountPage('/summaries')
    await flush()

    expect(wrapper.text()).toContain('第一份月報預計於 2026/12/31 23:50（系統時區）產生')
    wrapper.unmount()
  })

  it('shows the API error with a retry action', async () => {
    createFetchMock(() => jsonResponse({ detail: '列表失敗' }, 500))
    const { wrapper } = await mountPage('/summaries')
    await flush()

    expect(wrapper.get('[role="alert"]').text()).toContain('列表失敗')
    expect(wrapper.get('[role="alert"] button').text()).toBe('重試')
    wrapper.unmount()
  })

  it('lists reports in API order with unread and backfilled marks and links', async () => {
    createFetchMock(() => jsonResponse(listResponse([
      { ...listItem, id: 3, periodType: 'Year', month: null, isRead: false },
      { ...listItem, id: 2, month: 12, isBackfilled: true, generatedAtUtc: '2027-01-02T00:10:00Z' },
      listItem,
    ])))
    const { wrapper } = await mountPage('/summaries')
    await flush()

    const rows = wrapper.findAll('li')
    expect(rows.map(row => row.get('a').attributes('href'))).toEqual(['/summaries/3', '/summaries/2', '/summaries/1'])
    expect(rows[0].text()).toContain('2026 年度年報')
    expect(rows[0].text()).toContain('未讀')
    expect(rows[1].text()).toContain('2026 年 12 月月報')
    expect(rows[1].text()).toContain('補產生')
    expect(rows[1].text()).toContain('2027/01/02 08:10')
    expect(rows[1].text()).not.toContain('未讀')
    expect(rows[2].text()).toContain('NT$ 50,000')
    expect(rows[2].text()).not.toContain('補產生')
    wrapper.unmount()
  })
})

describe('period summary list and unread indicator', () => {
  it('refreshes the shared unread query after the list loads', async () => {
    let unreadCount = 0
    createFetchMock(input => String(input).endsWith('/unread')
      ? jsonResponse({ unreadCount, latest: null })
      : jsonResponse(listResponse([listItem])))
    // 模擬側邊欄：列表頁開啟前已取得「沒有未讀」。
    const scope = effectScope()
    const sidebar = scope.run(() => useUnreadPeriodSummaries())!
    await flush()
    unreadCount = 1

    const { wrapper } = await mountPage('/summaries')
    await flush()
    await flush()

    expect(sidebar.unreadCount.value).toBe(1)
    wrapper.unmount()
    scope.stop()
  })
})

describe('period summary detail page', () => {
  it('renders every monthly block', async () => {
    const { wrapper, markCalls } = await mountDetail(detail())
    const text = wrapper.text()

    expect(text).toContain('2026 年 11 月月報')
    for (const heading of ['收支總覽', '支出分類 Top 5', '信用卡消費', '分期與帳單', '淨值變化', '投資']) {
      expect(text).toContain(heading)
    }
    expect(text).toContain('+NT$ 1,000')
    expect(text).toContain('餐飲')
    expect(text).toContain('40.0%')
    expect(text).toContain('玉山 •••• 1234')
    expect(text).toContain('NT$ 2,500')
    expect(text).toContain('淨值依 11/28 快照')
    expect(text).toContain('+NT$ 50,000')
    expect(text).not.toContain('不可用')
    expect(text).not.toContain('補產生')
    expect(markCalls()).toHaveLength(0)
    wrapper.unmount()
  })

  it('marks an unread report as read when opened', async () => {
    const { wrapper, markCalls } = await mountDetail(detail({ readAtUtc: null }))

    expect(markCalls()).toHaveLength(1)
    expect(String(markCalls()[0][0])).toBe('/api/period-summaries/1/read')
    wrapper.unmount()
  })

  it('tells the user when marking as read fails', async () => {
    createFetchMock(input => String(input).endsWith('/read')
      ? jsonResponse({}, 500)
      : jsonResponse(detail({ readAtUtc: null })))
    const { wrapper } = await mountPage('/summaries/1')
    await flush()
    await flush()

    expect(wrapper.text()).toContain('無法標記為已讀')
    expect(wrapper.text()).toContain('收支總覽')
    wrapper.unmount()
  })

  it('shows the generation time of a backfilled report', async () => {
    const { wrapper } = await mountDetail(detail({ isBackfilled: true, generatedAtUtc: '2026-12-02T00:10:00Z' }))

    expect(wrapper.text()).toContain('補產生')
    expect(wrapper.text()).toContain('2026/12/02 08:10')
    wrapper.unmount()
  })

  it('shows unavailable with a reason instead of zero when there is no closing snapshot', async () => {
    const base = monthContent()
    const { wrapper } = await mountDetail(detail({
      content: monthContent({
        netWorth: {
          start: base.netWorth.start,
          end: { snapshot: null, unavailableReason: 'MissingEndSnapshot' },
          difference: null,
          differenceUnavailableReason: null,
        },
      }),
    }))
    const section = wrapper.get('[data-testid="summary-net-worth"]').text()

    expect(section).toContain('不可用')
    expect(section).toContain('缺少期末淨值資料')
    expect(section).not.toContain('NT$ 0')
    wrapper.unmount()
  })

  it('explains that different net worth bases cannot be compared', async () => {
    const base = monthContent()
    const { wrapper } = await mountDetail(detail({
      content: monthContent({
        netWorth: { ...base.netWorth, difference: null, differenceUnavailableReason: 'IncompatibleNetWorthBasis' },
      }),
    }))

    expect(wrapper.get('[data-testid="summary-net-worth"]').text()).toContain('淨資產基準不同，無法比較差額')
    wrapper.unmount()
  })

  it('renders annual months, returns with reasons, and the difference from monthly reports', async () => {
    const base = monthContent()
    const { wrapper } = await mountDetail(detail({
      periodType: 'Year',
      month: null,
      content: monthContent({
        differenceFromPreviousMonth: null,
        installments: { due: 3000, paid: 1000, unpaid: 2000, nextMonthDue: null },
        netWorth: {
          ...base.netWorth,
          start: { snapshot: { ...base.netWorth.start.snapshot!, snapshotDate: '2025-12-31' }, unavailableReason: null },
        },
        annual: {
          months: Array.from({ length: 12 }, (_, index) => ({ month: index + 1, income: 100 * (index + 1), expense: 10 })),
          twr: { value: 0.1234, unavailableReason: 'None' },
          xirr: { value: null, unavailableReason: 'InsufficientCashFlows' },
          monthlyReportDifference: { income: 0, expense: 1200 },
        },
      }),
    }))
    const text = wrapper.text()

    expect(wrapper.findAll('[data-testid="summary-annual-months"] tbody tr')).toHaveLength(12)
    expect(text).toContain('12.34%')
    expect(wrapper.get('[data-testid="summary-xirr"]').text()).toContain('不可用')
    expect(wrapper.get('[data-testid="summary-xirr"]').text()).toContain('現金流不足')
    expect(text).toContain('支出相差 +NT$ 1,200')
    expect(text).not.toContain('收入相差')
    expect(text).toContain('月報產生後的帳目異動')
    expect(text).toContain('淨值依 2025/12/31 快照')
    expect(text).not.toContain('下月預計應繳')
    wrapper.unmount()
  })

  it('does not mention monthly report differences when there are none', async () => {
    const { wrapper } = await mountDetail(detail({
      periodType: 'Year',
      month: null,
      content: monthContent({
        annual: {
          months: [],
          twr: { value: 0, unavailableReason: 'None' },
          xirr: { value: 0, unavailableReason: 'None' },
          monthlyReportDifference: null,
        },
      }),
    }))

    expect(wrapper.text()).not.toContain('相差')
    wrapper.unmount()
  })

  it('asks for a newer version instead of rendering an unknown schema', async () => {
    const { wrapper, markCalls } = await mountDetail(detail({
      schemaVersion: 2,
      readAtUtc: null,
      content: { schemaVersion: 2 } as PeriodSummaryContent,
    }))

    expect(wrapper.text()).toContain('此報告格式需要較新版本')
    expect(wrapper.text()).not.toContain('收支總覽')
    expect(markCalls()).toHaveLength(1)
    wrapper.unmount()
  })

  it('shows loading and then the API error', async () => {
    const pending = deferred<Response>()
    createFetchMock(input => String(input).endsWith('/unread')
      ? jsonResponse({ unreadCount: 0, latest: null })
      : pending.promise)
    const { wrapper } = await mountPage('/summaries/99')

    expect(wrapper.text()).toContain('載入中...')
    pending.resolve(jsonResponse({ detail: '找不到總結報告' }, 404))
    await flush()
    await flush()
    expect(wrapper.get('[role="alert"]').text()).toContain('找不到總結報告')
    wrapper.unmount()
  })
})
