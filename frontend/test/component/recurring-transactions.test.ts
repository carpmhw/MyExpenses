import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { ApiError, api } from '../../src/api'
import RecurringPage from '../../src/pages/recurring/index.vue'
import { clearPrivacyMode, toggleAmountsHidden } from '../../src/composables/usePrivacyMode'
import type { RecurringPendingItem, RecurringPendingPage, RecurringRule } from '../../src/types'
import { formatMoney } from '../../src/utils/format'

const food = { id: 1, name: '娛樂', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }
const other = { id: 3, name: '串流', type: 'Expense' as const, icon: '', color: '', sortOrder: 2 }
const cash = { id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 1, color: '' }
const valid = { category: 'Valid', paymentMethod: 'Valid', card: 'Unset' } as const

/** 建立規則資料；未覆寫的欄位為每月訂閱。 */
function rule(overrides: Partial<RecurringRule> = {}): RecurringRule {
  return {
    id: 1, kind: 'Expense', categoryId: 1, paymentMethodId: 11, cardId: null, notes: null, isSubscription: true,
    startDate: '2025-11-15', intervalUnit: 'Month', intervalCount: 1, endDate: null, terminatedOn: null, status: 'Active',
    amount: 100, description: '影音', scheduledChange: { effectiveFrom: '2026-03-11', amount: 130, description: '影音' },
    references: valid, pendingCount: 2, nextDueDate: '2026-03-15',
    annualEstimate: { year: 2026, plannedAmount: 1400, plannedCount: 11, basis: [{ amount: 100, count: 1 }, { amount: 130, count: 10 }], actualAmount: 105, actualCount: 1 },
    createdAt: '', updatedAt: '', ...overrides,
  }
}

/** 建立一期待辦。 */
function pendingItem(overrides: Partial<RecurringPendingItem> = {}): RecurringPendingItem {
  return {
    ruleId: 1, dueDate: '2026-02-15', kind: 'Expense', isSubscription: true, amount: 100, description: '影音',
    categoryId: 1, paymentMethodId: 11, cardId: null, notes: '家庭方案', references: valid, ...overrides,
  }
}

function page(items: RecurringPendingItem[]): RecurringPendingPage {
  return { items, total: items.length, page: 1, pageSize: 20 }
}

/** 讓 mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 4; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 種入頁面需要的查詢；回傳可覆寫的 spy。 */
function mockApis(rules: RecurringRule[] = [rule()], items: RecurringPendingItem[] = []) {
  vi.spyOn(api.categories, 'all').mockResolvedValue([food, other])
  vi.spyOn(api.paymentMethods, 'all').mockResolvedValue([cash])
  vi.spyOn(api.creditCards, 'all').mockResolvedValue([])
  vi.spyOn(api.recurringTransactions, 'history').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 20 })
  return {
    list: vi.spyOn(api.recurringTransactions, 'list').mockResolvedValue(rules),
    pending: vi.spyOn(api.recurringTransactions, 'pending').mockResolvedValue(page(items)),
    preview: vi.spyOn(api.recurringTransactions, 'preview'),
    create: vi.spyOn(api.recurringTransactions, 'create'),
    confirm: vi.spyOn(api.recurringTransactions, 'confirm'),
  }
}

/** 掛載頁面並提供 toast。 */
async function mountPage() {
  const toast = { success: vi.fn(), error: vi.fn() }
  const wrapper = mount(RecurringPage, { attachTo: document.body, global: { provide: { toast } } })
  await flush()
  return { wrapper, toast }
}

/** 取得最上層對話框。 */
function top(): HTMLElement {
  return [...document.body.querySelectorAll<HTMLElement>('[role="dialog"], [role="alertdialog"]')].at(-1)!
}

function button(label: string, root: HTMLElement = document.body): HTMLButtonElement {
  return [...root.querySelectorAll('button')].find(item => item.textContent?.trim() === label || item.getAttribute('aria-label') === label) as HTMLButtonElement
}

/** 以會冒泡的事件模擬使用者輸入。 */
function fill(id: string, value: string): void {
  const input = top().querySelector<HTMLInputElement | HTMLSelectElement>(`#${id}`)!
  input.value = value
  input.dispatchEvent(new Event('input', { bubbles: true }))
  input.dispatchEvent(new Event('change', { bubbles: true }))
}

