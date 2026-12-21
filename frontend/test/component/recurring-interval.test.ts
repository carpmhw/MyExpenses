import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import RecurringRuleForm from '../../src/components/recurring/RecurringRuleForm.vue'
import type { RecurringIntervalUnit } from '../../src/types'

/** 其餘必填欄位一律合法，避免其他驗證錯誤掩蓋間隔檢查。 */
async function fillRule(intervalUnit: RecurringIntervalUnit, intervalCount: number) {
  const wrapper = mount(RecurringRuleForm, {
    props: {
      today: '2026-12-21',
      categories: [{ id: 1, name: '娛樂', type: 'Expense', icon: '', color: '', sortOrder: 1 }],
      paymentMethods: [],
      creditCards: [],
      referencesReady: true,
    },
  })
  await wrapper.get('#recurring-amount').setValue('100')
  await wrapper.get('#recurring-description').setValue('影音訂閱')
  await wrapper.get('#recurring-category').setValue('1')
  await wrapper.get('#recurring-interval-unit').setValue(intervalUnit)
  await wrapper.get('#recurring-interval-count').setValue(String(intervalCount))
  return wrapper
}

describe.each(['Week', 'Month'] as const)('固定收支間隔（%s）', intervalUnit => {
  it.each([1, 120])('允許間隔 %i，送出原單位與數值供預覽', async intervalCount => {
    const wrapper = await fillRule(intervalUnit, intervalCount)
    await wrapper.get('form').trigger('submit')
    expect(wrapper.emitted('submit')).toEqual([[expect.objectContaining({ intervalUnit, intervalCount })]])
  })

  it.each([0, 121, 1.5])('拒絕間隔 %s，提示合法範圍且不送出', async intervalCount => {
    const wrapper = await fillRule(intervalUnit, intervalCount)
    const count = wrapper.get('#recurring-interval-count')
    expect(count.attributes('aria-invalid')).not.toBe('true')
    await wrapper.get('form').trigger('submit')
    expect(wrapper.emitted('submit')).toBeUndefined()
    expect(count.attributes('aria-invalid')).toBe('true')
    expect(wrapper.get(`#${count.attributes('aria-describedby')}`).text()).toContain('1 至 120 的整數')
  })
})
