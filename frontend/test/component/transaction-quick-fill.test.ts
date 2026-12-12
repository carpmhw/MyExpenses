import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import { nextTick } from 'vue'
import TransactionForm from '../../src/components/transactions/TransactionForm.vue'
import { recordTransactionUsage } from '../../src/composables/useTransactionShortcuts'
import type { Category, PaymentMethod } from '../../src/types'
import type { TransactionFormValues } from '../../src/utils/transactionForm'

const categories: Category[] = [
  { id: 1, name: '餐飲', type: 'Expense', icon: '', color: '', sortOrder: 1 },
  { id: 2, name: '交通', type: 'Expense', icon: '', color: '', sortOrder: 2 },
  { id: 3, name: '購物', type: 'Expense', icon: '', color: '', sortOrder: 3 },
  { id: 4, name: '娛樂', type: 'Expense', icon: '', color: '', sortOrder: 4 },
  { id: 5, name: '醫療', type: 'Expense', icon: '', color: '', sortOrder: 5 },
  { id: 9, name: '薪資', type: 'Income', icon: '', color: '', sortOrder: 9 },
]
const paymentMethods: PaymentMethod[] = [
  { id: 10, name: '信用卡', systemCode: 'credit-card', icon: '', sortOrder: 1, color: '' },
  { id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 2, color: '' },
  { id: 12, name: '悠遊卡', icon: '', sortOrder: 3, color: '' },
]

/** 等待表單 watch 與 nextTick 焦點更新完成。 */
async function settle(): Promise<void> {
  await nextTick()
  await nextTick()
}

/** 建立新增表單的初始值，可覆寫部分欄位。 */
function draft(overrides: Partial<TransactionFormValues> = {}): TransactionFormValues {
  return { type: 'Expense', amount: 0, date: '2026-12-12', categoryId: 1, description: '', notes: '', paymentMethodId: null, ...overrides }
}

/** 掛載新增模式的交易表單。 */
async function mountForm(props: Record<string, unknown> = {}) {
  const wrapper = mount(TransactionForm, {
    attachTo: document.body,
    props: { initialValue: draft(), categories, paymentMethods, ...props },
  })
  await settle()
  return wrapper
}

/** 取得指定群組內捷徑按鈕的文字。 */
function shortcutLabels(wrapper: Awaited<ReturnType<typeof mountForm>>, group: string): string[] {
  return wrapper.get(`[role="group"][aria-label="${group}"]`).findAll('button').map(button => button.text())
}

describe('transaction quick fill', () => {
  afterEach(() => {
    document.body.innerHTML = ''
  })

  it('offers the first four compatible options as shortcuts while keeping the full menus', async () => {
    const wrapper = await mountForm()

    expect(shortcutLabels(wrapper, '常用類別')).toEqual(['餐飲', '交通', '購物', '娛樂'])
    expect(shortcutLabels(wrapper, '常用支付方式')).toEqual(['現金', '悠遊卡'])
    expect(wrapper.findAll('#transaction-category option').map(option => option.text())).toContain('醫療')

    await wrapper.get('[aria-label="常用類別"] button:nth-child(2)').trigger('click')
    expect((wrapper.get('#transaction-category').element as HTMLSelectElement).value).toBe('2')
    expect(wrapper.get('[aria-label="常用類別"] button:nth-child(2)').attributes('aria-pressed')).toBe('true')
    await wrapper.get('[aria-label="常用支付方式"] button:nth-child(2)').trigger('click')
    expect((wrapper.get('#transaction-payment-method').element as HTMLSelectElement).value).toBe('12')
    wrapper.unmount()
  })

  it('puts recently used compatible options first and drops incompatible ones', async () => {
    recordTransactionUsage({ categoryId: 5, paymentMethodId: 12 })
    recordTransactionUsage({ categoryId: 9, paymentMethodId: 10 })
    const wrapper = await mountForm()

    expect(shortcutLabels(wrapper, '常用類別')).toEqual(['醫療', '餐飲', '交通', '購物'])
    expect(shortcutLabels(wrapper, '常用支付方式')).toEqual(['悠遊卡', '現金'])
    wrapper.unmount()
  })

  it('switches between expense and income, clearing only incompatible selections', async () => {
    const wrapper = await mountForm({ initialValue: draft({ amount: 120, description: '午餐', paymentMethodId: 11 }) })

    await wrapper.get('#transaction-type-income').setValue(true)
    expect((wrapper.get('#transaction-category').element as HTMLSelectElement).value).toBe('')
    expect((wrapper.get('#transaction-payment-method').element as HTMLSelectElement).value).toBe('11')
    expect((wrapper.get('#transaction-amount').element as HTMLInputElement).value).toBe('120')
    expect(shortcutLabels(wrapper, '常用類別')).toEqual(['薪資'])
    wrapper.unmount()
  })

  it('collapses empty notes behind a disclosure and expands non-empty notes', async () => {
    const wrapper = await mountForm()
    const toggle = wrapper.get('button[aria-controls="transaction-notes-panel"]')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper.find('#transaction-notes').exists()).toBe(false)

    await toggle.trigger('click')
    await settle()
    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(document.activeElement?.id).toBe('transaction-notes')
    wrapper.unmount()

    const withNotes = await mountForm({ initialValue: draft({ notes: '與同事分攤' }) })
    expect((withNotes.get('#transaction-notes').element as HTMLInputElement).value).toBe('與同事分攤')
    withNotes.unmount()
  })

  it('lists submit errors in a focused summary whose entries move focus to each field', async () => {
    const wrapper = await mountForm({ initialValue: draft({ categoryId: null }) })
    await wrapper.get('form').trigger('submit')
    await settle()

    const summary = wrapper.get('[role="alert"]')
    expect(document.activeElement).toBe(summary.element)
    const links = summary.findAll('button').map(button => button.text())
    expect(links).toEqual(['金額必須大於零', '請填寫項目名稱', '請選擇相符的類別'])

    await summary.findAll('button')[2].trigger('click')
    await settle()
    expect(document.activeElement?.id).toBe('transaction-category')
    wrapper.unmount()
  })

  it('applies a late default category but never overrides a manual choice', async () => {
    const late = await mountForm({ initialValue: draft({ categoryId: null }), categories: [] })
    await late.setProps({ categories })
    await settle()
    expect((late.get('#transaction-category').element as HTMLSelectElement).value).toBe('1')
    late.unmount()

    const manual = await mountForm({ initialValue: draft({ categoryId: null }) })
    await manual.get('#transaction-category').setValue('3')
    await manual.setProps({ categories: [...categories] })
    await settle()
    expect((manual.get('#transaction-category').element as HTMLSelectElement).value).toBe('3')

    await manual.get('#transaction-category').setValue('')
    await manual.setProps({ categories: [...categories] })
    await settle()
    expect((manual.get('#transaction-category').element as HTMLSelectElement).value).toBe('')
    manual.unmount()
  })
})
