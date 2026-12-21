import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { api } from '../../src/api'
import RecurringPendingCard from '../../src/components/recurring/RecurringPendingCard.vue'
import { createTestRouter } from '../support/render'

const item = {
  ruleId: 1, dueDate: '2026-02-15', kind: 'Expense' as const, isSubscription: true, amount: 100, description: '影音',
  categoryId: 1, paymentMethodId: null, cardId: null, notes: null,
  references: { category: 'Valid', paymentMethod: 'Unset', card: 'Unset' } as const,
}

afterEach(() => {
  vi.restoreAllMocks()
  vi.useRealTimers()
})

/** 掛載首頁卡片。 */
function mountCard() {
  return mount(RecurringPendingCard, { global: { plugins: [createTestRouter()] } })
}

it('首頁顯示完整待確認筆數與最早一期，沒有待辦時不佔版面', async () => {
  const pending = vi.spyOn(api.recurringTransactions, 'pending').mockResolvedValue({ items: [item], total: 4, page: 1, pageSize: 1 })
  const wrapper = mountCard()
  await flushPromises()

  expect(wrapper.text()).toContain('固定收支待確認 4 筆')
  expect(wrapper.text()).toContain('最早：2026/02/15 影音')
  expect(wrapper.get('a').attributes('href')).toBe('/recurring')
  expect(pending).toHaveBeenCalledWith(1, 1, expect.anything())

  pending.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 1 })
  document.dispatchEvent(new Event('visibilitychange'))
  await flushPromises()
  expect(wrapper.find('[data-testid="recurring-pending-card"]').exists()).toBe(false)
  wrapper.unmount()
})

it('業務日跨日後自動重新讀取，同一天內不重複請求', async () => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] })
  vi.setSystemTime(new Date('2026-03-10T15:58:00Z'))
  const pending = vi.spyOn(api.recurringTransactions, 'pending').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 1 })
  const wrapper = mountCard()
  await flushPromises()
  expect(pending).toHaveBeenCalledTimes(1)

  vi.advanceTimersByTime(60_000)
  await flushPromises()
  expect(pending).toHaveBeenCalledTimes(1)

  pending.mockResolvedValue({ items: [item], total: 1, page: 1, pageSize: 1 })
  vi.advanceTimersByTime(60_000)
  await flushPromises()
  expect(pending).toHaveBeenCalledTimes(2)
  expect(wrapper.text()).toContain('固定收支待確認 1 筆')
  wrapper.unmount()
})

it('載入失敗時顯示可重試的錯誤', async () => {
  const pending = vi.spyOn(api.recurringTransactions, 'pending').mockRejectedValueOnce(new Error('boom'))
  const wrapper = mountCard()
  await flushPromises()

  expect(wrapper.get('[role="alert"]').text()).toContain('固定收支待確認項目載入失敗')
  pending.mockResolvedValue({ items: [item], total: 1, page: 1, pageSize: 1 })
  await wrapper.get('button').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('固定收支待確認 1 筆')
  wrapper.unmount()
})
