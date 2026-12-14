import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import { api } from '../../src/api'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import type { Installment, UnpaidPaymentGroup, UnpaidPaymentGroupsResponse } from '../../src/types'

const card = { id: 5, bankName: '測試銀行', lastFourDigits: '5555', cardNetwork: 'Visa', statementDay: 1, dueDay: 15, creditLimit: 1000, notes: null, createdAt: '', updatedAt: '' }
const otherCard = { ...card, id: 6, bankName: '另一銀行', lastFourDigits: '6666' }

/** 建立指定卡片與最早截止日的未繳群組；截止日為 null 表示未定期限。 */
function group(cardId: number, earliestDueDate: string | null, amount: number, count = 1): UnpaidPaymentGroup {
  const source = cardId === card.id ? card : otherCard
  return {
    cardId,
    cardBankName: source.bankName,
    cardLastFourDigits: source.lastFourDigits,
    dueMonth: earliestDueDate?.slice(0, 7) ?? null,
    earliestDueDate,
    count,
    amount,
  }
}

/** 後端已排序的完整彙總：最早截止日升冪，未定期限排最後。 */
function groupsResponse(): UnpaidPaymentGroupsResponse {
  const items = [
    group(5, '2026-02-26', 100),
    group(5, '2026-02-27', 200, 2),
    group(6, '2026-03-02', 300),
    group(5, '2026-03-03', 400),
    group(6, null, 50),
  ]
  return { items, groupCount: items.length, paymentCount: 6, totalAmount: 1050 }
}

const installment: Installment = {
  id: 7,
  transactionId: null,
  cardId: 5,
  card,
  totalAmount: 300,
  periods: 3,
  perPeriod: 100,
  remainingPeriods: 2,
  status: 'Active',
  purchaseDate: '2026-02-01',
  createdAt: '2026-02-01T00:00:00Z',
  description: '耳機',
  transaction: null,
  payments: [
    { id: 71, installmentId: 7, period: 1, amount: 100, paidDate: '2026-02-15', dueDate: '2026-02-15', isPaid: true },
    { id: 72, installmentId: 7, period: 2, amount: 100, paidDate: null, dueDate: '2026-03-15', isPaid: false },
    { id: 73, installmentId: 7, period: 3, amount: 100, paidDate: null, dueDate: '2026-04-15', isPaid: false },
  ],
}

/** 讓路由、mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入信用卡交易頁的回應。 */
function mockPage(scheduled: Installment = installment) {
  vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [card, otherCard], total: 2, page: 1, pageSize: 100 })
  const unpaidGroups = vi.spyOn(api.installments, 'unpaidGroups').mockResolvedValue(groupsResponse())
  const unpaidItems = vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue({
    cardId: 5,
    dueMonth: '2026-02',
    count: 2,
    totalAmount: 200,
    items: [
      { paymentId: 81, installmentId: 7, period: 2, periods: 3, amount: 100, dueDate: '2026-02-27', description: '耳機', purchaseDate: '2025-12-01', transactionId: null, cardId: 5 },
      { paymentId: 82, installmentId: 8, period: 1, periods: 1, amount: 100, dueDate: '2026-02-27', description: '晚餐', purchaseDate: '2026-01-20', transactionId: 3, cardId: 5 },
    ],
  })
  const list = vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [scheduled], total: 1, page: 1, pageSize: 15, summary: { totalCount: 1, activeCount: 1, dueAmount: 100, duePaymentCount: 1 } })
  const get = vi.spyOn(api.installments, 'get').mockResolvedValue(scheduled)
  const markPayment = vi.spyOn(api.installments, 'markPayment').mockResolvedValue(scheduled)
  return { list, get, markPayment, unpaidGroups, unpaidItems }
}

/** 在指定網址掛載信用卡交易頁；提款頁以空元件代表繳款入口的目的地。 */
async function mountAt(url: string) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/installments', component: InstallmentsPage },
      { path: '/withdrawals', component: { template: '<div />' } },
    ],
  })
  await router.push(url)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    attachTo: document.body,
    global: { plugins: [router], provide: { toast: { success: vi.fn(), error: vi.fn() } } },
  })
  await flush()
  return { wrapper, router }
}

/** 以可見文字取得 document 內的按鈕（含 Modal portal）。 */
function bodyButton(label: string): HTMLButtonElement {
  return [...document.body.querySelectorAll('button')].find(button => button.textContent?.trim() === label) as HTMLButtonElement
}

/** 讀出未繳應付款表格的每一列文字。 */
function groupRows(wrapper: Awaited<ReturnType<typeof mountAt>>['wrapper']): string[] {
  return wrapper.get('section[aria-labelledby="unpaid-groups-title"]').findAll('tbody tr').map(row => row.text())
}

