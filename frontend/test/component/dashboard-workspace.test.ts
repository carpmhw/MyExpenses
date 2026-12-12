import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import Dashboard from '../../src/pages/dashboard/index.vue'
import { api } from '../../src/api'
import { useWorkspacePreferences } from '../../src/composables/useWorkspacePreferences'
import { createTestRouter } from '../support/render'
import type { CreditCardBill } from '../../src/types'

const summary = {
  totalWithdrawals: 0, withdrawalCount: 0, totalExpenses: 0, expenseCount: 0, disposableBalance: 0,
  installmentDueAmount: 1855, installmentDuePaymentCount: 2, activeInstallmentCount: 0, previousDisposableBalance: 0,
  baseCurrency: 'TWD' as const, exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true,
}
const card = { id: 5, bankName: '測試銀行', lastFourDigits: '5555', cardNetwork: 'Visa', statementDay: 1, dueDay: 15, creditLimit: 1000, notes: null, createdAt: '', updatedAt: '' }

/** 建立指定截止日與金額的未繳帳單。 */
function bill(id: number, dueDate: string, totalAmount: number): CreditCardBill {
  return { id, cardId: 5, period: dueDate.slice(0, 7), totalAmount, paidAmount: 0, dueDate, isPaid: false, card }
}

/** 讓查詢與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入空的活動資料與摘要，近期應繳由各測試指定。 */
function mockEmptyActivity(): void {
  vi.spyOn(api.periodSummaries, 'unread').mockResolvedValue({ unreadCount: 0, latest: null })
  vi.spyOn(api.reports, 'dashboardSummary').mockResolvedValue(summary)
  vi.spyOn(api.withdrawals, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 50, summary: { totalAmount: 0, count: 0, averageAmount: 0, maxAmount: 0, baseCurrency: 'TWD', exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true, totalAmountInBaseCurrency: 0 } })
  vi.spyOn(api.transactions, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 50, summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 0, dailyAverage: 0, maxAmount: 0 } })
  vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 50, summary: { totalCount: 0, activeCount: 0, dueAmount: 0, duePaymentCount: 0 } })
}

/** 掛載總覽頁；路由含新增入口的目的頁。 */
async function mountDashboard() {
  const router = createTestRouter([
    { path: '/', component: { template: '<div />' } },
    { path: '/withdrawals', component: { template: '<div />' } },
    { path: '/transactions', component: { template: '<div />' } },
    { path: '/installments', component: { template: '<div />' } },
    { path: '/reports', component: { template: '<div />' } },
  ])
  await router.push('/')
  const wrapper = mount(Dashboard, { attachTo: document.body, global: { plugins: [router] } })
  await flush()
  return { wrapper, router }
}

/** 依 DOM 順序讀出目前顯示的可配置區塊。 */
function blockOrder(wrapper: Awaited<ReturnType<typeof mountDashboard>>['wrapper']): string[] {
  return wrapper.findAll('[data-testid^="dashboard-block-"]').map(block => block.attributes('data-testid')!.replace('dashboard-block-', ''))
}

