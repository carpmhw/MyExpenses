import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref } from 'vue'
import { api } from '../../src/api'
import ChartFigure from '../../src/components/ui/ChartFigure.vue'
import ExpensesPage from '../../src/pages/expenses/index.vue'
import { useToast } from '../../src/composables/useToast'
import { useAuth } from '../../src/composables/useAuth'
import {
  AMOUNT_EDIT_BLOCKED_MESSAGE,
  MASKED_AMOUNT,
  amountsHidden,
  toggleAmountsHidden,
  useAmountEditorLock,
} from '../../src/composables/usePrivacyMode'
import { formatCurrency, formatMoney } from '../../src/utils/format'
import { createTestRouter } from '../support/render'

/** 讓 mock 回應與畫面更新完成後再斷言。 */
async function flush(): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0))
  await nextTick()
}

const transaction = {
  id: 1, type: 'Expense' as const, amount: 987654.32, date: '2026-12-01', description: '獨特金額', notes: null,
  categoryId: 1, paymentMethodId: null, createdAt: '2026-12-01T00:00:00Z',
  category: { id: 1, name: '餐飲', type: 'Expense' as const, icon: '', color: '', sortOrder: 1 }, paymentMethod: null,
}

/** 掛載交易頁並提供可觀察的 toast。 */
async function mountExpenses() {
  vi.spyOn(api.transactions, 'list').mockResolvedValue({
    items: [transaction], total: 1, page: 1, pageSize: 15,
    summary: { totalAmount: 987654.32, totalIncome: 0, totalExpense: 987654.32, count: 1, dailyAverage: 0, maxAmount: 987654.32 },
  })
  vi.spyOn(api.categories, 'list').mockResolvedValue({ items: [transaction.category], total: 1, page: 1, pageSize: 999 })
  vi.spyOn(api.paymentMethods, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 999 })
  const toast = { success: vi.fn(), error: vi.fn(), info: vi.fn() }
  const wrapper = mount(ExpensesPage, { attachTo: document.body, global: { plugins: [createTestRouter()], provide: { toast } } })
  await flush()
  await flush()
  return { wrapper, toast }
}

describe('amount privacy mode', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('masks every shared money format without changing the source value', () => {
    const amount = 987654.32
    toggleAmountsHidden()
    expect(formatMoney(amount)).toBe(MASKED_AMOUNT)
    expect(formatCurrency(amount, 'USD')).toBe(MASKED_AMOUNT)
    expect(formatCurrency(null, 'TWD')).toBe('不可用')
    expect(amount).toBe(987654.32)
    toggleAmountsHidden()
    expect(formatMoney(amount)).toBe('NT$ 987,654.32')
  })

  it('unmounts charts and their data tables while hidden', async () => {
    const wrapper = mount(ChartFigure, {
      props: { label: '支出類別分布', data: { labels: ['餐飲'], datasets: [{ data: [987654.32] }] } },
      slots: { default: '<canvas data-testid="chart" />' },
    })
    expect(wrapper.find('[data-testid="chart"]').exists()).toBe(true)
    toggleAmountsHidden()
    await nextTick()
    expect(wrapper.find('[data-testid="chart"]').exists()).toBe(false)
    expect(wrapper.find('table').exists()).toBe(false)
    expect(wrapper.text()).toContain('支出類別分布：金額已隱藏')
    expect(wrapper.html()).not.toContain('987')
  })

  it('re-renders page amounts, summaries and accessible names when toggled', async () => {
    const { wrapper } = await mountExpenses()
    expect(wrapper.text()).toContain('NT$ 987,654.32')
    toggleAmountsHidden()
    await nextTick()
    expect(wrapper.html()).not.toMatch(/987[,.]?654/)
    expect(wrapper.text()).toContain(MASKED_AMOUNT)
    toggleAmountsHidden()
    await nextTick()
    expect(wrapper.text()).toContain('NT$ 987,654.32')
  })

  it('refuses to open an amount form while hidden and writes nothing', async () => {
    const create = vi.spyOn(api.transactions, 'create')
    const { wrapper, toast } = await mountExpenses()
    toggleAmountsHidden()
    await wrapper.findAll('button').find(button => button.text().startsWith('+ '))!.trigger('click')
    await flush()
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    expect(toast.error).toHaveBeenCalledWith(AMOUNT_EDIT_BLOCKED_MESSAGE)
    await wrapper.get('button[aria-label="編輯 2026-12-01 獨特金額"]').trigger('click')
    await wrapper.get('button[aria-label="複製 2026-12-01 獨特金額"]').trigger('click')
    await flush()
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    expect(create).not.toHaveBeenCalled()
  })

  it('keeps an open amount draft by refusing to switch until it is finished or cancelled', async () => {
    const { wrapper } = await mountExpenses()
    await wrapper.findAll('button').find(button => button.text().startsWith('+ '))!.trigger('click')
    await flush()
    const amount = document.body.querySelector<HTMLInputElement>('#transaction-amount')!
    amount.value = '321'
    amount.dispatchEvent(new Event('input'))

    expect(toggleAmountsHidden()).toBe('blocked-by-editor')
    expect(amountsHidden.value).toBe(false)
    expect(document.body.querySelector<HTMLInputElement>('#transaction-amount')!.value).toBe('321')

    ;[...document.body.querySelectorAll('button')].find(button => button.textContent?.trim() === '取消')!.click()
    await flush()
    expect(toggleAmountsHidden()).toBe('toggled')
    expect(amountsHidden.value).toBe(true)
    wrapper.unmount()
  })

  it('releases an editor lock when its owner unmounts', () => {
    const open = ref(true)
    const wrapper = mount(defineComponent({ setup() { useAmountEditorLock(open); return () => h('div') } }))
    expect(toggleAmountsHidden()).toBe('blocked-by-editor')
    wrapper.unmount()
    expect(toggleAmountsHidden()).toBe('toggled')
  })

  it('persists for the session across reloads and clears on logout', async () => {
    toggleAmountsHidden()
    expect(sessionStorage.getItem('myexpenses.amountsHidden')).toBe('true')
    await useAuth().logout().catch(() => undefined)
    expect(amountsHidden.value).toBe(false)
    expect(sessionStorage.getItem('myexpenses.amountsHidden')).toBeNull()
  })

  it('clears existing notifications on request', () => {
    const toast = useToast()
    toast.success('已儲存 NT$ 987,654.32')
    toast.clear()
    expect(toast.toasts.value).toHaveLength(0)
  })
})
