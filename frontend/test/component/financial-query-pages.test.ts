import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import { api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import WithdrawalsPage from '../../src/pages/withdrawals/index.vue'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import SnapshotsPage from '../../src/pages/snapshots/index.vue'
import { useWorkspacePreferences } from '../../src/composables/useWorkspacePreferences'
import { getPresetRange } from '../../src/utils/dateRange'

/** 讓路由、mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入各列表頁的參考資料與摘要回應，列表本身由各測試另外監看。 */
function mockReferenceData(): void {
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [{ id: 1, name: '餐飲', type: 'Expense', icon: '', color: '', sortOrder: 1 }], total: 1, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
  vi.spyOn(api.bankAccounts, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100, baseCurrency: 'TWD', totalBalanceInBaseCurrency: 0, exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true })
  vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [{ id: 5, bankName: '測試銀行', lastFourDigits: '5555', statementDay: 1, dueDay: 15, creditLimit: 1000, createdAt: '', updatedAt: '' }], total: 1, page: 1, pageSize: 100 })
  vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0, recentThrough: '2027-01-31', recentAmount: 0 })
}

/** 在指定網址掛載對應頁面。 */
async function mountAt(url: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/transactions', component: ExpensesPage },
      { path: '/withdrawals', component: WithdrawalsPage },
      { path: '/installments', component: InstallmentsPage },
      { path: '/snapshots', component: SnapshotsPage },
    ],
  })
  await router.push(url)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    attachTo: document.body,
    global: { plugins: [router], provide: { toast: { success: vi.fn(), error: vi.fn() }, darkMode: { isDark: ref(false), toggle: vi.fn() } } },
  })
  await flush()
  return { wrapper, router }
}

const transactionSummary = { totalAmount: 4321, totalIncome: 0, totalExpense: 4321, count: 33, dailyAverage: 0, maxAmount: 0 }

describe('financial list pages read conditions from the URL', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('sends one transaction query with every URL condition and shows the full summary', async () => {
    mockReferenceData()
    const list = vi.spyOn(api.transactions, 'list').mockResolvedValue({ items: [], total: 33, page: 2, pageSize: 15, summary: transactionSummary })
    const { wrapper, router } = await mountAt('/transactions?type=Expense&categoryId=1&startDate=2026-11-01&endDate=2026-11-30&search=咖啡&page=2')

    expect(list).toHaveBeenCalledTimes(1)
    expect(list.mock.calls[0][0]).toEqual({ page: 2, pageSize: 15, type: 'Expense', categoryId: 1, startDate: '2026-11-01', endDate: '2026-11-30', search: '咖啡' })
    expect(wrapper.get('[data-testid="transaction-summary"]').text()).toContain('NT$ 4,321')
    expect((wrapper.get('#transaction-search').element as HTMLInputElement).value).toBe('咖啡')

    await wrapper.get('#transaction-preset').setValue('today')
    await flush()
    expect(list).toHaveBeenCalledTimes(2)
    expect(list.mock.calls[1][0]).toMatchObject({ page: 1, categoryId: 1, search: '咖啡' })
    expect(router.currentRoute.value.query.page).toBeUndefined()
    wrapper.unmount()
  })

  it('maps withdrawal URL conditions to startDate/endDate with the page', async () => {
    mockReferenceData()
    const list = vi.spyOn(api.withdrawals, 'list').mockResolvedValue({ items: [], total: 0, page: 2, pageSize: 15, summary: { count: 0, totalAmount: 0, averageAmount: 0, maxAmount: 0, baseCurrency: 'TWD', exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true, totalAmountInBaseCurrency: 0 } })
    const { wrapper } = await mountAt('/withdrawals?startDate=2026-10-01&endDate=2026-10-31&page=2')

    expect(list).toHaveBeenCalledTimes(1)
    expect(list.mock.calls[0][0]).toEqual({ page: 2, pageSize: 15, startDate: '2026-10-01', endDate: '2026-10-31' })
    wrapper.unmount()
  })

  it('maps credit-card transaction URL conditions to dateStart/dateEnd, card and status', async () => {
    mockReferenceData()
    const list = vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15, summary: { totalCount: 0, activeCount: 0, dueAmount: 0, duePaymentCount: 0 } })
    const { wrapper } = await mountAt('/installments?cardId=5&status=Active&startDate=2026-09-01&endDate=2026-09-30')

    expect(list).toHaveBeenCalledTimes(1)
    expect(list.mock.calls[0][0]).toEqual({ page: 1, pageSize: 15, cardId: 5, status: 'Active', dateStart: '2026-09-01', dateEnd: '2026-09-30' })
    expect((wrapper.get('select:not(#installment-preset)').element as HTMLSelectElement).value).toBe('5')
    wrapper.unmount()
  })

  it('maps snapshot URL dates to the list and trend queries once each, allowing up to five years', async () => {
    const list = vi.spyOn(api.snapshots, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15 })
    const trend = vi.spyOn(api.snapshots, 'trend').mockResolvedValue([])
    const { wrapper } = await mountAt('/snapshots?startDate=2022-01-01&endDate=2026-12-01')

    expect(list).toHaveBeenCalledTimes(1)
    expect(list.mock.calls[0][0]).toMatchObject({ dateStart: '2022-01-01', dateEnd: '2026-12-01' })
    expect(trend).toHaveBeenCalledTimes(1)
    expect(trend.mock.calls[0][0]).toEqual({ dateStart: '2022-01-01', dateEnd: '2026-12-01' })
    wrapper.unmount()
  })

  it('ignores an invalid URL range and uses the page default instead of sending it', async () => {
    mockReferenceData()
    const list = vi.spyOn(api.withdrawals, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15, summary: { count: 0, totalAmount: 0, averageAmount: 0, maxAmount: 0, baseCurrency: 'TWD', exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true, totalAmountInBaseCurrency: 0 } })
    const { wrapper, router } = await mountAt('/withdrawals?startDate=2024-01-01&endDate=2026-10-31')

    expect(list).toHaveBeenCalledTimes(1)
    expect(list.mock.calls[0][0].startDate).not.toBe('2024-01-01')
    expect(router.currentRoute.value.query.startDate).toBe(list.mock.calls[0][0].startDate)
    wrapper.unmount()
  })
})

describe('default period preference in the query priority', () => {
  afterEach(() => {
    useWorkspacePreferences().reset()
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  const emptyWithdrawals = { items: [], total: 0, page: 1, pageSize: 15, summary: { count: 0, totalAmount: 0, averageAmount: 0, maxAmount: 0, baseCurrency: 'TWD' as const, exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true, totalAmountInBaseCurrency: 0 } }

  it('applies the preferred period only after an explicit URL and the recent conditions', async () => {
    mockReferenceData()
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei' }).format(new Date())
    const last30 = getPresetRange('last30Days', today)
    useWorkspacePreferences().update({ defaultPeriod: 'last30Days' })
    const list = vi.spyOn(api.withdrawals, 'list').mockResolvedValue(emptyWithdrawals)

    const preferred = await mountAt('/withdrawals')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ startDate: last30.start, endDate: last30.end })
    preferred.wrapper.unmount()

    const explicit = await mountAt('/withdrawals?startDate=2026-10-01&endDate=2026-10-31')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ startDate: '2026-10-01', endDate: '2026-10-31' })
    explicit.wrapper.unmount()

    const recent = await mountAt('/withdrawals')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ startDate: '2026-10-01', endDate: '2026-10-31' })
    recent.wrapper.unmount()
  })
})
