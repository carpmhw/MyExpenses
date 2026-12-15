import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import { createTestRouter } from '../support/render'
import { deferred } from '../support/deferred'

async function flushPromises(): Promise<void> {
  await Promise.resolve()
  await Promise.resolve()
  await Promise.resolve()
}

const transactionResponse = {
  items: [],
  total: 0,
  page: 1,
  pageSize: 15,
  summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 0, dailyAverage: 0, maxAmount: 0 },
}

const installment = {
  id: 7,
  transactionId: null,
  cardId: 3,
  totalAmount: 300,
  periods: 3,
  perPeriod: 100,
  remainingPeriods: 3,
  status: 'Active' as const,
  purchaseDate: '2026-08-01',
  createdAt: '2026-08-01T00:00:00Z',
  description: '測試分期',
  transaction: null,
  card: { id: 3, bankName: '測試銀行', lastFourDigits: '1234', cardNetwork: null, statementDay: 15, dueDay: 23, creditLimit: 10000, notes: null, createdAt: '', updatedAt: '' },
  payments: [{ id: 71, installmentId: 7, period: 1, amount: 100, paidDate: null, dueDate: '2026-08-23', isPaid: false }],
}

describe('financial page query identities', () => {
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('debounces transaction search into one resulting query transition', async () => {
    vi.useFakeTimers()
    const list = vi.spyOn(api.transactions, 'list').mockResolvedValue(transactionResponse)
    vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
    vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
    const wrapper = mount(ExpensesPage, { global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } } })
    await vi.runAllTimersAsync()
    await flushPromises()
    expect(list).toHaveBeenCalledTimes(1)

    await wrapper.get('input[placeholder="搜尋項目或備註..."]').setValue('午餐')
    vi.advanceTimersByTime(299)
    await flushPromises()
    expect(list).toHaveBeenCalledTimes(1)
    vi.advanceTimersByTime(1)
    await vi.runAllTimersAsync()
    await flushPromises()

    expect(list).toHaveBeenCalledTimes(2)
    expect(list.mock.calls[1][0]).toMatchObject({ search: '午餐', page: 1 })
  })

  it('loads installment schedule by selected resource identity', async () => {
    vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [installment], total: 1, page: 1, pageSize: 15, summary: { totalCount: 1, activeCount: 1, dueAmount: 100, duePaymentCount: 1 } })
    const get = vi.spyOn(api.installments, 'get').mockResolvedValue(installment)
    vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0, recentThrough: '2027-01-31', recentAmount: 0 })
    vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [installment.card], total: 1, page: 1, pageSize: 999 })
    const wrapper = mount(InstallmentsPage, { global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } } })
    await flushPromises()

    await wrapper.get('button[title="檢視時程"]').trigger('click')
    await flushPromises()

    expect(get).toHaveBeenCalledWith(7, expect.objectContaining({ signal: expect.any(AbortSignal) }))
    expect(wrapper.text()).toContain('測試分期')
  })

  it('clears transaction rows immediately when the date query identity changes', async () => {
    const nextRequest = deferred<typeof transactionResponse>()
    const oldTransaction = {
      id: 9,
      type: 'Expense' as const,
      amount: 20,
      date: '2026-08-01',
      description: '舊期間資料',
      notes: null,
      categoryId: 1,
      paymentMethodId: null,
      createdAt: '2026-08-01T00:00:00Z',
      category: { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 },
      paymentMethod: null,
    }
    vi.spyOn(api.transactions, 'list')
      .mockResolvedValueOnce({ ...transactionResponse, items: [oldTransaction] })
      .mockReturnValueOnce(nextRequest.promise)
    vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
    vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
    const wrapper = mount(ExpensesPage, { global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } } })
    await flushPromises()
    expect(wrapper.text()).toContain('舊期間資料')

    await wrapper.findAll('input[type="date"]')[0].setValue('2026-01-01')
    await flushPromises()
    expect(wrapper.text()).not.toContain('舊期間資料')

    nextRequest.resolve(transactionResponse)
    await flushPromises()
  })
})

/** 設定視窗寬度並觸發 resize，讓交易頁在手機清單與桌面表格之間切換。 */
async function setViewportWidth(width: number): Promise<void> {
  Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: width })
  window.dispatchEvent(new Event('resize'))
  await nextTick()
}

