import { DOMWrapper, flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import CategoriesPage from '../../src/pages/categories/index.vue'

afterEach(() => {
  vi.unstubAllGlobals()
})

it('還原預設會改變已使用的分類類型時，顯示具體衝突原因', async () => {
  vi.stubGlobal('fetch', vi.fn<typeof fetch>()
    .mockResolvedValueOnce(Response.json({ items: [], total: 0, page: 1, pageSize: 15 }))
    .mockResolvedValueOnce(Response.json({ code: 'category_type_in_use' }, { status: 409 })))
  const toast = { success: vi.fn(), error: vi.fn() }
  const wrapper = mount(CategoriesPage, { attachTo: document.body, global: { provide: { toast } } })
  try {
    await flushPromises()
    await wrapper.findAll('button').find(b => b.text() === '還原系統預設')!.trigger('click')
    await flushPromises()
    const confirm = new DOMWrapper(document.body).findAll('button').find(b => b.text() === '確定還原')!
    await confirm.trigger('click')
    await flushPromises()
    expect(toast.error).toHaveBeenCalledWith(expect.stringMatching(/分類.*類型/))
    expect(toast.success).not.toHaveBeenCalled()
  } finally {
    wrapper.unmount()
  }
})

it('分類類型衝突時在欄位提示原因，保留修改並允許改回原類型後重送', async () => {
  const category = { id: 7, name: '餐飲', type: 'Expense', color: '#123456', icon: 'coffee', sortOrder: 1 }
  const updated = { ...category, name: '外食', sortOrder: 3 }
  const fetchMock = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(Response.json({ items: [category], total: 1, page: 1, pageSize: 15 }))
    .mockResolvedValueOnce(Response.json({
      code: 'category_type_in_use', error: '此分類已有交易紀錄，無法變更類型。',
    }, { status: 409 }))
    .mockResolvedValueOnce(Response.json(updated))
    .mockResolvedValueOnce(Response.json({ items: [updated], total: 1, page: 1, pageSize: 15 }))
  vi.stubGlobal('fetch', fetchMock)
  const toast = { success: vi.fn(), error: vi.fn() }
  const wrapper = mount(CategoriesPage, { attachTo: document.body, global: { provide: { toast } } })
  try {
    await flushPromises()
    await wrapper.get('button[aria-label="編輯分類：餐飲"]').trigger('click')
    await flushPromises()
    const dialog = new DOMWrapper(document.body).get('[role="dialog"]')
    const name = dialog.get<HTMLInputElement>('#category-name')
    const type = dialog.get<HTMLSelectElement>('#category-type')
    const order = dialog.get<HTMLInputElement>('input[type="number"]')
    await name.setValue('外食')
    await type.setValue('Income')
    await order.setValue('3')
    await dialog.get('form').trigger('submit')
    await flushPromises()

    expect(type.attributes('aria-invalid')).toBe('true')
    expect(dialog.get(`#${type.attributes('aria-describedby')}`).text()).toMatch(/交易.*無法變更類型/)
    expect(name.element.value).toBe('外食')
    expect(type.element.value).toBe('Income')
    expect(order.element.value).toBe('3')
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(toast.success).not.toHaveBeenCalled()

    await type.setValue('Expense')
    expect(type.attributes('aria-invalid')).toBeUndefined()
    await dialog.get('form').trigger('submit')
    await flushPromises()
    const [url, request] = fetchMock.mock.calls[2]!
    expect(url).toBe('/api/categories/7')
    expect(request?.method).toBe('PUT')
    expect(JSON.parse(String(request?.body))).toEqual({
      name: '外食', type: 'Expense', color: '#123456', icon: 'coffee', sortOrder: 3,
    })
    expect(wrapper.text()).toContain('外食')
    expect(document.querySelector('[role="dialog"]')).toBeNull()
  } finally {
    wrapper.unmount()
  }
})
