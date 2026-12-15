import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import { api } from '../../src/api'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import WithdrawalsPage from '../../src/pages/withdrawals/index.vue'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import { pendingQuickEntry, requestQuickEntry } from '../../src/composables/useQuickEntry'

const food = { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }
const salary = { id: 2, name: '薪資', type: 'Income' as const, icon: '', color: '', sortOrder: 2 }
const emptyTransactions = {
  items: [], total: 0, page: 1, pageSize: 15,
  summary: { totalAmount: 0, totalIncome: 0, totalExpense: 0, count: 0, dailyAverage: 0, maxAmount: 0 },
}

/** 讓導覽、mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入各目的頁需要的列表與參考資料回應。 */
function mockApis() {
  const list = vi.spyOn(api.transactions, 'list').mockResolvedValue(emptyTransactions)
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [food, salary], total: 2, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
  vi.spyOn(api.settings, 'getTransactionDefaults').mockResolvedValue({ defaultBankAccountId: null, defaultCreditCardId: null })
  vi.spyOn(api.bankAccounts, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100, baseCurrency: 'TWD', totalBalanceInBaseCurrency: 0, exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true })
  vi.spyOn(api.withdrawals, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15, summary: { count: 0, totalAmount: 0, averageAmount: 0, maxAmount: 0, baseCurrency: 'TWD', exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true, totalAmountInBaseCurrency: 0 } })
  vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100 })
  vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 15, summary: { totalCount: 0, activeCount: 0, dueAmount: 0, duePaymentCount: 0 } })
  vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0, recentThrough: '2027-01-31', recentAmount: 0 })
  return { list, create: vi.spyOn(api.transactions, 'create') }
}

/** 建立含目的頁的記憶體路由，並以 RouterView 掛載，模擬實際跨頁導覽。 */
async function mountApp(start: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/dashboard', component: { template: '<p>總覽</p>' } },
      { path: '/transactions', component: ExpensesPage },
      { path: '/withdrawals', component: WithdrawalsPage },
      { path: '/installments', component: InstallmentsPage },
    ],
  })
  await router.push(start)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    attachTo: document.body,
    global: { plugins: [router], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flush()
  return { wrapper, router }
}

/** 取得目前所有開啟中的對話框。 */
function dialogs(): HTMLElement[] {
  return [...document.body.querySelectorAll<HTMLElement>('[role="dialog"]')]
}

/** 按下對話框內的取消鈕。 */
async function cancelDialog(): Promise<void> {
  ;[...dialogs()[0].querySelectorAll('button')].find(button => button.textContent?.trim() === '取消')!.click()
  await flush()
}

