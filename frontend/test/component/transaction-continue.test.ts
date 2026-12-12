import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { ApiError, api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import { createTestRouter } from '../support/render'
import { deferred } from '../support/deferred'

const food = { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }
const transport = { id: 3, name: '交通', type: 'Expense' as const, icon: '', color: '', sortOrder: 3 }
const salary = { id: 2, name: '薪資', type: 'Income' as const, icon: '', color: '', sortOrder: 2 }
const cash = { id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 2, color: '' }
const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei' }).format(new Date())
const emptyList = {
  items: [], total: 0, page: 1, pageSize: 15,
  summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 0, dailyAverage: 0, maxAmount: 0 },
}

/** 讓 mock 回應與後續畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0))
  await nextTick()
}

/** 掛載交易頁並開啟一般新增表單。 */
async function openNewForm() {
  const list = vi.spyOn(api.transactions, 'list').mockResolvedValue(emptyList)
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [food, transport, salary], total: 3, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [cash], total: 1, page: 1, pageSize: 999 })
  const wrapper = mount(ExpensesPage, {
    attachTo: document.body,
    global: { plugins: [createTestRouter()], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flush()
  await flush()
  await wrapper.findAll('button').find(button => button.text().startsWith('+ '))!.trigger('click')
  await flush()
  return { wrapper, list }
}

/** 取得目前開啟的對話框。 */
function dialog(): HTMLElement {
  return document.body.querySelector('[role="dialog"]') as HTMLElement
}

/** 依可見文字取得對話框內的按鈕。 */
function button(label: string): HTMLButtonElement {
  return [...dialog().querySelectorAll('button')].find(item => item.textContent?.trim() === label) as HTMLButtonElement
}

/** 以 input 事件填入欄位，模擬使用者輸入。 */
function fill(id: string, value: string): void {
  const input = dialog().querySelector<HTMLInputElement | HTMLSelectElement>(`#${id}`)!
  input.value = value
  input.dispatchEvent(new Event(input.tagName === 'SELECT' ? 'change' : 'input'))
}

/** 填入一筆有效支出並選擇非預設類別與備註。 */
async function fillExpense(): Promise<void> {
  fill('transaction-amount', '120')
  fill('transaction-description', '捷運')
  fill('transaction-category', '3')
  fill('transaction-payment-method', '11')
  button('新增備註').click()
  await flush()
  fill('transaction-notes', '通勤')
  await flush()
}

describe('save and continue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('offers save-and-continue only for new ordinary transactions', async () => {
    const { wrapper } = await openNewForm()
    expect(button('儲存並繼續')).toBeDefined()
    button('取消').click()
    await flush()
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    wrapper.unmount()
  })

  it('writes once when both actions are clicked while pending, then opens a clean draft of the same type', async () => {
    const request = deferred<unknown>()
    const create = vi.spyOn(api.transactions, 'create').mockReturnValue(request.promise as never)
    const { wrapper, list } = await openNewForm()
    await fillExpense()

    button('儲存並繼續').click()
    button('建立支出').click()
    button('儲存並繼續').click()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    expect(button('儲存並繼續').disabled).toBe(true)

    request.resolve({})
    await flush()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    expect(list).toHaveBeenCalledTimes(2)
    expect(dialog()).not.toBeNull()
    expect(dialog().textContent).toContain('已儲存「捷運」')
    expect(document.activeElement?.id).toBe('transaction-amount')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-amount')!.value).toBe('')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-description')!.value).toBe('')
    expect(dialog().querySelector('#transaction-notes')).toBeNull()
    expect(dialog().querySelector<HTMLSelectElement>('#transaction-category')!.value).toBe('1')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-date')!.value).toBe(today)
    expect(dialog().querySelector<HTMLInputElement>('#transaction-type-expense')!.checked).toBe(true)
    wrapper.unmount()
  })

  it('keeps the income type for the next draft', async () => {
    vi.spyOn(api.transactions, 'create').mockResolvedValue({} as never)
    const { wrapper } = await openNewForm()
    dialog().querySelector<HTMLInputElement>('#transaction-type-income')!.click()
    await flush()
    fill('transaction-amount', '50000')
    fill('transaction-description', '獎金')
    fill('transaction-category', '2')
    await flush()

    button('儲存並繼續').click()
    await flush()
    await flush()
    expect(dialog().querySelector<HTMLInputElement>('#transaction-type-income')!.checked).toBe(true)
    expect(dialog().querySelector<HTMLSelectElement>('#transaction-category')!.value).toBe('2')
    wrapper.unmount()
  })

  it('keeps the draft and locates errors when validation fails', async () => {
    const create = vi.spyOn(api.transactions, 'create')
    const { wrapper } = await openNewForm()
    fill('transaction-description', '未填金額')
    await flush()

    button('儲存並繼續').click()
    await flush()
    expect(create).not.toHaveBeenCalled()
    expect(dialog().querySelector<HTMLInputElement>('#transaction-description')!.value).toBe('未填金額')
    expect(dialog().textContent).toContain('金額必須大於零')
    wrapper.unmount()
  })

  it('keeps the draft without advancing or resending when the outcome is unknown', async () => {
    const create = vi.spyOn(api.transactions, 'create').mockRejectedValue(new Error('network interrupted'))
    const { wrapper } = await openNewForm()
    await fillExpense()

    button('儲存並繼續').click()
    await flush()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    expect(dialog().textContent).toContain('無法確認交易是否已建立')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-description')!.value).toBe('捷運')
    expect(button('儲存並繼續').disabled).toBe(true)
    expect(dialog().textContent).not.toContain('已儲存「捷運」')
    wrapper.unmount()
  })

  it('keeps the draft on a confirmed rejection so it can be corrected', async () => {
    vi.spyOn(api.transactions, 'create').mockRejectedValue(new ApiError({ status: 422, userMessage: '項目名稱格式不正確' }))
    const { wrapper } = await openNewForm()
    await fillExpense()

    button('儲存並繼續').click()
    await flush()
    await flush()
    expect(dialog().textContent).toContain('項目名稱格式不正確')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-amount')!.value).toBe('120')
    expect(button('儲存並繼續').disabled).toBe(false)
    wrapper.unmount()
  })

  it('states the write succeeded when only the list refresh fails, advancing without resending', async () => {
    const create = vi.spyOn(api.transactions, 'create').mockResolvedValue({} as never)
    const { wrapper, list } = await openNewForm()
    list.mockRejectedValueOnce(new Error('refresh interrupted'))
    await fillExpense()

    button('儲存並繼續').click()
    await flush()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    expect(dialog().textContent).toContain('已儲存「捷運」，但交易列表重新整理失敗')
    expect(dialog().querySelector<HTMLInputElement>('#transaction-description')!.value).toBe('')

    button('取消').click()
    await flush()
    expect(wrapper.text()).toContain('資料可能已過期')
    await wrapper.findAll('button').find(item => item.text() === '重試')!.trigger('click')
    await flush()
    expect(list).toHaveBeenCalledTimes(3)
    expect(create).toHaveBeenCalledTimes(1)
    wrapper.unmount()
  })
})