describe('dashboard single entries, upcoming bills and empty states', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-02-27T04:00:00Z'))
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('shows one month selector and one report entry', async () => {
    mockEmptyActivity()
    vi.spyOn(api.creditCardBills, 'list').mockResolvedValue([])
    const { wrapper } = await mountDashboard()
    expect(wrapper.findAll('button').filter(button => button.text().includes('查看報表'))).toHaveLength(1)
    expect(wrapper.findAll('button[aria-label="回到當月"]')).toHaveLength(1)
    expect(wrapper.text()).not.toContain('2026 年 2 月')
    wrapper.unmount()
  })

  it('lists the three nearest unpaid bills including overdue ones without changing the period total', async () => {
    mockEmptyActivity()
    vi.spyOn(api.creditCardBills, 'list').mockResolvedValue([
      bill(1, '2026-03-10', 400),
      bill(2, '2026-02-26', 100),
      bill(3, '2026-03-02', 300),
      bill(4, '2026-02-27', 200),
    ])
    const { wrapper } = await mountDashboard()

    const rows = wrapper.findAll('[data-testid="dashboard-upcoming-bill"]').map(row => row.text())
    expect(rows).toHaveLength(3)
    expect(rows[0]).toContain('已逾期 1 天')
    expect(rows[0]).toContain('NT$ 100')
    expect(rows[1]).toContain('今日到期')
    expect(rows[2]).toContain('即將到期（剩餘 3 天）')
    expect(wrapper.get('[data-testid="dashboard-block-upcomingBills"]').text()).toContain('未計入本期信用卡應繳')
    expect(wrapper.get('[data-testid="dashboard-block-upcomingBills"] a').attributes('href')).toBe('/installments')
    expect(wrapper.findAll('[data-testid="dashboard-header-amount"]')[2].text()).toBe('NT$ 1,855')
    wrapper.unmount()
  })

  it('shows an error with retry for upcoming bills instead of claiming nothing is due', async () => {
    mockEmptyActivity()
    const bills = vi.spyOn(api.creditCardBills, 'list')
      .mockRejectedValueOnce(new Error('bills unavailable'))
      .mockResolvedValueOnce([bill(1, '2026-03-10', 400)])
    const { wrapper } = await mountDashboard()

    const block = wrapper.get('[data-testid="dashboard-block-upcomingBills"]')
    expect(block.get('[role="alert"]').text()).toContain('載入失敗')
    expect(block.text()).not.toContain('目前沒有未繳帳單')
    expect(wrapper.get('[data-testid="dashboard-block-activity"]').text()).toContain('本期提款合計')

    await block.findAll('button').find(button => button.text() === '重試')!.trigger('click')
    await flush()
    expect(bills).toHaveBeenCalledTimes(2)
    expect(wrapper.findAll('[data-testid="dashboard-upcoming-bill"]')).toHaveLength(1)
    wrapper.unmount()
  })

  it('keeps activity titles on empty months and offers the matching add entry', async () => {
    mockEmptyActivity()
    vi.spyOn(api.creditCardBills, 'list').mockResolvedValue([])
    const { wrapper, router } = await mountDashboard()

    const cards = wrapper.findAll('[data-testid="dashboard-activity-card"]')
    expect(cards).toHaveLength(3)
    expect(cards[0].text()).toContain('本期提款合計')
    expect(cards[0].text()).toContain('尚無提款記錄')
    expect(cards[1].text()).toContain('新增支出')
    expect(cards[2].text()).toContain('新增信用卡消費')
    await cards[0].findAll('button').find(button => button.text() === '新增提款')!.trigger('click')
    await flush()
    expect(router.currentRoute.value.path).toBe('/withdrawals')
    wrapper.unmount()
  })
})

describe('dashboard configurable blocks', () => {
  afterEach(() => {
    useWorkspacePreferences().reset()
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('reorders with the keyboard, hides the summary row, survives a reload and restores defaults', async () => {
    mockEmptyActivity()
    vi.spyOn(api.periodSummaries, 'unread').mockResolvedValue({
      unreadCount: 1,
      latest: { id: 9, periodType: 'Monthly', year: 2026, month: 1, isBackfilled: false, income: 1000, expense: 400, netWorthDifference: null, netWorthDifferenceUnavailableReason: null, topExpenseCategory: null },
    } as never)
    vi.spyOn(api.creditCardBills, 'list').mockResolvedValue([])
    const first = await mountDashboard()
    expect(blockOrder(first.wrapper)).toEqual(['upcomingBills', 'activity', 'summary'])

    await first.wrapper.get('button[aria-controls="dashboard-customize"]').trigger('click')
    const moveUp = first.wrapper.get('#dashboard-move-up-activity')
    ;(moveUp.element as HTMLButtonElement).focus()
    await moveUp.trigger('click')
    await flush()
    expect(document.activeElement?.id).toBe('dashboard-move-down-activity')
    const summaryToggle = first.wrapper.findAll('#dashboard-customize input[type="checkbox"]').find(input => input.element.parentElement?.textContent?.includes('摘要列'))!
    await summaryToggle.setValue(false)
    expect(blockOrder(first.wrapper)).toEqual(['activity', 'upcomingBills'])
    first.wrapper.unmount()

    useWorkspacePreferences().reload()
    const second = await mountDashboard()
    expect(blockOrder(second.wrapper)).toEqual(['activity', 'upcomingBills'])
    expect(second.wrapper.get('[data-testid="dashboard-hero-summary"]').text()).toContain('本月可支配餘額')
    expect(second.wrapper.text()).toContain('總結')

    await second.wrapper.get('button[aria-controls="dashboard-customize"]').trigger('click')
    await second.wrapper.findAll('button').find(button => button.text() === '還原預設')!.trigger('click')
    expect(blockOrder(second.wrapper)).toEqual(['upcomingBills', 'activity', 'summary'])
    expect(second.wrapper.findAll('[data-testid="dashboard-activity-card"]')).toHaveLength(3)
    expect(second.wrapper.get('[data-testid="dashboard-block-summary"]').text()).toContain('NT$ 1,855')
    second.wrapper.unmount()
  })
})