describe('one-shot quick entry intent', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('opens one income draft on the same page without changing list filters or writing', async () => {
    const { list, create } = mockApis()
    const { wrapper, router } = await mountApp('/transactions?categoryId=1')
    const callsBefore = list.mock.calls.length
    const urlBefore = router.currentRoute.value.fullPath
    expect(router.currentRoute.value.query.categoryId).toBe('1')

    await requestQuickEntry(router, 'Income')
    await flush()

    expect(dialogs()).toHaveLength(1)
    expect(dialogs()[0].querySelector('h2')?.textContent).toBe('新增交易')
    expect(dialogs()[0].querySelector<HTMLInputElement>('#transaction-type-income')!.checked).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe(urlBefore)
    expect(list.mock.calls.length).toBe(callsBefore)
    expect(create).not.toHaveBeenCalled()
    expect(pendingQuickEntry.value).toBeNull()
    wrapper.unmount()
  })

  it('navigates from another page, opens once, and does not replay after cancel, back, forward or reload', async () => {
    mockApis()
    const { wrapper, router } = await mountApp('/dashboard')

    await requestQuickEntry(router, 'Expense')
    await flush()
    expect(router.currentRoute.value.path).toBe('/transactions')
    expect(dialogs()).toHaveLength(1)
    expect(dialogs()[0].querySelector<HTMLInputElement>('#transaction-type-expense')!.checked).toBe(true)
    expect(document.activeElement?.id).toBe('transaction-amount')
    await cancelDialog()
    expect(dialogs()).toHaveLength(0)

    router.back()
    await flush()
    expect(router.currentRoute.value.path).toBe('/dashboard')
    router.forward()
    await flush()
    expect(router.currentRoute.value.path).toBe('/transactions')
    expect(dialogs()).toHaveLength(0)
    wrapper.unmount()

    const reloaded = await mountApp('/transactions')
    expect(dialogs()).toHaveLength(0)
    reloaded.wrapper.unmount()
  })

  it('clears the intent when navigation is cancelled', async () => {
    mockApis()
    const { wrapper, router } = await mountApp('/dashboard')
    const guard = router.beforeEach(to => to.path !== '/installments')

    await requestQuickEntry(router, 'creditCard')
    await flush()
    expect(router.currentRoute.value.path).toBe('/dashboard')
    expect(pendingQuickEntry.value).toBeNull()

    guard()
    await router.push('/installments')
    await flush()
    expect(dialogs()).toHaveLength(0)
    wrapper.unmount()
  })

  it('keeps server defaults and the original idempotency key for credit-card and withdrawal quick entries', async () => {
    mockApis()
    const account = { id: 2, bankName: '銀行2', accountNumber: '12345', currencyCode: 'TWD' as const, balance: 100, accountType: '活期', createdAt: '', updatedAt: '', convertedBalance: 100 }
    const card = { id: 5, bankName: '銀行5', lastFourDigits: '5555', statementDay: 1, dueDay: 15, creditLimit: 1000, createdAt: '', updatedAt: '' }
    vi.spyOn(api.bankAccounts, 'list').mockResolvedValue({ items: [account], total: 1, page: 1, pageSize: 100, baseCurrency: 'TWD', totalBalanceInBaseCurrency: 100, exchangeRateUpdatedAt: null, exchangeRateIsStale: false, conversionAvailable: true })
    vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [card], total: 1, page: 1, pageSize: 100 })
    vi.spyOn(api.settings, 'getTransactionDefaults').mockResolvedValue({ defaultBankAccountId: 2, defaultCreditCardId: 5 })
    const create = vi.spyOn(api.installments, 'create').mockRejectedValue(new Error('network interrupted'))
    const { wrapper, router } = await mountApp('/dashboard')

    await requestQuickEntry(router, 'withdrawal')
    await flush()
    expect(dialogs()[0].querySelector('select')!.value).toBe('2')
    await cancelDialog()

    await requestQuickEntry(router, 'creditCard')
    await flush()
    const dialog = dialogs()[0]
    expect(dialog.querySelector('select')!.value).toBe('5')
    const amount = dialog.querySelector<HTMLInputElement>('input[type="number"]')!
    amount.value = '300'
    amount.dispatchEvent(new Event('input', { bubbles: true }))
    const description = dialog.querySelector<HTMLInputElement>('#credit-card-transaction-description')!
    description.value = '快速入口消費'
    description.dispatchEvent(new Event('input', { bubbles: true }))
    await flush()
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flush()
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flush()

    expect(create).toHaveBeenCalledTimes(2)
    expect(new Set(create.mock.calls.map(call => call[1])).size).toBe(1)
    expect(create.mock.calls[0][0]).toMatchObject({ cardId: 5, totalAmount: 300 })
    wrapper.unmount()
  })

  it.each([
    ['withdrawal', '/withdrawals', '新增提款與轉帳'],
    ['creditCard', '/installments', '新增信用卡交易'],
  ] as const)('opens the existing %s create flow on its own page', async (kind, path, title) => {
    mockApis()
    const { wrapper, router } = await mountApp('/dashboard')

    await requestQuickEntry(router, kind)
    await flush()
    expect(router.currentRoute.value.path).toBe(path)
    expect(dialogs()).toHaveLength(1)
    expect(dialogs()[0].querySelector('h2')?.textContent).toBe(title)
    // 快速入口預設 ATM 提款，網路匯款需使用者明確切換。
    if (kind === 'withdrawal') expect(dialogs()[0].querySelector<HTMLInputElement>('input[type="radio"][value="Atm"]')?.checked).toBe(true)
    wrapper.unmount()
  })
})
