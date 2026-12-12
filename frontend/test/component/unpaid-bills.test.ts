import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { RouterView, createMemoryHistory, createRouter } from 'vue-router'
import { api } from '../../src/api'
import InstallmentsPage from '../../src/pages/installments/index.vue'
import type { CreditCardBill, Installment } from '../../src/types'

const card = { id: 5, bankName: '測試銀行', lastFourDigits: '5555', cardNetwork: 'Visa', statementDay: 1, dueDay: 15, creditLimit: 1000, notes: null, createdAt: '', updatedAt: '' }
const otherCard = { ...card, id: 6, bankName: '另一銀行', lastFourDigits: '6666' }

/** 建立指定卡片與截止日的未繳帳單。 */
function bill(id: number, dueDate: string, totalAmount: number, billCard = card): CreditCardBill {
  return { id, cardId: billCard.id, period: '2026-02', totalAmount, paidAmount: 0, dueDate, isPaid: false, card: billCard }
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

/** 種入信用卡交易頁的回應，帳單順序刻意打亂。 */
function mockPage() {
  vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [card, otherCard], total: 2, page: 1, pageSize: 100 })
  vi.spyOn(api.creditCardBills, 'list').mockResolvedValue([
    bill(1, '2026-03-03', 400),
    bill(2, '2026-02-26', 100),
    bill(3, '2026-03-02', 300, otherCard),
    bill(4, '2026-02-27', 200),
  ])
  const list = vi.spyOn(api.installments, 'list').mockResolvedValue({ items: [installment], total: 1, page: 1, pageSize: 15, summary: { totalCount: 1, activeCount: 1, dueAmount: 100, duePaymentCount: 1 } })
  const get = vi.spyOn(api.installments, 'get').mockResolvedValue(installment)
  const markPayment = vi.spyOn(api.installments, 'markPayment').mockResolvedValue(installment)
  return { list, get, markPayment }
}

/** 在指定網址掛載信用卡交易頁。 */
async function mountAt(url: string) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/installments', component: InstallmentsPage }] })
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

describe('unpaid bills and same-card query', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-02-27T04:00:00Z'))
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('orders unpaid bills by due date with text status at the boundaries and keeps the unpaid total', async () => {
    mockPage()
    const { wrapper } = await mountAt('/installments')

    const rows = wrapper.findAll('tbody tr').filter(row => row.text().includes('2026-02'))
    const billRows = rows.slice(0, 4).map(row => row.text())
    expect(billRows[0]).toContain('已逾期 1 天')
    expect(billRows[1]).toContain('今日到期')
    expect(billRows[2]).toContain('即將到期（剩餘 3 天）')
    expect(billRows[3]).toContain('剩餘 4 天')
    expect(wrapper.text()).toContain('未繳總額 NT$ 1,000')
    wrapper.unmount()
  })

  it('opens same-card transactions with only the card, default dates, cleared status and page one, and back restores', async () => {
    const { list } = mockPage()
    const { wrapper, router } = await mountAt('/installments?status=PaidOff&startDate=2026-01-01&endDate=2026-01-31&page=2')
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ status: 'PaidOff', page: 2 })

    await wrapper.get('button[aria-label="查看 測試銀行 (5555) 的同卡交易"]').trigger('click')
    await flush()
    expect(router.currentRoute.value.query).toMatchObject({ cardId: '5', view: 'same-card', startDate: '2026-02-01', endDate: '2026-02-28' })
    expect(list.mock.calls.at(-1)?.[0]).toEqual({ page: 1, pageSize: 15, cardId: 5, dateStart: '2026-02-01', dateEnd: '2026-02-28' })
    const notice = wrapper.get('[role="status"]')
    expect(notice.text()).toContain('同卡交易，非本期帳單明細')
    expect(notice.text()).toContain('測試銀行 (5555) 於 2026-02-01 ~ 2026-02-28')
    expect((wrapper.get('#installment-start-date').element as HTMLInputElement).value).toBe('2026-02-01')

    await wrapper.get('button[aria-label="檢視 耳機 的付款時程"]').trigger('click')
    await flush()
    expect(api.installments.get).toHaveBeenCalledWith(7, expect.anything())
    bodyButton('關閉')?.click()
    document.body.querySelector<HTMLButtonElement>('button[aria-label="關閉"]')?.click()
    await flush()

    router.back()
    await flush()
    expect(router.currentRoute.value.query).toMatchObject({ status: 'PaidOff', page: '2' })
    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ status: 'PaidOff', page: 2, dateStart: '2026-01-01' })
    expect(wrapper.text()).not.toContain('同卡交易，非本期帳單明細')
    wrapper.unmount()
  })

  it('drops the same-card notice when another card is chosen', async () => {
    mockPage()
    const { wrapper } = await mountAt('/installments?cardId=5&view=same-card')
    expect(wrapper.text()).toContain('同卡交易，非本期帳單明細')
    await wrapper.findAll('select').find(select => select.find('option[value="6"]').exists())!.setValue('6')
    await flush()
    expect(wrapper.text()).not.toContain('同卡交易，非本期帳單明細')
    wrapper.unmount()
  })

  it('shows card, item, period, amount and target status before changing one payment, and cancel writes nothing', async () => {
    const { markPayment } = mockPage()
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
    expect(document.body.textContent).toContain('只變更這一期，不會連動整張帳單')
    bodyButton('取消').click()
    await flush()
    expect(markPayment).not.toHaveBeenCalled()

    bodyButton('標記已繳').click()
    await flush()
    bodyButton('確認').click()
    await flush()
    expect(markPayment).toHaveBeenCalledWith(7, 72, { isPaid: true, paidDate: '2026-02-27' })

    bodyButton('取消已繳').click()
    await flush()
    expect(document.body.querySelector('[data-testid="payment-confirm-details"]')!.textContent).toContain('第 1 期 / 共 3 期')
    expect(document.body.querySelector('[data-testid="payment-confirm-details"]')!.textContent).toContain('變更為未繳')
    bodyButton('確認').click()
    await flush()
    expect(markPayment).toHaveBeenLastCalledWith(7, 71, { isPaid: false })
    wrapper.unmount()
  })
})
