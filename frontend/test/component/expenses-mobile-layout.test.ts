import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import type { Transaction, TransactionListSummary } from '../../src/types'
import { createTestRouter } from '../support/render'

const category = { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '#4F759D', sortOrder: 1 }
const cash = { id: 11, name: '現金', icon: '', sortOrder: 1, color: '#4F759D' }
const summary: TransactionListSummary = {
  totalAmount: 123456789.5,
  totalIncome: 98765432.25,
  totalExpense: 24691357.25,
  count: 40,
  dailyAverage: 1234.5,
  maxAmount: 9876543.21,
}

/** 讓 mock 回應與後續畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

/** 設定視窗寬度並觸發 resize，模擬實際斷點切換。 */
async function setViewportWidth(width: number): Promise<void> {
  Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: width })
  window.dispatchEvent(new Event('resize'))
  await nextTick()
}

/** 建立指定日期與編號的交易資料。 */
function transaction(id: number, date: string, description: string, notes: string | null = null): Transaction {
  return {
    id,
    type: 'Expense',
    amount: 80 + id,
    date,
    description,
    notes,
    categoryId: category.id,
    paymentMethodId: cash.id,
    createdAt: `${date}T00:00:00Z`,
    category,
    paymentMethod: cash,
  }
}

const firstPage = [
  transaction(1, '2026-11-28', '早餐 01', '與同事分攤'),
  transaction(2, '2026-11-28', '午餐 02'),
  transaction(3, '2026-11-27', '晚餐 03'),
]
const secondPage = [
  transaction(4, '2026-11-27', '宵夜 04'),
  transaction(5, '2026-11-26', '咖啡 05'),
]

/** 依頁碼回傳跨頁交易，並保留完整查詢 summary。 */
function mockTransactions() {
  return vi.spyOn(api.transactions, 'list').mockImplementation(async params => ({
    items: params?.page === 2 ? secondPage : firstPage,
    total: 40,
    page: params?.page ?? 1,
    pageSize: 15,
    summary,
  }))
}

