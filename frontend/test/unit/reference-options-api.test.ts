import { describe, expect, it } from 'vitest'
import { api, ApiError, RequestCancelledError } from '../../src/api'
import { createFetchMock, jsonResponse } from '../support/deferred'

describe('完整參照選項', () => {
  it('分類與支付方式要求完整陣列，管理清單仍分頁', async () => {
    const items = Array.from({ length: 101 }, (_, index) => ({ id: index + 1 }))
    const fetchMock = createFetchMock(url => String(url).endsWith('?all=true')
      ? jsonResponse(items)
      : jsonResponse({ items: [items[100]], total: 101, page: 2, pageSize: 100 }))
    const { signal } = new AbortController()
    expect(await api.categories.all({ signal })).toEqual(items)
    expect(await api.paymentMethods.all({ signal })).toEqual(items)
    expect((await api.categories.list({ page: 2, pageSize: 100 })).items).toEqual([{ id: 101 }])
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual([
      '/api/categories?all=true', '/api/payment-methods?all=true', '/api/categories?page=2&pageSize=100',
    ])
    expect(fetchMock.mock.calls.slice(0, 2).every(([, init]) => init?.signal === signal)).toBe(true)
  })

  it.each([0, 100, 101, 245])('信用卡共 %i 筆時依實際頁長取齊並傳遞取消訊號', async total => {
    const items = Array.from({ length: total }, (_, index) => ({ id: index + 1 }))
    const pageSize = total === 245 ? 80 : 100
    const { signal } = new AbortController()
    const fetchMock = createFetchMock(url => {
      const page = Number(new URL(String(url), 'http://localhost').searchParams.get('page'))
      return jsonResponse({ items: items.slice((page - 1) * pageSize, page * pageSize), total, page, pageSize })
    })
    expect(await api.creditCards.all({ signal })).toEqual(items)
    expect(fetchMock).toHaveBeenCalledTimes(Math.max(1, Math.ceil(total / pageSize)))
    expect(fetchMock.mock.calls.every(([, init]) => init?.signal === signal)).toBe(true)
  })

  it.each(['空頁', '重複 ID', '跳頁', '網路錯誤'])('遇到%s拒絕部分結果，重試從第一頁取得完整清單', async fault => {
    let retry = false
    const first = { items: [{ id: 1 }], page: 1, total: 2, pageSize: 1 }
    createFetchMock(url => {
      if (String(url).includes('page=1&')) return jsonResponse(first)
      if (!retry && fault === '網路錯誤') throw new TypeError('offline')
      return jsonResponse({
        ...first, page: !retry && fault === '跳頁' ? 3 : 2,
        items: !retry && fault === '空頁' ? [] : [{ id: !retry && fault === '重複 ID' ? 1 : 2 }],
      })
    })
    await expect(api.creditCards.all()).rejects.toBeInstanceOf(ApiError)
    retry = true
    expect(await api.creditCards.all()).toEqual([{ id: 1 }, { id: 2 }])
  })

  it('中途取消不發布部分結果', async () => {
    const controller = new AbortController()
    const fetchMock = createFetchMock(() => {
      controller.abort()
      return jsonResponse({ items: [{ id: 1 }], page: 1, total: 2, pageSize: 1 })
    })
    await expect(api.creditCards.all({ signal: controller.signal })).rejects.toBeInstanceOf(RequestCancelledError)
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })
})
