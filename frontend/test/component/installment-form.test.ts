import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import { ApiError, api } from '../../src/api'
import type { Category, Installment } from '../../src/types'
import { mountWithAppProviders } from '../support/render'

// 等待信用卡交易頁的查詢與表單更新完成。
async function flushPromises(): Promise<void> {
  await Promise.resolve()
  await Promise.resolve()
  await new Promise(resolve => setTimeout(resolve, 0))
}

const card = {
  id: 3,
  bankName: '測試銀行',
  lastFourDigits: '1234',
  cardNetwork: 'Visa',
  statementDay: 15,
  dueDay: 23,
  creditLimit: 10000,
  notes: null,
  createdAt: '',
  updatedAt: '',
}

const onePeriodInstallment: Installment = {
  id: 7,
  transactionId: null,
  cardId: 3,
  totalAmount: 1200,
  periods: 1,
  perPeriod: 1200,
  remainingPeriods: 1,
  status: 'Active',
  purchaseDate: '2026-08-02',
  createdAt: '2026-08-02T00:00:00Z',
  description: '一次付清測試',
  transaction: null,
  card,
  payments: [{
    id: 71,
    installmentId: 7,
    period: 1,
    amount: 1200,
    paidDate: null,
    dueDate: '2026-08-23',
    isPaid: false,
  }],
}

const categories: Category[] = [
  { id: 7, name: '飲食', type: 'Expense', icon: 'utensils', color: '#f00', sortOrder: 1 },
  { id: 8, name: '交通', type: 'Expense', icon: 'car', color: '#0f0', sortOrder: 2 },
  { id: 9, name: '薪資', type: 'Income', icon: 'wallet', color: '#00f', sortOrder: 3 },
]

/** 使用完整選項陣列，讓交易列表分頁不影響可用分類與卡片。 */
function mockPageData(items: Installment[] = [], cards = [card]): void {
  vi.spyOn(api.categories, 'all').mockResolvedValue(categories)
  vi.spyOn(api.installments, 'list').mockResolvedValue({
    items,
    total: items.length,
    page: 1,
    pageSize: 15,
    summary: {
      totalCount: items.length,
      activeCount: items.filter(item => item.status === 'Active').length,
      dueAmount: items.reduce((sum, item) => sum + item.payments.filter(payment => !payment.isPaid).reduce((paymentSum, payment) => paymentSum + payment.amount, 0), 0),
      duePaymentCount: items.reduce((count, item) => count + item.payments.filter(payment => !payment.isPaid).length, 0),
    },
  })
  vi.spyOn(api.creditCards, 'all').mockResolvedValue(cards)
  vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0, recentThrough: '2027-01-31', recentAmount: 0 })
}

// 開啟信用卡交易新增視窗並回傳其 DOM 節點。
async function openCreateForm(cards = [card]) {
  mockPageData([], cards)
  const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
  await flushPromises()
  const createButton = wrapper.findAll('button').find(button => button.text().includes('新增'))
  expect(createButton).toBeDefined()
  await createButton!.trigger('click')
  await flushPromises()
  const dialog = document.body.querySelector('[role="dialog"]')
  expect(dialog).not.toBeNull()
  return { wrapper, dialog: dialog as HTMLElement }
}

// 設定原生輸入值並觸發元件使用的 input 事件。
function setInput(element: HTMLInputElement, value: string): void {
  element.value = value
  element.dispatchEvent(new Event('input', { bubbles: true }))
}

// 填入一期信用卡交易建立所需的欄位。
function fillOnePeriodForm(dialog: HTMLElement): void {
  setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-description')!, '一次付清測試')
  setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-total-amount')!, '1200')
  setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-periods')!, '1')
  const cardSelect = dialog.querySelector<HTMLSelectElement>('#credit-card-transaction-card')!
  cardSelect.value = '3'
  cardSelect.dispatchEvent(new Event('change', { bubbles: true }))
}

