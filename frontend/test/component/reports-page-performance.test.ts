import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import ReportsPage from '../../src/pages/reports/index.vue'
import { api } from '../../src/api'
import { mountWithAppProviders } from '../support/render'

async function flushPromises(): Promise<void> {
  await Promise.resolve()
  await Promise.resolve()
  await Promise.resolve()
}

describe('ReportsPage investment performance tab', () => {
  afterEach(() => vi.restoreAllMocks())

  // 驗證投資績效 tab 維持局部水平捲動，且元件只在 tab 被選取後查詢。
  it('lazy-loads the component-owned performance query', async () => {
    vi.spyOn(api.reports, 'incomeExpenseTrend').mockResolvedValue([])
    const performance = vi.spyOn(api.reports, 'stockPerformance').mockResolvedValue({
      dateStart: '2026-01-01',
      dateEnd: '2026-08-25',
      trackingStartDate: null,
      hasSyntheticOpeningBalances: false,
      terminalValuationSource: 'CurrentGrossMarketValue',
      ledgerCoverage: { value: null, unavailableReason: 'NoHoldings' },
      summary: { currentGrossMarketValue: 0, remainingCostBasis: 0, realizedGainLoss: 0, unrealizedGainLoss: 0, netDividendIncome: 0, totalGainLoss: 0 },
      twr: { value: null, unavailableReason: 'NoHoldings' },
      xirr: { value: null, unavailableReason: 'NoHoldings' },
      xirrOpeningValue: 0,
      xirrOpeningValuationSource: 'None',
      monthlyPoints: [],
      instrumentBreakdown: [],
      dataQuality: { activeInstrumentCount: 0, ledgerManagedInstrumentCount: 0, priceObservationCount: 0, priceCoverage: 0, trackingStartReason: 'NoHoldings', hasIncompleteLedgerCoverage: false },
    })

    const wrapper = mountWithAppProviders(ReportsPage)
    await flushPromises()
    expect(performance).not.toHaveBeenCalled()
    expect(wrapper.get('[data-testid="report-tabs"]').attributes('class')).toContain('overflow-x-auto')

    await wrapper.get('[data-testid="report-tab-stockPerformance"]').trigger('click')
    await flushPromises()
    expect(performance).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('投資績效')
  })
})

/** 讓路由、mock 回應與畫面更新完成後再斷言。 */
async function settle(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 以 /reports 網址掛載報表頁，圖表以空元件替代。 */
async function mountReportsAt(url: string) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/reports', component: ReportsPage }, { path: '/transactions', component: { template: '<p />' } }] })
  await router.push(url)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    global: {
      plugins: [router],
      provide: { toast: { success: vi.fn(), error: vi.fn() }, darkMode: { isDark: ref(false), toggle: vi.fn() } },
      stubs: { Bar: { template: '<div />' }, Line: { template: '<div />' }, Doughnut: { template: '<div />' } },
    },
  })
  await settle()
  return { wrapper, router }
}

describe('ReportsPage grouped tabs and URL state', () => {
  afterEach(() => vi.restoreAllMocks())

  it('groups the eight reports under income/expense, investment, assets and credit card', async () => {
    vi.spyOn(api.reports, 'incomeExpenseTrend').mockResolvedValue([])
    const { wrapper } = await mountReportsAt('/reports')
    const tabs = wrapper.get('[data-testid="report-tabs"]')
    expect(tabs.findAll('[aria-hidden="true"]').map(label => label.text())).toEqual(['收支', '投資', '資產', '信用卡'])
    expect(tabs.findAll('[role="tab"]').map(tab => tab.text())).toEqual(['收支趨勢', '類別分布', '股票總覽', '投資績效', '持股結構', '市場風險', '資產負債', '信用卡應繳預測'])
    wrapper.unmount()
  })

  it('opens a valid tab from the URL and loads only that report without touching its own stock period', async () => {
    const trend = vi.spyOn(api.reports, 'incomeExpenseTrend').mockResolvedValue([])
    const marketRisk = vi.spyOn(api.reports, 'stockMarketRisk').mockResolvedValue(new Promise(() => undefined) as never)
    const { wrapper, router } = await mountReportsAt('/reports?tab=marketRisk&startDate=2026-01-01&endDate=2026-06-30')

    expect(wrapper.get('[data-testid="report-tab-marketRisk"]').attributes('aria-selected')).toBe('true')
    expect(trend).not.toHaveBeenCalled()
    expect(marketRisk).toHaveBeenCalledWith({ periodMonths: 12 }, expect.anything())

    await wrapper.get('[data-testid="report-tab-trend"]').trigger('click')
    await settle()
    expect(trend).toHaveBeenCalledTimes(1)
    expect(trend).toHaveBeenCalledWith({ dateStart: '2026-01-01', dateEnd: '2026-06-30' }, expect.anything())
    expect(router.currentRoute.value.query).toEqual({ startDate: '2026-01-01', endDate: '2026-06-30' })
    wrapper.unmount()
  })

  it('falls back to the income trend for an unknown tab', async () => {
    vi.spyOn(api.reports, 'incomeExpenseTrend').mockResolvedValue([])
    const { wrapper, router } = await mountReportsAt('/reports?tab=unknown')
    expect(wrapper.get('[data-testid="report-tab-trend"]').attributes('aria-selected')).toBe('true')
    expect(router.currentRoute.value.query.tab).toBeUndefined()
    wrapper.unmount()
  })
})

describe('ReportsPage category drill-down', () => {
  afterEach(() => vi.restoreAllMocks())

  const distribution = [
    { categoryId: 1, categoryName: '餐飲', color: '#4F759D', icon: '', total: 1200, percentage: 60 },
    { categoryId: 3, categoryName: '交通', color: '#8D6A88', icon: '', total: 800, percentage: 40 },
  ]

  it('selects a category from the list and opens only matching ordinary expenses on page one', async () => {
    vi.spyOn(api.reports, 'categoryDistribution').mockResolvedValue(distribution)
    const { wrapper, router } = await mountReportsAt('/reports?tab=category&startDate=2026-03-01&endDate=2026-03-31')
    expect(wrapper.text()).not.toContain('查看相關交易')

    const food = wrapper.findAll('button').find(button => button.text().includes('餐飲'))!
    await food.trigger('click')
    await settle()
    expect(food.attributes('aria-pressed')).toBe('true')
    expect(router.currentRoute.value.query).toMatchObject({ tab: 'category', categoryId: '1' })

    await wrapper.findAll('button').find(button => button.text() === '查看相關交易')!.trigger('click')
    await settle()
    expect(router.currentRoute.value.path).toBe('/transactions')
    expect(router.currentRoute.value.query).toEqual({ type: 'Expense', categoryId: '1', startDate: '2026-03-01', endDate: '2026-03-31' })
    wrapper.unmount()
  })

  it('restores a selected category from the URL and hides the link for a category no longer in the data', async () => {
    vi.spyOn(api.reports, 'categoryDistribution').mockResolvedValue(distribution)
    const restored = await mountReportsAt('/reports?tab=category&categoryId=3')
    expect(restored.wrapper.text()).toContain('選取類別：交通')
    expect(restored.wrapper.text()).toContain('查看相關交易')
    restored.wrapper.unmount()

    const stale = await mountReportsAt('/reports?tab=category&categoryId=99')
    expect(stale.wrapper.text()).not.toContain('選取類別')
    expect(stale.wrapper.text()).not.toContain('查看相關交易')
    stale.wrapper.unmount()
  })
})
