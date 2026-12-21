import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import { ApiError, RequestCancelledError, api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import TemplatesPage from '../../src/pages/templates/index.vue'
import { pendingQuickEntry, requestQuickEntry } from '../../src/composables/useQuickEntry'
import { clearPrivacyMode, toggleAmountsHidden } from '../../src/composables/usePrivacyMode'
import { useAuth } from '../../src/composables/useAuth'
import type { TransactionTemplate } from '../../src/types'
import { deferred } from '../support/deferred'

const food = { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }
const salary = { id: 2, name: '薪資', type: 'Income' as const, icon: '', color: '', sortOrder: 2 }
const transport = { id: 3, name: '交通', type: 'Expense' as const, icon: '', color: '', sortOrder: 3 }
const cash = { id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 1, color: '' }
const cardA = { id: 5, bankName: '甲銀行', lastFourDigits: '5555', statementDay: 1, dueDay: 15, creditLimit: 1000, createdAt: '', updatedAt: '' }
const cardB = { id: 6, bankName: '乙銀行', lastFourDigits: '6666', statementDay: 1, dueDay: 15, creditLimit: 1000, createdAt: '', updatedAt: '' }
const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Taipei' }).format(new Date())
const valid = { category: 'Valid', paymentMethod: 'Valid', card: 'Unset' } as const

/** 建立範本資料；未覆寫的欄位為一般支出範本。 */
function template(overrides: Partial<TransactionTemplate> = {}): TransactionTemplate {
  return {
    id: 1, name: '午餐', kind: 'Expense', amount: 150.5, categoryId: 3, paymentMethodId: 11, cardId: null,
    description: '便當', notes: '公司附近', periods: null, references: valid, createdAt: '', updatedAt: '', ...overrides,
  }
}

/** 讓導覽、mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入三個目的頁需要的參考資料；預設卡片回應可延遲以驗證遲到的預設值。 */
function mockApis(defaults: Promise<{ defaultBankAccountId: number | null; defaultCreditCardId: number | null }> = Promise.resolve({ defaultBankAccountId: null, defaultCreditCardId: null })) {
  vi.spyOn(api.transactions, 'list').mockResolvedValue({
    items: [], total: 0, page: 1, pageSize: 15,
    summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 0, dailyAverage: 0, maxAmount: 0 },
  })
  vi.spyOn(api.categories, 'all').mockResolvedValue([food, salary, transport])
  vi.spyOn(api.paymentMethods, 'all').mockResolvedValue([cash])
  vi.spyOn(api.settings, 'getTransactionDefaults').mockReturnValue(defaults)
  vi.spyOn(api.creditCards, 'all').mockResolvedValue([cardA, cardB])
  vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15, summary: { totalCount: 0, activeCount: 0, dueAmount: 0, duePaymentCount: 0 } })
  vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0, recentThrough: '2027-01-31', recentAmount: 0 })
  return {
    create: vi.spyOn(api.transactions, 'create'),
    createCard: vi.spyOn(api.installments, 'create'),
    createTemplate: vi.spyOn(api.transactionTemplates, 'create'),
  }
}

/** 以實際路由掛載頁面，模擬從其他頁面跨頁套用範本。 */
async function mountApp(start: string) {
  const toast = { success: vi.fn(), error: vi.fn() }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/dashboard', component: { template: '<p>總覽</p>' } },
      { path: '/transactions', component: ExpensesPage },
      { path: '/installments', component: InstallmentsPage },
      { path: '/templates', component: TemplatesPage },
    ],
  })
  await router.push(start)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    attachTo: document.body,
    global: { plugins: [router], provide: { toast } },
  })
  await flush()
  return { wrapper, router, toast }
}

function dialogs(): HTMLElement[] {
  return [...document.body.querySelectorAll<HTMLElement>('[role="dialog"], [role="alertdialog"]')]
}

/** 取得最上層（最後開啟）的對話框。 */
function top(): HTMLElement {
  return dialogs().at(-1)!
}

/** 優先在最上層對話框內找欄位；交易頁的篩選列也有同名 id。 */
function field<T extends HTMLElement = HTMLInputElement>(id: string): T {
  return (dialogs().at(-1)?.querySelector<T>(`#${id}`) ?? document.body.querySelector<T>(`#${id}`))!
}

function button(label: string, root: HTMLElement = top()): HTMLButtonElement {
  return [...root.querySelectorAll('button')].find(item => item.textContent?.trim() === label) as HTMLButtonElement
}