describe('unpaid payment groups and same-card query', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-02-27T04:00:00Z'))
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('lists card-month groups by earliest due date with boundary status, an undated group last and the complete total', async () => {
    mockPage()
    const { wrapper } = await mountAt('/installments')

    const rows = groupRows(wrapper)
    expect(rows).toHaveLength(5)
    expect(rows[0]).toContain('已逾期 1 天')
    expect(rows[1]).toContain('今日到期')
    expect(rows[1]).toContain('NT$ 200')
    expect(rows[2]).toContain('即將到期（剩餘 3 天）')
    expect(rows[3]).toContain('剩餘 4 天')
    expect(rows[4]).toContain('未定期限')
    expect(rows[4]).not.toContain('繳款')
    const section = wrapper.get('section[aria-labelledby="unpaid-groups-title"]')
    expect(section.text()).toContain('非銀行正式帳單')
    expect(section.text()).toContain('5 組')
    expect(section.text()).toContain('未繳總額 NT$ 1,050')
    wrapper.unmount()
  })

  it('filters groups by the chosen card', async () => {
    const { unpaidGroups } = mockPage()
    const { wrapper } = await mountAt('/installments')
    await wrapper.findAll('select').find(select => select.find('option[value="6"]').exists())!.setValue('6')
    await flush()
    expect(unpaidGroups).toHaveBeenLastCalledWith({ cardId: 6 }, expect.anything())
    wrapper.unmount()
  })

  it('shows the empty state only after a successful empty query and an error with retry otherwise', async () => {
    mockPage()
    const unpaidGroups = vi.mocked(api.installments.unpaidGroups)
      .mockReset()
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce({ items: [], groupCount: 0, paymentCount: 0, totalAmount: 0 })
    const { wrapper } = await mountAt('/installments')
    const section = () => wrapper.get('section[aria-labelledby="unpaid-groups-title"]')

    expect(section().text()).not.toContain('目前無未繳應付款')
    await section().findAll('button').find(button => button.text() === '重試')!.trigger('click')
    await flush()

    expect(unpaidGroups).toHaveBeenCalledTimes(2)
    expect(section().text()).toContain('目前無未繳應付款')
    wrapper.unmount()
  })

  it('opens the whole card-month detail including earlier purchases and links to the schedule', async () => {
    const { unpaidItems, get } = mockPage()
    const { wrapper } = await mountAt('/installments')

    await wrapper.get('button[aria-label="查看 測試銀行 (5555) 2026-02 的應繳明細"]').trigger('click')
    await flush()
    expect(unpaidItems).toHaveBeenCalledWith({ cardId: 5, dueMonth: '2026-02' }, expect.anything())
    const dialogText = document.body.querySelector('[role="dialog"]')!.textContent!
    expect(dialogText).toContain('2025/12/01')
    expect(dialogText).toContain('第 2/3 期')
    expect(dialogText).toContain('共 2 筆')

    document.body.querySelector<HTMLButtonElement>('button[aria-label="查看 耳機 的付款時程"]')!.click()
    await flush()
    expect(get).toHaveBeenCalledWith(7, expect.anything())
    wrapper.unmount()
  })

  it('starts a card payment for the chosen card and month', async () => {
    mockPage()
    const { wrapper, router } = await mountAt('/installments')

    await wrapper.get('button[aria-label="繳納 測試銀行 (5555) 2026-02 卡費"]').trigger('click')
    await flush()

    expect(router.currentRoute.value.path).toBe('/withdrawals')
    wrapper.unmount()
  })

  it('keeps old same-card links as a plain card filter without claiming bill details', async () => {
    const { list } = mockPage()
    const { wrapper } = await mountAt('/installments?cardId=5&view=same-card')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ cardId: 5 })
    expect(wrapper.text()).toContain('同卡交易查詢，非應繳明細')
    await wrapper.findAll('select').find(select => select.find('option[value="6"]').exists())!.setValue('6')
    await flush()
    expect(wrapper.text()).not.toContain('同卡交易查詢，非應繳明細')
    wrapper.unmount()
  })

  it('shows card, item, period, amount and target status before changing one payment, and cancel writes nothing', async () => {
    const { markPayment, unpaidGroups } = mockPage()
    const { wrapper } = await mountAt('/installments')
    await wrapper.get('button[aria-label="檢視 耳機 的付款時程"]').trigger('click')
    await flush()

    bodyButton('標記已繳').click()
    await flush()
    const details = document.body.querySelector('[data-testid="payment-confirm-details"]')!.textContent
    expect(details).toContain('測試銀行 (5555)')
    expect(details).toContain('耳機')
    expect(details).toContain('第 2 期 / 共 3 期')
    expect(details).toContain('NT$ 100')
    expect(details).toContain('變更為已繳')
    expect(document.body.textContent).toContain('不會扣除銀行餘額')
    bodyButton('取消').click()
    await flush()
    expect(markPayment).not.toHaveBeenCalled()

    const groupCalls = unpaidGroups.mock.calls.length
    bodyButton('標記已繳').click()
    await flush()
    bodyButton('確認').click()
    await flush()
    expect(markPayment).toHaveBeenCalledWith(7, 72, { isPaid: true, paidDate: '2026-02-27' })
    expect(unpaidGroups.mock.calls.length).toBeGreaterThan(groupCalls)

    bodyButton('取消已繳').click()
    await flush()
    expect(document.body.querySelector('[data-testid="payment-confirm-details"]')!.textContent).toContain('第 1 期 / 共 3 期')
    expect(document.body.querySelector('[data-testid="payment-confirm-details"]')!.textContent).toContain('變更為未繳')
    bodyButton('確認').click()
    await flush()
    expect(markPayment).toHaveBeenLastCalledWith(7, 71, { isPaid: false })
    wrapper.unmount()
  })

  it('labels transfer-settled payments and guides to the transfer record instead of manual cancel', async () => {
    const linked: Installment = {
      ...installment,
      payments: [
        { ...installment.payments[0]!, linkedWithdrawalId: 31, paidDate: '2026-02-10' },
        ...installment.payments.slice(1),
      ],
    }
    const { markPayment } = mockPage(linked)
    const { wrapper } = await mountAt('/installments')
    await wrapper.get('button[aria-label="檢視 耳機 的付款時程"]').trigger('click')
    await flush()

    expect(document.body.textContent).toContain('匯款已繳')
    expect(bodyButton('取消已繳')).toBeUndefined()
    const link = [...document.body.querySelectorAll('a')].find(anchor => anchor.textContent?.includes('查看匯款紀錄'))!
    expect(link.getAttribute('href')).toContain('/withdrawals?kind=CardTransfer&cardId=5')
    expect(markPayment).not.toHaveBeenCalled()
    wrapper.unmount()
  })
})
