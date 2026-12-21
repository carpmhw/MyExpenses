import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError, api } from '../../src/api'
import RecurringPage from '../../src/pages/recurring/index.vue'
import type { RecurringPendingPage } from '../../src/types'

const dueDate = '2026-02-15'

/** 讓每筆待辦可由畫面辨識，超界頁仍回傳完整總數。 */
function result(page: number, total: number): RecurringPendingPage {
  const start = (page - 1) * 20
  const items: RecurringPendingPage['items'] = []
  for (let id = start + 1; id <= Math.min(start + 20, total); id++) {
    items.push({
      ruleId: id, dueDate, kind: 'Expense', isSubscription: false, amount: 100, description: `項目${id}`,
      categoryId: 1, paymentMethodId: 11, cardId: null, notes: null,
      references: { category: 'Valid', paymentMethod: 'Valid', card: 'Unset' },
    })
  }
  return { items, page, pageSize: 20, total }
}

/** 依按鈕名稱操作，讓待辦及傳送到 body 的對話框都經過實際事件流程。 */
async function click(name: string, root: ParentNode = document) {
  const button = [...root.querySelectorAll('button')].find(el => (el.getAttribute('aria-label') ?? el.textContent?.trim()) === name)
  expect(button, name).toBeDefined()
  button!.click()
  await flushPromises()
}

/** 只替換 API 邊界，透過分頁按鈕進入指定頁，保留查詢取消與重試行為。 */
async function openPage(total = 21, target = 2) {
  vi.spyOn(api.categories, 'all').mockResolvedValue([{ id: 1, name: '娛樂', type: 'Expense', icon: '', color: '', sortOrder: 1 }])
  vi.spyOn(api.paymentMethods, 'all').mockResolvedValue([{ id: 11, name: '現金', systemCode: 'cash', icon: '', sortOrder: 1, color: '' }])
  vi.spyOn(api.creditCards, 'all').mockResolvedValue([])
  vi.spyOn(api.recurringTransactions, 'list').mockResolvedValue([])
  vi.spyOn(api.recurringTransactions, 'history').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 20 })
  const pending = vi.spyOn(api.recurringTransactions, 'pending').mockImplementation(async page => result(page, total))
  const toast = { success: vi.fn(), error: vi.fn() }
  const wrapper = mount(RecurringPage, { attachTo: document.body, global: { provide: { toast } } })
  cleanup = () => wrapper.unmount()
  await flushPromises()
  const section = wrapper.get('[aria-labelledby="recurring-pending-heading"]')
  for (let page = 1; page < target; page++) await click('下一頁')
  expect(section.text()).toContain(`項目${(target - 1) * 20 + 1}`)
  return { section, pending, pages: () => pending.mock.calls.map(([page]) => page) }
}

/** 模擬其他裝置處理後回到前景，沿用頁面註冊的刷新事件。 */
async function foreground() {
  document.dispatchEvent(new Event('visibilitychange'))
  await flushPromises()
}

let cleanup: (() => void) | undefined
afterEach(() => {
  cleanup?.()
  cleanup = undefined
  vi.useRealTimers()
  vi.restoreAllMocks()
  document.body.innerHTML = ''
})

describe('待確認分頁', () => {
  it.each(['確認入帳', '略過', '確認 409', '略過 409', '回到前景', '跨日'])('%s 後只剩 20 筆，載入一次第 1 頁', async action => {
    if (action === '跨日') {
      vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] })
      vi.setSystemTime(new Date('2026-03-01T12:00:00Z'))
    }
    const { section, pending, pages } = await openPage()
    pending.mockImplementation(async page => result(page, 20))
    const occurrence = { ruleId: 21, dueDate, installmentId: null, replayed: false }
    const processed = new ApiError({ status: 409, code: 'occurrence_processed', title: null, detail: '已處理' })
    if (action === '略過' || action === '略過 409') {
      const skip = vi.spyOn(api.recurringTransactions, 'skip')
      if (action === '略過 409') skip.mockRejectedValue(processed)
      else skip.mockResolvedValue({ ...occurrence, status: 'Skipped', transactionId: null })
      await click(`略過 項目21 ${dueDate}`)
      await click('略過', document.querySelector('[role="alertdialog"]')!)
    } else if (action === '回到前景') {
      await foreground()
    } else if (action === '跨日') {
      vi.setSystemTime(new Date('2026-03-02T12:00:00Z'))
      await vi.advanceTimersByTimeAsync(60_000)
    } else {
      const confirm = vi.spyOn(api.recurringTransactions, 'confirm')
      if (action === '確認 409') {
        confirm.mockRejectedValue(processed)
      } else {
        confirm.mockResolvedValue({ ...occurrence, status: 'Confirmed', transactionId: 7 })
      }
      await click(`確認 項目21 ${dueDate}`)
      await click('確認入帳')
    }
    expect(section.findAll('li')).toHaveLength(20)
    expect(section.get(`[aria-label="確認 項目1 ${dueDate}"]`).attributes('disabled')).toBeUndefined()
    expect(pages()).toEqual([1, 2, 2, 1])
  })

  it('多頁縮減直接到最後有效頁', async () => {
    const { section, pending, pages } = await openPage(61, 4)
    pending.mockImplementation(async page => result(page, 25))
    await foreground()
    expect(section.text()).toContain('2 / 2')
    expect(section.findAll('li')).toHaveLength(5)
    expect(pages()).toEqual([1, 2, 3, 4, 4, 2])
  })

  it('總數歸零回到第 1 頁並顯示空狀態', async () => {
    const { section, pending, pages } = await openPage()
    pending.mockImplementation(async page => result(page, 0))
    await foreground()
    expect(section.text()).toContain('目前沒有待確認的項目')
    expect(pages()).toEqual([1, 2, 2, 1])
  })

  it('保留仍有效的第 2 頁，忽略晚到的舊縮頁回應', async () => {
    const { section, pending, pages } = await openPage(22)
    let finish!: (value: RecurringPendingPage) => void
    pending.mockReturnValueOnce(new Promise(resolve => { finish = resolve })).mockResolvedValueOnce(result(2, 21))
    await foreground()
    await foreground()
    finish(result(2, 0))
    await flushPromises()
    expect(section.text()).toContain('2 / 2')
    expect(section.text()).toContain('項目21')
    expect(section.findAll('li')).toHaveLength(1)
    expect(pages()).toEqual([1, 2, 2, 2])
  })

  it('刷新失敗重試原頁，校正後失敗只重試有效頁且不顯示錯頁或假零', async () => {
    const { section, pending, pages } = await openPage()
    pending.mockRejectedValueOnce(new Error('刷新失敗')).mockResolvedValueOnce(result(2, 20))
      .mockRejectedValueOnce(new Error('校正後載入失敗')).mockResolvedValueOnce(result(1, 20))
    await foreground()
    expect(section.text()).toContain('資料可能已過期')
    expect(section.text()).toContain('項目21')
    await click('重試', section.element)
    expect(section.get('[role="alert"]').text()).toContain('載入失敗')
    expect(section.text()).not.toMatch(/共 0 筆|目前沒有待確認|項目21/)
    await click('重試', section.element)
    expect(section.findAll('li')).toHaveLength(20)
    expect(pages()).toEqual([1, 2, 2, 2, 1, 1])
  })
})
