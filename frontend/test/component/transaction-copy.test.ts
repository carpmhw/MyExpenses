import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import type { Transaction } from '../../src/types'
import { createTestRouter } from '../support/render'

const food = { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }
const salary = { id: 2, name: '薪資', type: 'Income' as const, icon: '', color: '', sortOrder: 2 }
const cash = { id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 2, color: '' }
const creditCard = { id: 10, name: '信用卡', systemCode: 'credit-card', icon: '', sortOrder: 1, color: '' }
const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei' }).format(new Date())

/** 建立交易資料，預設為以現金支付的餐飲支出。 */
function transaction(overrides: Partial<Transaction>): Transaction {
  return {
    id: 1,
    type: 'Expense',
    amount: 81,
    date: '2026-11-28',
    description: '早餐 01',
    notes: '與同事分攤',
    categoryId: food.id,
    paymentMethodId: cash.id,
    createdAt: '2026-11-28T00:00:00Z',
    category: food,
    paymentMethod: cash,
    ...overrides,
  }
}

const items = [
  transaction({}),
  transaction({ id: 2, description: '舊卡消費', notes: null, categoryId: 99, category: { ...food, id: 99, name: '已刪除類別' }, paymentMethodId: creditCard.id, paymentMethod: creditCard }),
  transaction({ id: 3, type: 'Income', amount: 50000, description: '十一月薪資', notes: null, categoryId: salary.id, category: salary, paymentMethodId: null, paymentMethod: null }),
]

/** 讓 mock 回應與後續畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0))
  await nextTick()
}

/** 設定視窗寬度並觸發 resize，切換手機清單或桌面表格。 */
async function setViewportWidth(width: number): Promise<void> {
  Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: width })
  window.dispatchEvent(new Event('resize'))
  await nextTick()
}

/** 以指定寬度掛載交易頁並提供參考資料。 */
async function mountAt(width: number) {
  vi.spyOn(api.transactions, 'list').mockResolvedValue({
    items, total: 3, page: 1, pageSize: 15,
    summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 3, dailyAverage: 0, maxAmount: 0 },
  })
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [food, salary], total: 2, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [creditCard, cash], total: 2, page: 1, pageSize: 999 })
  await setViewportWidth(width)
  const wrapper = mount(ExpensesPage, {
    attachTo: document.body,
    global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flush()
  await flush()
  return wrapper
}

/** 取得目前開啟的對話框。 */
function dialog(): HTMLElement {
  return document.body.querySelector('[role="dialog"]') as HTMLElement
}

/** 讀取對話框內指定欄位的值。 */
function valueOf(id: string): string {
  return dialog().querySelector<HTMLInputElement | HTMLSelectElement>(`#${id}`)!.value
}

describe('copy an ordinary transaction', () => {
  afterEach(async () => {
    await setViewportWidth(1024)
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('opens a new amount-first draft dated today from a mobile row and only calls create', async () => {
    const create = vi.spyOn(api.transactions, 'create').mockResolvedValue({} as never)
    const update = vi.spyOn(api.transactions, 'update')
    const wrapper = await mountAt(390)

    await wrapper.get('button[aria-label="複製 2026-11-28 早餐 01"]').trigger('click')
    await flush()

    expect(dialog().querySelector('h2')?.textContent).toBe('新增交易')
    expect(document.activeElement?.id).toBe('transaction-amount')
    expect(valueOf('transaction-amount')).toBe('81')
    expect(valueOf('transaction-description')).toBe('早餐 01')
    expect(valueOf('transaction-date')).toBe(today)
    expect(valueOf('transaction-category')).toBe('1')
    expect(valueOf('transaction-payment-method')).toBe('11')
    expect(valueOf('transaction-notes')).toBe('與同事分攤')

    dialog().querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flush()
    expect(update).not.toHaveBeenCalled()
    expect(create).toHaveBeenCalledTimes(1)
    expect(create.mock.calls[0][0]).toEqual({
      type: 'Expense', amount: 81, date: today, categoryId: 1, description: '早餐 01', notes: '與同事分攤', paymentMethodId: 11,
    })
    wrapper.unmount()
  })

  it('asks to reselect a missing category and a credit-card payment from the desktop table', async () => {
    const create = vi.spyOn(api.transactions, 'create').mockResolvedValue({} as never)
    const wrapper = await mountAt(1280)

    await wrapper.get('table button[aria-label="複製 2026-11-28 舊卡消費"]').trigger('click')
    await flush()

    expect(valueOf('transaction-category')).toBe('')
    expect(valueOf('transaction-payment-method')).toBe('')
    expect(dialog().textContent).toContain('原類別已無法使用，請重新選擇。')
    expect(dialog().textContent).toContain('原支付方式不適用一般交易，請重新選擇。')
    expect(dialog().querySelector('button[aria-controls="transaction-notes-panel"]')?.getAttribute('aria-expanded')).toBe('false')

    dialog().querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flush()
    expect(create).not.toHaveBeenCalled()
    expect(dialog().textContent).toContain('請選擇相符的類別')
    wrapper.unmount()
  })

  it('keeps the income type when copying income', async () => {
    const wrapper = await mountAt(1280)
    await wrapper.get('button[aria-label="複製 2026-11-28 十一月薪資"]').trigger('click')
    await flush()

    expect(dialog().querySelector<HTMLInputElement>('#transaction-type-income')!.checked).toBe(true)
    expect(valueOf('transaction-category')).toBe('2')
    expect(dialog().querySelector('button[type="submit"]')?.textContent?.trim()).toBe('建立收入')
    wrapper.unmount()
  })
})