describe('信用卡交易表單', () => {
  afterEach(() => {
    document.body.innerHTML = ''
    vi.restoreAllMocks()
  })

  it('建立一期信用卡交易時送出 standalone installment command', async () => {
    const create = vi.spyOn(api.installments, 'create').mockResolvedValue(onePeriodInstallment)
    const transactionCreate = vi.spyOn(api.transactions, 'create')
    const { wrapper, dialog } = await openCreateForm()
    fillOnePeriodForm(dialog)

    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()

    expect(create).toHaveBeenCalledWith(expect.objectContaining({
      transactionId: null,
      cardId: 3,
      totalAmount: 1200,
      periods: 1,
    }), expect.any(String))
    expect(transactionCreate).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('接受六十期並拒絕超過上限、零期與非整數期數', async () => {
    const create = vi.spyOn(api.installments, 'create').mockResolvedValue(onePeriodInstallment)
    const { wrapper, dialog } = await openCreateForm()
    fillOnePeriodForm(dialog)

    const periods = dialog.querySelector<HTMLInputElement>('#credit-card-transaction-periods')!
    expect(periods.min).toBe('1')
    expect(periods.max).toBe('60')
    setInput(periods, '0')
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('期數必須為 1 至 60 期')
    expect(create).not.toHaveBeenCalled()

    setInput(periods, '1.5')
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('期數必須為 1 至 60 期')
    expect(create).not.toHaveBeenCalled()

    setInput(periods, '61')
    await flushPromises()
    expect(dialog.querySelector('[data-testid="credit-card-transaction-schedule-preview"]')).toBeNull()
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(dialog.textContent).toContain('期數必須為 1 至 60 期')
    expect(create).not.toHaveBeenCalled()

    setInput(periods, '60')
    await flushPromises()
    expect(dialog.querySelectorAll('[data-testid="credit-card-transaction-schedule-preview"]')).toHaveLength(1)
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(create).toHaveBeenCalledWith(expect.objectContaining({ periods: 60 }), expect.any(String))
    wrapper.unmount()
  })

  it('列表與編輯表單以一次付清呈現一期交易', async () => {
    mockPageData([onePeriodInstallment])
    const update = vi.spyOn(api.installments, 'update').mockResolvedValue(onePeriodInstallment)
    const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
    await flushPromises()

    expect(wrapper.text()).toContain('1 期（一次付清）')
    await wrapper.find('button[title="編輯"]').trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]') as HTMLElement
    expect(dialog.textContent).toContain('編輯信用卡交易')
    expect(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-periods')?.value).toBe('1')

    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(update).toHaveBeenCalledWith(7, expect.objectContaining({ periods: 1 }))
    wrapper.unmount()
  })

  it('重試建立信用卡交易時沿用同一個冪等鍵', async () => {
    const create = vi.spyOn(api.installments, 'create')
      .mockRejectedValueOnce(new Error('network interrupted'))
      .mockResolvedValueOnce(onePeriodInstallment)
    const { wrapper, dialog } = await openCreateForm()
    fillOnePeriodForm(dialog)

    const submit = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!
    submit.click()
    await flushPromises()
    submit.click()
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(2)
    expect(create.mock.calls[0]?.[1]).toBe(create.mock.calls[1]?.[1])
    wrapper.unmount()
  })

  it('同一表單改變內容後重試時使用新的冪等鍵', async () => {
    const create = vi.spyOn(api.installments, 'create')
      .mockRejectedValueOnce(new Error('network interrupted'))
      .mockResolvedValueOnce(onePeriodInstallment)
    const { wrapper, dialog } = await openCreateForm()
    fillOnePeriodForm(dialog)

    const submit = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!
    submit.click()
    await flushPromises()
    setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-description')!, '變更後的內容')
    submit.click()
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(2)
    expect(create.mock.calls[0]?.[1]).not.toBe(create.mock.calls[1]?.[1])
    wrapper.unmount()
  })

  it('關閉後重開信用卡交易表單時使用新的冪等鍵', async () => {
    const create = vi.spyOn(api.installments, 'create')
      .mockRejectedValueOnce(new Error('network interrupted'))
      .mockResolvedValueOnce(onePeriodInstallment)
    const { wrapper, dialog } = await openCreateForm()
    fillOnePeriodForm(dialog)

    const submit = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!
    submit.click()
    await flushPromises()
    dialog.querySelector<HTMLButtonElement>('button[type="button"]')!.click()
    await flushPromises()

    const createButton = wrapper.findAll('button').find(button => button.text().includes('新增'))
    expect(createButton).toBeDefined()
    await createButton!.trigger('click')
    await flushPromises()
    const reopenedDialog = document.body.querySelector('[role="dialog"]') as HTMLElement
    fillOnePeriodForm(reopenedDialog)
    reopenedDialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(2)
    expect(create.mock.calls[0]?.[1]).not.toBe(create.mock.calls[1]?.[1])
    wrapper.unmount()
  })

  it('跨月卡預覽以結帳次月為首期，與後端保存的截止日一致', async () => {
    const crossMonthCard = { ...card, id: 5, lastFourDigits: '5678', statementDay: 23, dueDay: 9 }
    const { wrapper, dialog } = await openCreateForm([crossMonthCard])
    setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-total-amount')!, '37579')
    setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-periods')!, '6')
    const cardSelect = dialog.querySelector<HTMLSelectElement>('#credit-card-transaction-card')!
    cardSelect.value = '5'
    cardSelect.dispatchEvent(new Event('change', { bubbles: true }))
    setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-date')!, '2026-12-08')
    await flushPromises()

    const preview = dialog.querySelector('[data-testid="credit-card-transaction-schedule-preview"]')!
    expect(preview.textContent).toContain('第 1 期 · 2027/01/09')
    expect(preview.textContent).toContain('第 6 期 · 2027/06/09')
    expect(preview.textContent).not.toContain('2026/12/09')

    setInput(dialog.querySelector<HTMLInputElement>('#credit-card-transaction-date')!, '2026-12-24')
    await flushPromises()
    expect(preview.textContent).toContain('第 1 期 · 2027/02/09')
    wrapper.unmount()
  })

  it('信用卡選項載入失敗時顯示錯誤並提供重試', async () => {
    mockPageData()
    const cards = vi.mocked(api.creditCards.all)
      .mockRejectedValueOnce(new Error('cards unavailable'))
      .mockResolvedValueOnce([card])
    const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
    await flushPromises()

    expect(wrapper.text()).toContain('信用卡選項載入失敗')
    const retry = wrapper.findAll('button').find(button => button.text().includes('重試信用卡選項'))
    expect(retry).toBeDefined()
    await retry!.trigger('click')
    await flushPromises()

    expect(cards).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).not.toContain('信用卡選項載入失敗')
    wrapper.unmount()
  })

  it('新增時選填支出分類：未選不送欄位，選了才帶 categoryId，且收入類別不在選項內', async () => {
    const create = vi.spyOn(api.installments, 'create').mockResolvedValue(onePeriodInstallment)
    const { wrapper, dialog } = await openCreateForm()
    const categorySelect = dialog.querySelector<HTMLSelectElement>('#credit-card-transaction-category')!
    expect([...categorySelect.options].map(option => option.text)).toEqual(['未分類', '飲食', '交通'])
    fillOnePeriodForm(dialog)

    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(create.mock.calls[0]?.[0]).not.toHaveProperty('categoryId')
    wrapper.unmount()

    const second = await openCreateForm()
    fillOnePeriodForm(second.dialog)
    const select = second.dialog.querySelector<HTMLSelectElement>('#credit-card-transaction-category')!
    select.value = '7'
    select.dispatchEvent(new Event('change', { bubbles: true }))
    second.dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(create.mock.calls[1]?.[0]).toMatchObject({ categoryId: 7 })
    second.wrapper.unmount()
  })

  it('可選擇第 101 張卡及第 101 個支出分類建立刷卡交易', async () => {
    const cards = Array.from({ length: 101 }, (_, i) => ({ ...card, id: i + 1, bankName: `銀行 ${i + 1}` }))
    mockPageData([], cards)
    vi.mocked(api.categories.all).mockResolvedValueOnce(Array.from({ length: 101 }, (_, i) => ({
      ...categories[0], id: i + 201, name: `支出 ${i + 1}`,
    })))
    const create = vi.spyOn(api.installments, 'create').mockResolvedValue(onePeriodInstallment)
    const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
    await flushPromises()
    await wrapper.findAll('button').find(button => button.text().includes('新增'))!.trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!
    fillOnePeriodForm(dialog)
    for (const [id, value] of [['card', '101'], ['category', '301']]) {
      const select = dialog.querySelector<HTMLSelectElement>(`#credit-card-transaction-${id}`)!
      expect(select.options).toHaveLength(102)
      select.value = value
      select.dispatchEvent(new Event('change', { bubbles: true }))
    }
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(create).toHaveBeenCalledWith(expect.objectContaining({ cardId: 101, categoryId: 301 }), expect.any(String))
    wrapper.unmount()
  })

  it('分類選項載入失敗仍可建立未分類刷卡並提供重試', async () => {
    const create = vi.spyOn(api.installments, 'create').mockResolvedValue(onePeriodInstallment)
    const { wrapper, dialog } = await (async () => {
      mockPageData()
      vi.mocked(api.categories.all).mockRejectedValueOnce(new ApiError({ status: 500, userMessage: '分類暫時無法載入' }))
      const mounted = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
      await flushPromises()
      await mounted.findAll('button').find(button => button.text().includes('新增'))!.trigger('click')
      await flushPromises()
      return { wrapper: mounted, dialog: document.body.querySelector('[role="dialog"]') as HTMLElement }
    })()
    expect(dialog.textContent).toContain('分類暫時無法載入，仍可儲存為未分類')
    expect([...dialog.querySelectorAll('button')].some(button => button.textContent?.trim() === '重試分類選項')).toBe(true)
    expect(dialog.querySelector<HTMLSelectElement>('#credit-card-transaction-category')!.disabled).toBe(true)
    fillOnePeriodForm(dialog)
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(create).toHaveBeenCalledTimes(1)
    expect(create.mock.calls[0]?.[0]).not.toHaveProperty('categoryId')
    wrapper.unmount()
  })

  it('補分類清除後重新查詢列表並顯示未分類', async () => {
    const categorized = { ...onePeriodInstallment, categoryId: 7, categoryName: '飲食' }
    mockPageData([categorized])
    const list = vi.mocked(api.installments.list)
    const cleared = { ...categorized, categoryId: null, categoryName: null }
    // 伺服器確認清除後，下一次列表查詢才回傳未分類，驗證畫面來自重新查詢而非本機改寫。
    const setCategory = vi.spyOn(api.installments, 'setCategory').mockImplementation(async () => {
      mockPageData([cleared])
      return cleared as never
    })
    const update = vi.spyOn(api.installments, 'update')
    const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
    await flushPromises()
    expect(wrapper.find('tbody').text()).toContain('飲食')

    await wrapper.find('button[aria-label="設定 一次付清測試 的分類"]').trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]') as HTMLElement
    const select = dialog.querySelector<HTMLSelectElement>('#installment-category-select')!
    expect(select.value).toBe('7')
    select.value = ''
    select.dispatchEvent(new Event('change', { bubbles: true }))
    const callsBefore = list.mock.calls.length
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()

    expect(setCategory).toHaveBeenCalledWith(7, null)
    expect(update).not.toHaveBeenCalled()
    expect(vi.mocked(api.installments.list).mock.calls.length).toBeGreaterThan(callsBefore)
    expect(document.body.querySelector('#installment-category-select')).toBeNull()
    expect(wrapper.find('tbody').text()).toContain('未分類')
    wrapper.unmount()
  })

  it('補分類失敗時保留視窗與選擇，重試沿用同一目標值', async () => {
    mockPageData([onePeriodInstallment])
    const setCategory = vi.spyOn(api.installments, 'setCategory')
      .mockRejectedValueOnce(new ApiError({ status: 503, userMessage: '服務暫時無法使用' }))
      .mockResolvedValueOnce({ ...onePeriodInstallment, categoryId: 8, categoryName: '交通' } as never)
    const wrapper = mountWithAppProviders(InstallmentsPage, { attachTo: document.body })
    await flushPromises()
    await wrapper.find('button[aria-label="設定 一次付清測試 的分類"]').trigger('click')
    await flushPromises()
    const dialog = document.body.querySelector('[role="dialog"]') as HTMLElement
    const select = dialog.querySelector<HTMLSelectElement>('#installment-category-select')!
    expect(select.value).toBe('')
    select.value = '8'
    select.dispatchEvent(new Event('change', { bubbles: true }))
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()

    expect(dialog.textContent).toContain('服務暫時無法使用')
    expect(document.body.querySelector<HTMLSelectElement>('#installment-category-select')!.value).toBe('8')
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click()
    await flushPromises()
    expect(setCategory).toHaveBeenNthCalledWith(1, 7, 8)
    expect(setCategory).toHaveBeenNthCalledWith(2, 7, 8)
    expect(document.body.querySelector('#installment-category-select')).toBeNull()
    wrapper.unmount()
  })
})