describe('recurring transactions page', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    clearPrivacyMode()
    document.body.innerHTML = ''
  })

  it('shows next renewal, the annual estimate basis and actual entries separately', async () => {
    mockApis()
    const { wrapper } = await mountPage()

    const subscriptions = document.body.querySelector('[aria-label="訂閱清單"]')!.textContent!
    expect(subscriptions).toContain('下次續訂 2026/03/15')
    expect(subscriptions).toContain('2 筆待確認')
    expect(subscriptions).toContain(`2026 年預估 ${formatMoney(1400)}`)
    expect(subscriptions).toContain(`${formatMoney(100)} × 1 期、${formatMoney(130)} × 10 期`)
    expect(subscriptions).toContain(`實際已入帳 ${formatMoney(105)}（1 筆）`)
    expect(document.body.textContent).toContain(`2026/03/11 起改為 ${formatMoney(130)}`)
    wrapper.unmount()
  })

  it('previews back-dated pending items before creating the rule', async () => {
    const { preview, create } = mockApis([])
    preview.mockResolvedValue({ pendingCount: 3, firstPendingDate: '2025-12-31', nextDueDate: '2026-03-31' })
    create.mockResolvedValue(rule({ id: 2 }))
    const { wrapper, toast } = await mountPage()

    button('+ 新增規則').click()
    await flush()
    fill('recurring-amount', '390')
    fill('recurring-description', '健身房')
    fill('recurring-category', '1')
    fill('recurring-start-date', '2025-12-31')
    button('下一步', top()).click()
    await flush()

    expect(preview).toHaveBeenCalledTimes(1)
    expect(preview.mock.calls[0][0]).toMatchObject({ kind: 'Expense', amount: 390, description: '健身房', categoryId: 1, startDate: '2025-12-31', intervalUnit: 'Month', intervalCount: 1, endDate: null })
    expect(create).not.toHaveBeenCalled()
    const summary = top().querySelector('[data-testid="recurring-preview"]')!.textContent!
    expect(summary).toContain('3 筆待確認')
    expect(summary).toContain('最早 2025/12/31')
    expect(summary).toContain('下一次日期：2026/03/31')

    button('返回修改', top()).click()
    await flush()
    expect(top().querySelector<HTMLInputElement>('#recurring-description')!.value).toBe('健身房')
    button('下一步', top()).click()
    await flush()
    button('建立規則', top()).click()
    await flush()

    expect(create).toHaveBeenCalledTimes(1)
    expect(create.mock.calls[0][0]).toEqual(preview.mock.calls[1][0])
    expect(toast.success).toHaveBeenCalledWith('規則已建立')
    wrapper.unmount()
  })

  it('masks amounts and blocks amount editors while privacy mode is on', async () => {
    mockApis([rule()], [pendingItem()])
    toggleAmountsHidden()
    const { wrapper, toast } = await mountPage()

    expect(document.body.textContent).not.toContain('1,400')
    expect(document.body.textContent).not.toContain('NT$ 100')
    button('+ 新增規則').click()
    button('確認 影音 2026-02-15').click()
    await flush()

    expect(toast.error).toHaveBeenCalledTimes(2)
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    wrapper.unmount()
  })

  it('shows a retryable error when pending items fail to load', async () => {
    const { pending } = mockApis()
    pending.mockRejectedValueOnce(new ApiError({ status: 500, userMessage: '伺服器錯誤' }))
    const { wrapper } = await mountPage()

    expect(document.body.textContent).toContain('待確認項目載入失敗，請重試。')
    pending.mockResolvedValue(page([pendingItem()]))
    button('重試', document.body.querySelector<HTMLElement>('[aria-labelledby="recurring-pending-heading"]')!).click()
    await flush()

    expect(document.body.textContent).toContain('共 1 筆')
    wrapper.unmount()
  })

  it('requires reselecting an invalid reference and retries an uncertain confirm with the same key', async () => {
    const { confirm, pending } = mockApis([rule()], [pendingItem({ categoryId: 9, references: { ...valid, category: 'Invalid' } })])
    confirm
      .mockRejectedValueOnce(new TypeError('network'))
      .mockResolvedValueOnce({ ruleId: 1, dueDate: '2026-02-15', status: 'Confirmed', transactionId: 7, installmentId: null, replayed: true })
    const { wrapper, toast } = await mountPage()

    button('確認 影音 2026-02-15').click()
    await flush()
    expect(top().textContent).toContain('類別已失效或未選擇，請重新選擇')
    button('確認入帳', top()).click()
    await flush()
    expect(confirm).not.toHaveBeenCalled()

    fill('confirm-category', '3')
    fill('confirm-amount', '120')
    button('確認入帳', top()).click()
    await flush()
    expect(top().textContent).toContain('無法確認是否已入帳')
    expect(top().querySelector<HTMLInputElement>('#confirm-amount')!.disabled).toBe(true)

    pending.mockResolvedValue(page([]))
    button('以相同內容重試', top()).click()
    await flush()

    expect(confirm).toHaveBeenCalledTimes(2)
    expect(confirm.mock.calls[0][2]).toEqual({ amount: 120, date: '2026-02-15', description: '影音', categoryId: 3, paymentMethodId: 11, cardId: null, notes: '家庭方案' })
    expect(confirm.mock.calls[1][2]).toEqual(confirm.mock.calls[0][2])
    expect(confirm.mock.calls[1][3]).toBe(confirm.mock.calls[0][3])
    expect(toast.success).toHaveBeenCalledWith('已記帳')
    expect(document.body.textContent).toContain('目前沒有待確認的項目。')
    wrapper.unmount()
  })
})