/** 掛載交易頁並提供分類、支付方式與 toast 依賴。 */
async function mountExpenses() {
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [category], total: 1, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [cash], total: 1, page: 1, pageSize: 999 })
  const router = createTestRouter()
  await router.push('/')
  await router.isReady()
  const wrapper = mount(ExpensesPage, {
    attachTo: document.body,
    global: { plugins: [router], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flush()
  await flush()
  return wrapper
}

describe('expenses mobile layout', () => {
  afterEach(async () => {
    await setViewportWidth(1024)
  })

  it('shows the full query summary in two columns with search always visible and filters collapsed', async () => {
    mockTransactions()
    await setViewportWidth(390)
    const wrapper = await mountExpenses()

    const summaryList = wrapper.get('[data-testid="transaction-summary"]')
    expect(summaryList.classes()).toContain('grid-cols-2')
    expect(summaryList.text()).toContain('NT$ 123,456,789.5')
    expect(summaryList.text()).toContain('NT$ 98,765,432.25')
    expect(summaryList.text()).toContain('NT$ 24,691,357.25')
    expect(summaryList.text()).toContain('40 筆')

    expect(wrapper.get('#transaction-search').isVisible()).toBe(true)
    const toggle = wrapper.get('button[aria-controls="transaction-filters"]')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper.get('#transaction-filters').isVisible()).toBe(false)
    wrapper.unmount()
  })

  it('keeps collapsed filter conditions, page and summary when switching to desktop', async () => {
    const list = mockTransactions()
    await setViewportWidth(390)
    const wrapper = await mountExpenses()

    await wrapper.get('button[aria-controls="transaction-filters"]').trigger('click')
    expect(wrapper.get('#transaction-filters').isVisible()).toBe(true)
    await wrapper.get('#transaction-start-date').setValue('2026-11-01')
    await wrapper.get('#transaction-end-date').setValue('2026-11-30')
    await wrapper.get('#transaction-category').setValue('1')
    await flush()
    await wrapper.get('button[aria-controls="transaction-filters"]').trigger('click')

    const toggle = wrapper.get('button[aria-controls="transaction-filters"]')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(toggle.text()).toContain('2026-11-01 ~ 2026-11-30')
    expect(toggle.text()).toContain('餐飲')

    await wrapper.findAll('button').find(button => button.text() === '下一頁')!.trigger('click')
    await flush()
    expect(list).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 2, categoryId: 1, startDate: '2026-11-01', endDate: '2026-11-30' }),
      expect.anything(),
    )
    expect(wrapper.text()).toContain('2 / 3')

    await setViewportWidth(1280)
    await flush()
    expect(wrapper.find('button[aria-controls="transaction-filters"]').exists()).toBe(false)
    expect(wrapper.get('#transaction-filters').isVisible()).toBe(true)
    expect((wrapper.get('#transaction-start-date').element as HTMLInputElement).value).toBe('2026-11-01')
    expect((wrapper.get('#transaction-category').element as HTMLSelectElement).value).toBe('1')
    expect(wrapper.get('caption').text()).toBe('交易明細')
    expect(wrapper.text()).toContain('2 / 3')
    expect(wrapper.get('[data-testid="transaction-summary"]').text()).toContain('NT$ 123,456,789.5')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ page: 2, categoryId: 1 })
    wrapper.unmount()
  })

  it('groups the current page by business date in server order and repeats a date continued on the next page', async () => {
    mockTransactions()
    await setViewportWidth(390)
    const wrapper = await mountExpenses()

    expect(wrapper.find('table').exists()).toBe(false)
    expect(wrapper.findAll('h2').map(heading => heading.text())).toEqual(['2026-11-28', '2026-11-27'])
    const firstDay = wrapper.findAll('ul')[0]
    expect(firstDay.findAll('li').map(item => item.text().split('NT$')[0].trim())).toEqual(['早餐 01', '午餐 02'])
    expect(firstDay.text()).not.toContain('小計')
    expect(firstDay.get('button[aria-label="編輯 2026-11-28 早餐 01"]').exists()).toBe(true)
    expect(firstDay.text()).toContain('與同事分攤')

    await wrapper.findAll('button').find(button => button.text() === '下一頁')!.trigger('click')
    await flush()
    expect(wrapper.findAll('h2').map(heading => heading.text())).toEqual(['2026-11-27', '2026-11-26'])
    wrapper.unmount()
  })

  it('opens edit and delete confirmation from a mobile row', async () => {
    mockTransactions()
    await setViewportWidth(390)
    const wrapper = await mountExpenses()

    await wrapper.get('button[aria-label="編輯 2026-11-28 早餐 01"]').trigger('click')
    await flush()
    expect(document.body.textContent).toContain('編輯交易')
    expect((document.body.querySelector('[role="dialog"]') as HTMLElement).textContent).toContain('將更新 2026-11-28 的 NT$ 81 交易')
    ;(document.body.querySelector('button[aria-label="關閉"]') as HTMLButtonElement).click()
    await flush()

    await wrapper.get('button[aria-label="刪除 2026-11-28 早餐 01"]').trigger('click')
    await flush()
    expect(document.body.querySelector('[role="alertdialog"], [role="dialog"]')?.textContent).toContain('確定要刪除此交易記錄嗎')
    wrapper.unmount()
  })

  it('keeps tablet primary columns and expands secondary fields per row', async () => {
    mockTransactions()
    await setViewportWidth(800)
    const wrapper = await mountExpenses()

    expect(wrapper.get('caption').text()).toBe('交易明細')
    expect(wrapper.findAll('th').map(th => th.text())).toEqual(['日期', '類別', '類型', '項目', '金額', '操作'])
    const expand = wrapper.get('button[aria-controls="transaction-detail-1"]')
    expect(expand.attributes('aria-expanded')).toBe('false')
    expect(wrapper.find('#transaction-detail-1').exists()).toBe(false)

    await expand.trigger('click')
    expect(expand.attributes('aria-expanded')).toBe('true')
    expect(wrapper.get('#transaction-detail-1').text()).toContain('現金')
    expect(wrapper.get('#transaction-detail-1').text()).toContain('與同事分攤')

    await setViewportWidth(1280)
    expect(wrapper.findAll('th').map(th => th.text())).toEqual(['序號', '日期', '類別', '類型', '項目', '金額', '支付方式', '備註', '操作'])
    expect(wrapper.find('#transaction-detail-1').exists()).toBe(false)
    wrapper.unmount()
  })
})
