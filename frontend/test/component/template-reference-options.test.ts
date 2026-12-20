import { flushPromises } from '@vue/test-utils'
import { expect, it, vi } from 'vitest'
import { api } from '../../src/api'
import TemplatesPage from '../../src/pages/templates/index.vue'
import { createFetchMock, jsonResponse } from '../support/deferred'
import { mountWithAppProviders } from '../support/render'

it('編輯範本時，分類、支付方式與卡片在第 101 筆仍能選取', async () => {
  vi.spyOn(api.transactionTemplates, 'list').mockResolvedValue([])
  const items = Array.from({ length: 101 }, (_, i) => ({
    id: i + 1, type: 'Expense', name: `選項${i + 1}`, bankName: `銀行${i + 1}`, lastFourDigits: '0123',
  }))
  createFetchMock(input => {
    const query = new URL(String(input), 'http://localhost').searchParams
    if (query.get('all') === 'true') return jsonResponse(items)
    const page = Number(query.get('page') ?? 1)
    return jsonResponse({ items: items.slice((page - 1) * 100, page * 100), total: 101, page, pageSize: 100 })
  })
  const wrapper = mountWithAppProviders(TemplatesPage, { attachTo: document.body })
  try {
    await flushPromises()
    await wrapper.findAll('button').find(b => b.text().includes('新增範本'))!.trigger('click')
    await flushPromises()
    expect(document.querySelector('#template-category option[value="101"]')?.textContent).toBe('選項101')
    expect(document.querySelector('#template-payment-method option[value="101"]')?.textContent).toBe('選項101')
    document.querySelector<HTMLInputElement>('input[value="CreditCard"]')!.click()
    await flushPromises()
    expect(document.querySelector('#template-card option[value="101"]')?.textContent).toContain('銀行101')
  } finally {
    wrapper.unmount()
  }
})
