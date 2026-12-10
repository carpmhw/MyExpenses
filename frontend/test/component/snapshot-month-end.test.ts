import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../../src/api'
import SnapshotsPage from '../../src/pages/snapshots/index.vue'
import SnapshotDetailModal from '../../src/components/snapshots/SnapshotDetailModal.vue'
import type { SnapshotBatch } from '../../src/types'
import { mountWithAppProviders } from '../support/render'

vi.mock('vue-chartjs', () => ({ Line: { template: '<div />' } }))

/** 讓出一個 macrotask，使 mock 回應與後續的畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

// Modal 以 portal 掛到 body，改用就地渲染的替身以便查詢內容。
const stubs = { Modal: { props: ['open'], template: '<div v-if="open" role="dialog"><slot /></div>' } }

const snapshot: SnapshotBatch = {
  id: 1,
  name: '十一月快照',
  snapshotDate: '2026-11-30T15:30:00Z',
  notes: null,
  totalAssets: 1000,
  totalLiabilities: 0,
  totalNetWorth: 1000,
  netWorthBasis: 'AssetsMinusLiabilities',
  totalBankBalance: 1000,
  totalStockValue: 0,
  totalStockCost: 0,
  bankDetails: [],
  stockDetails: [],
  exchangeRateUpdatedAt: null,
  exchangeRateIsStale: false,
  isMonthEnd: false,
}

/** 掛載快照頁並開啟自動排程設定。 */
async function openSchedule(timeOfDay: string, frequency: 'Daily' | 'Weekly' | 'Monthly' = 'Daily') {
  vi.spyOn(api.snapshots, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15 })
  vi.spyOn(api.snapshots, 'trend').mockResolvedValue([])
  vi.spyOn(api.snapshots, 'getSchedule').mockResolvedValue({ id: 1, isEnabled: true, frequency, dayOfWeek: 1, dayOfMonth: 1, timeOfDay, lastRunAt: null })
  const wrapper = mountWithAppProviders(SnapshotsPage, { global: { stubs } })
  await wrapper.get('button[title="自動排程設定"]').trigger('click')
  await flush()
  return wrapper
}

describe('snapshot schedule month-end conflict hint', () => {
  afterEach(() => { vi.restoreAllMocks() })

  it.each([
    ['23:44', false],
    ['23:45', true],
    ['23:59', true],
    ['00:00', false],
  ])('at %s shows the hint: %s', async (time, shown) => {
    const wrapper = await openSchedule(time)

    expect(wrapper.find('[data-testid="month-end-conflict-hint"]').exists()).toBe(shown)
  })

  it.each(['Daily', 'Weekly', 'Monthly'] as const)('shows the hint for %s without blocking save', async frequency => {
    const save = vi.spyOn(api.snapshots, 'updateSchedule').mockImplementation(async input => input)
    const wrapper = await openSchedule('23:00', frequency)

    await wrapper.get('input[type="time"]').setValue('23:50')
    const hint = wrapper.get('[data-testid="month-end-conflict-hint"]').text()
    expect(hint).toContain('每月最後一天 23:50')
    expect(hint).toContain('兩張快照')
    expect(hint).toContain('23:00–23:44')

    await wrapper.get('form').trigger('submit')
    await flush()
    expect(save).toHaveBeenCalledWith(expect.objectContaining({ timeOfDay: '23:50' }), expect.anything())
  })
})

describe('month-end snapshot mark', () => {
  afterEach(() => { vi.restoreAllMocks() })

  it('marks only month-end rows in the list', async () => {
    vi.spyOn(api.snapshots, 'list').mockResolvedValue({
      items: [{ ...snapshot, isMonthEnd: true }, { ...snapshot, id: 2, name: '一般快照' }],
      total: 2, page: 1, pageSize: 15,
    })
    vi.spyOn(api.snapshots, 'trend').mockResolvedValue([])
    const wrapper = mountWithAppProviders(SnapshotsPage)
    await flush()

    const rows = wrapper.findAll('tbody tr').filter(row => row.text().includes('快照'))
    const monthEnd = rows[0].get('[data-testid="month-end-badge"]')
    expect(monthEnd.text()).toBe('月結')
    expect(monthEnd.find('svg').exists()).toBe(true)
    expect(rows[1].find('[data-testid="month-end-badge"]').exists()).toBe(false)
  })

  it.each([true, false])('detail shows the mark only for month-end snapshots (%s)', isMonthEnd => {
    const wrapper = mountWithAppProviders(SnapshotDetailModal, {
      props: { open: true, snapshot: { ...snapshot, isMonthEnd } },
      global: { stubs: { Modal: { template: '<div><slot /></div>' } } },
    })

    expect(wrapper.find('[data-testid="month-end-badge"]').exists()).toBe(isMonthEnd)
  })
})