/** 以會冒泡的事件模擬使用者輸入，與瀏覽器行為一致。 */
function fill(id: string, value: string): void {
  const input = field<HTMLInputElement | HTMLSelectElement>(id)
  input.value = value
  input.dispatchEvent(new Event('input', { bubbles: true }))
  input.dispatchEvent(new Event('change', { bubbles: true }))
}

describe('transaction templates', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    clearPrivacyMode()
    document.body.innerHTML = ''
  })

  it('saves the current ordinary draft as a template without writing a transaction', async () => {
    const { create, createTemplate } = mockApis()
    createTemplate.mockResolvedValue(template({ id: 9, name: '通勤' }))
    const { wrapper, router, toast } = await mountApp('/transactions')
    await requestQuickEntry(router, 'Expense')
    await flush()
    fill('transaction-amount', '45')
    fill('transaction-description', '捷運')
    fill('transaction-category', '3')

    button('另存為範本').click()
    await flush()
    expect(top().textContent).toContain('不會建立交易')
    fill('save-template-name', '通勤')
    button('儲存範本').click()
    await flush()

    expect(createTemplate).toHaveBeenCalledTimes(1)
    expect(createTemplate.mock.calls[0][0]).toEqual({
      name: '通勤', kind: 'Expense', amount: 45, categoryId: 3, paymentMethodId: null, cardId: null,
      description: '捷運', notes: null, periods: null,
    })
    expect(create).not.toHaveBeenCalled()
    expect(toast.success).toHaveBeenCalledWith('已儲存範本「通勤」，尚未建立交易')
    // 交易草稿仍保留，使用者可接著確認記帳。
    expect(dialogs()).toHaveLength(1)
    expect(field('transaction-description').value).toBe('捷運')
    wrapper.unmount()
  })

  it('keeps the template dialog open on rejection and saves once on retry, optionally without the amount', async () => {
    const { createTemplate } = mockApis()
    createTemplate
      .mockRejectedValueOnce(new ApiError({ status: 400, userMessage: '範本內容不正確', fieldErrors: { name: ['範本名稱最多 100 字'] } }))
      .mockResolvedValueOnce(template({ id: 9 }))
    const { wrapper, router } = await mountApp('/transactions')
    await requestQuickEntry(router, 'Expense')
    await flush()
    fill('transaction-amount', '45')
    fill('transaction-description', '捷運')
    button('另存為範本').click()
    await flush()

    button('儲存範本').click()
    await flush()
    expect(top().textContent).toContain('範本名稱最多 100 字')
    const amountToggle = top().querySelector<HTMLInputElement>('input[type="checkbox"]')!
    amountToggle.click()
    await flush()
    button('儲存範本').click()
    await flush()

    expect(createTemplate).toHaveBeenCalledTimes(2)
    expect(createTemplate.mock.calls[1][0]).toMatchObject({ name: '捷運', amount: null })
    expect(dialogs()).toHaveLength(1)
    wrapper.unmount()
  })

  it('masks template amounts and blocks editing while amounts are hidden', async () => {
    mockApis()
    vi.spyOn(api.transactionTemplates, 'list').mockResolvedValue([
      template(),
      template({ id: 2, name: '刷卡手機', kind: 'CreditCard', amount: 24000, cardId: 99, paymentMethodId: null, notes: null, periods: 12, references: { category: 'Valid', paymentMethod: 'Unset', card: 'Invalid' } }),
    ])
    const { wrapper, toast } = await mountApp('/templates')
    expect(document.body.textContent).toContain('150.5')
    expect(document.body.textContent).toContain('需處理：信用卡已失效')

    toggleAmountsHidden()
    await flush()
    expect(document.body.textContent).not.toContain('150.5')
    expect(document.body.textContent).not.toContain('24,000')
    ;[...document.body.querySelectorAll('button')].find(item => item.getAttribute('aria-label') === '編輯 午餐')!.click()
    await flush()
    expect(dialogs()).toHaveLength(0)
    expect(toast.error).toHaveBeenCalled()
    wrapper.unmount()
  })

  it('deletes only the template', async () => {
    const { create } = mockApis()
    vi.spyOn(api.transactionTemplates, 'list').mockResolvedValueOnce([template()]).mockResolvedValueOnce([])
    const remove = vi.spyOn(api.transactionTemplates, 'delete').mockResolvedValue(undefined)
    const { wrapper } = await mountApp('/templates')

    ;[...document.body.querySelectorAll('button')].find(item => item.getAttribute('aria-label') === '刪除 午餐')!.click()
    await flush()
    expect(top().textContent).toContain('既有交易不受影響')
    button('確認刪除').click()
    await flush()

    expect(remove).toHaveBeenCalledWith(1)
    expect(create).not.toHaveBeenCalled()
    expect(document.body.textContent).toContain('尚無範本')
    wrapper.unmount()
  })

  it('opens an editable ordinary draft dated today from another page without writing', async () => {
    const { create } = mockApis()
    const { wrapper, router } = await mountApp('/dashboard')

    await requestQuickEntry(router, 'Expense', template())
    await flush()

    expect(router.currentRoute.value.path).toBe('/transactions')
    expect(pendingQuickEntry.value).toBeNull()
    expect(dialogs()).toHaveLength(1)
    expect(field('transaction-amount').value).toBe('150.5')
    expect(field('transaction-date').value).toBe(today)
    expect(field<HTMLSelectElement>('transaction-category').value).toBe('3')
    expect(field<HTMLSelectElement>('transaction-payment-method').value).toBe('11')
    expect(field('transaction-description').value).toBe('便當')
    expect(field('transaction-notes').value).toBe('公司附近')
    expect(create).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('uses the default only for unset references and asks to reselect invalid ones', async () => {
    const { create } = mockApis()
    const { wrapper, router } = await mountApp('/transactions')

    await requestQuickEntry(router, 'Income', template({ kind: 'Income', categoryId: null, paymentMethodId: null }))
    await flush()
    expect(field<HTMLSelectElement>('transaction-category').value).toBe('2')
    button('取消').click()
    await flush()

    // 類別 1 是支出類別，不能用於收入；支付方式 77 已刪除。兩者都不可默換成預設。
    await requestQuickEntry(router, 'Income', template({ kind: 'Income', categoryId: 1, paymentMethodId: 77 }))
    await flush()
    expect(top().textContent).toContain('範本指定的類別已失效')
    expect(top().textContent).toContain('範本指定的支付方式已失效')
    expect(field<HTMLSelectElement>('transaction-category').value).toBe('')
    button('建立收入').click()
    await flush()
    expect(create).not.toHaveBeenCalled()
    expect(top().textContent).toContain('支付方式無效')

    // 使用者明確清除選填的支付方式並重選類別後才可送出。
    fill('transaction-category', '2')
    fill('transaction-payment-method', '')
    create.mockResolvedValue({} as never)
    button('建立收入').click()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    expect(create.mock.calls[0][0]).toMatchObject({ type: 'Income', categoryId: 2, paymentMethodId: null, date: today })
    wrapper.unmount()
  })

  it('does not open a half-resolved draft when reference data fails', async () => {
    mockApis()
    vi.mocked(api.categories.all).mockRejectedValue(new Error('offline'))
    const { wrapper, router, toast } = await mountApp('/dashboard')

    await requestQuickEntry(router, 'Expense', template())
    await flush()

    expect(dialogs()).toHaveLength(0)
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('未套用範本'))
    wrapper.unmount()
  })

  it('asks before replacing a draft the user has changed', async () => {
    mockApis()
    const { wrapper, router } = await mountApp('/transactions')
    await requestQuickEntry(router, 'Expense')
    await flush()
    fill('transaction-amount', '999')

    await requestQuickEntry(router, 'Expense', template())
    await flush()
    expect(top().getAttribute('role')).toBe('alertdialog')
    button('取消').click()
    await flush()
    expect(field('transaction-amount').value).toBe('999')

    await requestQuickEntry(router, 'Expense', template())
    await flush()
    button('捨棄並開啟').click()
    await flush()
    expect(field('transaction-amount').value).toBe('150.5')
    wrapper.unmount()
  })

  it('submits a template draft once, retries an unknown outcome with the same key, and does not reapply it', async () => {
    const { create } = mockApis()
    const pending = deferred<never>()
    create.mockReturnValueOnce(pending.promise).mockRejectedValueOnce(new Error('network interrupted')).mockResolvedValue({} as never)
    const { wrapper, router } = await mountApp('/transactions')
    await requestQuickEntry(router, 'Expense', template())
    await flush()
    fill('transaction-amount', '160')

    button('儲存並繼續').click()
    button('儲存並繼續').click()
    await flush()
    expect(create).toHaveBeenCalledTimes(1)
    pending.reject(new Error('network interrupted'))
    await flush()
    expect(top().textContent).toContain('無法確認交易是否已建立')
    expect(field('transaction-amount').disabled).toBe(true)

    button('以原內容重試').click()
    await flush()
    button('以原內容重試').click()
    await flush()

    expect(create).toHaveBeenCalledTimes(3)
    const keys = create.mock.calls.map(call => call[1])
    expect(new Set(keys).size).toBe(1)
    expect(keys[0]).toMatch(/[0-9a-f-]{36}/)
    expect(create.mock.calls.map(call => call[0])).toEqual(Array(3).fill(create.mock.calls[0][0]))
    expect(create.mock.calls[0][0]).toMatchObject({ amount: 160, categoryId: 3, paymentMethodId: 11, date: today })
    // 成功後依既有規則開啟下一份空白草稿，不再套用範本內容。
    expect(top().textContent).toContain('已儲存「便當」')
    expect(field('transaction-amount').value).toBe('')
    expect(field('transaction-description').value).toBe('')

    fill('transaction-amount', '20')
    fill('transaction-description', '下一筆')
    button('建立支出').click()
    await flush()
    expect(create.mock.calls[3][1]).not.toBe(keys[0])
    wrapper.unmount()
  })

  it('選項失敗時不會因切換類型清掉原本相容的分類', async () => {
    mockApis()
    vi.mocked(api.creditCards.all).mockRejectedValueOnce(new Error('offline')).mockRejectedValueOnce(new Error('offline'))
    vi.spyOn(api.transactionTemplates, 'list').mockResolvedValue([template()])
    const { wrapper } = await mountApp('/templates')
    document.querySelector<HTMLButtonElement>('[aria-label="編輯 午餐"]')!.click()
    await flush()
    const radio = top().querySelector<HTMLInputElement>('input[value="CreditCard"]')!
    radio.click()
    await flush()
    button('重試').click()
    await flush()
    radio.click()
    await flush()
    expect(radio.checked).toBe(true)
    expect(field('template-category').value).toBe('3')
    wrapper.unmount()
  })

  it('初次載入中開啟再取消手動新增，仍能套用有效的範本卡片', async () => {
    mockApis()
    const initial = deferred<typeof cardA[]>()
    vi.mocked(api.creditCards.all).mockReturnValueOnce(initial.promise)
      .mockImplementationOnce(async context => {
        await initial.promise
        if (context?.signal?.aborted) throw new RequestCancelledError()
        return [cardA]
      })
    const { wrapper, router } = await mountApp('/installments')
    await requestQuickEntry(router, 'creditCard')
    await flush()
    button('取消').click()
    await flush()
    initial.resolve([cardA])
    await flush()
    await requestQuickEntry(router, 'creditCard', template({ kind: 'CreditCard', cardId: 5, periods: 3, paymentMethodId: null }))
    await flush()
    expect(field('credit-card-transaction-card').value).toBe('5')
    wrapper.unmount()
  })

  it('信用卡重試仍在載入時不會將末頁卡片誤報為失效', async () => {
    mockApis()
    const retry = deferred<typeof cardA[]>()
    vi.mocked(api.creditCards.all).mockRejectedValueOnce(new Error('offline')).mockReturnValueOnce(retry.promise)
    const { wrapper, router } = await mountApp('/installments')
    button('重試信用卡選項', document.body).click()
    const source = template({ kind: 'CreditCard', cardId: 5, periods: 3, paymentMethodId: null })
    await requestQuickEntry(router, 'creditCard', source)
    await flush()
    expect(dialogs()).toHaveLength(0)
    retry.resolve([cardA])
    await flush()
    expect(top().textContent).not.toContain('信用卡已失效')
    expect(field<HTMLSelectElement>('credit-card-transaction-card').value).toBe('5')
    wrapper.unmount()
  })

  /** 保留有效的範本參照，讓測試只改變當次分類選項的載入結果。 */
  async function openUnconfirmedCard() {
    const { createCard, createTemplate } = mockApis()
    const categories = vi.mocked(api.categories.all).mockRejectedValueOnce(new Error('offline'))
    const { wrapper, router } = await mountApp('/dashboard')
    const source = template({
      kind: 'CreditCard', cardId: 5, periods: 3, paymentMethodId: null, notes: null,
      references: { category: 'Valid', paymentMethod: 'Unset', card: 'Valid' },
    })
    await requestQuickEntry(router, 'creditCard', source)
    await flush()
    return { wrapper, source, createCard, createTemplate, categories }
  }

  it('blocks saving and copying a card template when its category cannot be confirmed', async () => {
    const { wrapper, createCard, createTemplate } = await openUnconfirmedCard()
    createCard.mockRejectedValue(new Error('unexpected write'))
    const save = button('儲存')
    const copy = button('另存為範本')
    save.click()
    await flush()
    top().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flush()
    copy.click()
    await flush()
    expect(createCard).not.toHaveBeenCalled()
    expect(createTemplate).not.toHaveBeenCalled()
    expect(dialogs()).toHaveLength(1)
    expect(save.disabled).toBe(true)
    expect(copy.disabled).toBe(true)
    expect(top().textContent).toContain('分類尚未確認')
    expect(top().textContent).not.toContain('仍可儲存為未分類')
    expect(top().textContent).not.toContain('分類已失效')
    wrapper.unmount()
  })

  it('restores the confirmed category on retry while keeping manual edits and the original command on replay', async () => {
    const { wrapper, createCard } = await openUnconfirmedCard()
    createCard.mockRejectedValueOnce(new Error('network interrupted')).mockResolvedValue({} as never)
    fill('credit-card-transaction-description', '補登')
    fill('credit-card-transaction-total-amount', '225')
    fill('credit-card-transaction-card', '6')
    button('重試分類選項').click()
    await flush()
    expect(field<HTMLSelectElement>('credit-card-transaction-category').value).toBe('3')
    expect(top().textContent).not.toContain('分類尚未確認')
    button('儲存').click()
    await flush()
    button('儲存').click()
    await flush()
    expect(createCard).toHaveBeenCalledTimes(2)
    expect(createCard.mock.calls[0]).toEqual([{
      transactionId: null, cardId: 6, totalAmount: 225, periods: 3, purchaseDate: today, description: '補登', categoryId: 3,
    }, expect.any(String)])
    expect(createCard.mock.calls[1]).toEqual(createCard.mock.calls[0])
    wrapper.unmount()
  })

  it('requires a new selection if the confirmed category is no longer an expense', async () => {
    const { wrapper, createCard, categories } = await openUnconfirmedCard()
    categories.mockResolvedValueOnce([food, { ...transport, type: 'Income' }])
    button('重試分類選項').click()
    await flush()
    expect(top().textContent).toContain('分類已失效')
    expect(button('另存為範本').disabled).toBe(true)
    expect(button('儲存').disabled).toBe(true)
    fill('credit-card-transaction-category', '1')
    await flush()
    expect(top().textContent).not.toContain('分類已失效')
    createCard.mockResolvedValue({} as never)
    button('儲存').click()
    await flush()
    expect(createCard.mock.calls[0][0]).toMatchObject({ categoryId: 1 })
    wrapper.unmount()
  })

  it('allows clearing the category without waiting for a retry', async () => {
    const { wrapper, createCard, categories } = await openUnconfirmedCard()
    createCard.mockResolvedValue({} as never)
    button('改為未分類').click()
    await flush()
    expect(top().textContent).toContain('仍可儲存為未分類')
    expect(button('另存為範本').disabled).toBe(false)
    button('儲存').click()
    await flush()
    expect(categories).toHaveBeenCalledTimes(1)
    expect(createCard).toHaveBeenCalledTimes(1)
    expect(createCard.mock.calls[0][0]).not.toHaveProperty('categoryId')
    wrapper.unmount()
  })

  it('keeps an explicit clear when a late category retry resolves between submission and replay', async () => {
    const { wrapper, createCard, categories, source } = await openUnconfirmedCard()
    const pending = deferred<Awaited<ReturnType<typeof api.categories.all>>>()
    categories.mockReturnValueOnce(pending.promise)
    createCard.mockRejectedValueOnce(new Error('network interrupted')).mockResolvedValue({} as never)
    button('重試分類選項').click()
    await flush()
    expect(button('儲存').disabled).toBe(true)
    expect(button('另存為範本').disabled).toBe(true)
    top().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flush()
    expect(createCard).not.toHaveBeenCalled()
    button('改為未分類').click()
    await flush()
    button('儲存').click()
    await flush()
    expect(createCard).toHaveBeenCalledTimes(1)
    expect(createCard.mock.calls[0][0]).not.toHaveProperty('categoryId')
    pending.resolve([transport])
    await flush()
    expect(field<HTMLSelectElement>('credit-card-transaction-category').value).toBe('')
    expect(source.categoryId).toBe(3)
    button('儲存').click()
    await flush()
    expect(createCard.mock.calls[1]).toEqual(createCard.mock.calls[0])
    wrapper.unmount()
  })

  it('submits a card template without a category even if category loading fails', async () => {
    const { createCard } = mockApis()
    createCard.mockResolvedValue({} as never)
    vi.mocked(api.categories.all).mockRejectedValueOnce(new Error('offline'))
    const { wrapper, router } = await mountApp('/dashboard')
    await requestQuickEntry(router, 'creditCard', template({
      kind: 'CreditCard', cardId: 5, categoryId: null, periods: 3, paymentMethodId: null, notes: null,
      references: { category: 'Unset', paymentMethod: 'Unset', card: 'Valid' },
    }))
    await flush()
    expect(top().textContent).toContain('仍可儲存為未分類')
    button('儲存').click()
    await flush()
    expect(createCard).toHaveBeenCalledTimes(1)
    expect(createCard.mock.calls[0][0]).not.toHaveProperty('categoryId')
    wrapper.unmount()
  })

  it('keeps a template card against a late default and never replaces an invalid card with the default', async () => {
    const defaults = deferred<{ defaultBankAccountId: number | null; defaultCreditCardId: number | null }>()
    const { createCard } = mockApis(defaults.promise)
    const { wrapper, router } = await mountApp('/dashboard')
    const cardTemplate = template({ kind: 'CreditCard', amount: 24000, cardId: 5, categoryId: 3, paymentMethodId: null, notes: null, periods: 12, description: '手機' })

    await requestQuickEntry(router, 'creditCard', cardTemplate)
    await flush()
    defaults.resolve({ defaultBankAccountId: null, defaultCreditCardId: 6 })
    await flush()
    expect(field<HTMLSelectElement>('credit-card-transaction-card').value).toBe('5')
    expect(field('credit-card-transaction-periods').value).toBe('12')
    expect(field('credit-card-transaction-date').value).toBe(today)
    expect(field<HTMLSelectElement>('credit-card-transaction-category').value).toBe('3')
    button('取消').click()
    await flush()

    await requestQuickEntry(router, 'creditCard', { ...cardTemplate, cardId: 99, categoryId: 2 })
    await flush()
    expect(top().textContent).toContain('範本指定的信用卡已失效')
    expect(top().textContent).toContain('範本指定的分類已失效')
    expect(field<HTMLSelectElement>('credit-card-transaction-card').value).toBe('')
    expect(top().textContent).toContain('分類已失效，請重新選擇或改為未分類')
    top().querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flush()
    expect(createCard).not.toHaveBeenCalled()
    button('取消').click()
    await flush()

    // 未指定卡片的範本才使用預設卡。
    await requestQuickEntry(router, 'creditCard', { ...cardTemplate, cardId: null })
    await flush()
    expect(field<HTMLSelectElement>('credit-card-transaction-card').value).toBe('6')
    wrapper.unmount()
  })

  it('drops an unconsumed template intent on logout', async () => {
    vi.spyOn(api.auth, 'logout').mockResolvedValue({ message: 'ok' })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/transactions', component: { template: '<p />' } }] })
    await router.push('/transactions')
    // 目的頁沒有註冊處理者，意圖停留在記憶體中。
    await requestQuickEntry(router, 'Expense', template())
    expect(pendingQuickEntry.value?.template?.amount).toBe(150.5)

    await useAuth().logout()

    expect(pendingQuickEntry.value).toBeNull()
  })

  it('saves a credit-card draft as a template without its date or schedule', async () => {
    const { createCard, createTemplate } = mockApis()
    createTemplate.mockResolvedValue(template({ id: 9, kind: 'CreditCard' }))
    const { wrapper, router } = await mountApp('/installments')
    await requestQuickEntry(router, 'creditCard')
    await flush()
    fill('credit-card-transaction-description', '手機')
    fill('credit-card-transaction-total-amount', '24000')
    fill('credit-card-transaction-periods', '12')
    fill('credit-card-transaction-card', '5')

    button('另存為範本').click()
    await flush()
    fill('save-template-name', '手機分期')
    button('儲存範本').click()
    await flush()

    expect(createTemplate.mock.calls[0][0]).toEqual({
      name: '手機分期', kind: 'CreditCard', amount: 24000, categoryId: null, paymentMethodId: null, cardId: 5,
      description: '手機', notes: null, periods: 12,
    })
    expect(createCard).not.toHaveBeenCalled()
    wrapper.unmount()
  })
})