/** 掛載交易頁並提供空的參考資料，聚焦於列表查詢狀態。 */
async function mountTransactionsAt(width: number) {
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
  await setViewportWidth(width)
  const wrapper = mount(ExpensesPage, {
    attachTo: document.body,
    global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flushPromises()
  return wrapper
}

const listedTransaction = {
  id: 9,
  type: 'Expense' as const,
  amount: 20,
  date: '2026-08-01',
  description: '保留的交易',
  notes: null,
  categoryId: 1,
  paymentMethodId: null,
  createdAt: '2026-08-01T00:00:00Z',
  category: { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 },
  paymentMethod: null,
}

describe('transaction query states across breakpoints', () => {
  afterEach(async () => {
    await setViewportWidth(1024)
    vi.restoreAllMocks()
  })

  it('shows loading and empty states in both mobile list and desktop table', async () => {
    const request = deferred<typeof transactionResponse>()
    vi.spyOn(api.transactions, 'list').mockReturnValue(request.promise)
    const wrapper = await mountTransactionsAt(390)

    expect(wrapper.text()).toContain('載入中...')
    expect(wrapper.text()).not.toContain('NT$ 0')
    await setViewportWidth(1280)
    expect(wrapper.find('table').text()).toContain('載入中...')

    request.resolve(transactionResponse)
    await flushPromises()
    expect(wrapper.find('table').text()).toContain('尚無交易資料')
    await setViewportWidth(390)
    expect(wrapper.find('table').exists()).toBe(false)
    expect(wrapper.text()).toContain('尚無交易資料')
    wrapper.unmount()
  })

  it('shows the first failure with retry instead of zero totals or an empty list at every width', async () => {
    const list = vi.spyOn(api.transactions, 'list')
      .mockRejectedValueOnce(new Error('network down'))
      .mockResolvedValueOnce({ ...transactionResponse, items: [listedTransaction], total: 1 })
    const wrapper = await mountTransactionsAt(390)

    expect(wrapper.get('[role="alert"]').text()).toContain('交易資料載入失敗，請重試。')
    expect(wrapper.text()).not.toContain('尚無交易資料')
    expect(wrapper.get('[data-testid="transaction-summary"]').text()).not.toContain('NT$ 0')
    expect(wrapper.get('[data-testid="transaction-summary"]').text()).toContain('—')

    await setViewportWidth(1280)
    expect(wrapper.get('table [role="alert"]').text()).toContain('交易資料載入失敗，請重試。')
    expect(wrapper.text()).not.toContain('尚無交易資料')

    await setViewportWidth(390)
    await wrapper.findAll('button').find(button => button.text() === '重試')!.trigger('click')
    await flushPromises()
    expect(list).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).toContain('保留的交易')
    wrapper.unmount()
  })

  it('keeps previous rows marked stale with retry after a same-query refresh fails at every width', async () => {
    vi.spyOn(api.transactions, 'list')
      .mockResolvedValueOnce({ ...transactionResponse, items: [listedTransaction], total: 1 })
      .mockRejectedValueOnce(new Error('refresh failed'))
    const remove = vi.spyOn(api.transactions, 'delete').mockResolvedValue(undefined)
    const wrapper = await mountTransactionsAt(390)

    await wrapper.get('button[aria-label="刪除 2026-08-01 保留的交易"]').trigger('click')
    await flushPromises()
    const confirm = [...document.body.querySelectorAll('button')].find(button => button.textContent?.trim() === '確認刪除')
    expect(confirm).toBeDefined()
    confirm!.click()
    await new Promise(resolve => setTimeout(resolve, 0))
    await flushPromises()
    expect(remove).toHaveBeenCalledWith(9)

    expect(wrapper.text()).toContain('保留的交易')
    expect(wrapper.text()).toContain('資料可能已過期')
    expect(wrapper.findAll('button').some(button => button.text() === '重試')).toBe(true)

    await setViewportWidth(1280)
    expect(wrapper.get('table').text()).toContain('保留的交易')
    expect(wrapper.get('[role="alert"]').text()).toContain('資料可能已過期')
    expect(wrapper.findAll('button').some(button => button.text() === '重試')).toBe(true)
    wrapper.unmount()
  })
})
