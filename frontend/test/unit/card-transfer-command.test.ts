import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createFetchMock, deferred, jsonResponse } from '../support/deferred'

const user = { id: 1, email: 'user@example.com', displayName: 'User' }

// 建立一筆未關聯匯款草稿；每次回傳新物件，供測試修改原件而不影響其他案例。
function createDraft() {
  return {
    request: {
      kind: 'CardTransfer' as const,
      amount: 3000,
      date: '2026-08-02',
      bankAccountId: 1,
      description: '原說明',
      cardId: 5,
      dueMonth: '2026-08',
      installmentPaymentIds: [] as number[],
      confirmedResultingBalance: -2000,
    },
    unpaidItems: [],
    account: null,
    card: null,
  }
}

// 讀取指定次數 POST 的冪等鍵與內容。
function readPost(fetchMock: ReturnType<typeof createFetchMock>, index: number) {
  const init = fetchMock.mock.calls[index]![1]!
  return { key: new Headers(init.headers).get('Idempotency-Key'), body: JSON.parse(String(init.body)) as unknown }
}

// 等待命令處理完成目前排程。
async function settle(): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0))
}

describe('card transfer command', () => {
  beforeEach(() => {
    vi.resetModules()
    localStorage.clear()
  })

  it('retries with the original key and content even if the submitted form object changes or an ATM is sent', async () => {
    const fetchMock = createFetchMock(() => Promise.reject(new TypeError('connection reset')))
    const { useCardTransferCommand } = await import('../../src/composables/useCardTransferCommand')
    const { api } = await import('../../src/api')
    const transfer = useCardTransferCommand()
    const draft = createDraft()
    const expected = createDraft().request

    transfer.submit(draft)
    expect(transfer.submitting.value).toBe(true)
    draft.request.description = '改過的說明'
    draft.request.installmentPaymentIds.push(81)
    await settle()
    expect(transfer.submitting.value).toBe(false)
    expect(transfer.command.value?.request).toEqual(expected)

    await api.withdrawals.create({ kind: 'Atm', amount: 1, date: '2026-08-02', bankAccountId: 1 }, 'atm-key').catch(() => undefined)
    transfer.retry()
    await settle()

    const first = readPost(fetchMock, 0)
    expect(first.key).toMatch(/^[\da-f-]{36}$/)
    expect(first.body).toEqual(expected)
    expect(readPost(fetchMock, 2)).toEqual(first)
  })

  it('refuses to replace a held command and to send it twice at once', async () => {
    const response = deferred<Response>()
    const fetchMock = createFetchMock(() => response.promise)
    const { useCardTransferCommand } = await import('../../src/composables/useCardTransferCommand')
    const transfer = useCardTransferCommand()
    const held = transfer.submit(createDraft())

    transfer.retry()
    expect(transfer.submit({ ...createDraft(), request: { ...createDraft().request, amount: 1 } })).toBe(held)

    expect(fetchMock).toHaveBeenCalledTimes(1)
    response.reject(new TypeError('connection reset'))
    await settle()
    expect(transfer.command.value).toBe(held)
  })

  it.each([
    ['network failure', () => Promise.reject(new TypeError('connection reset'))],
    ['gateway timeout', () => jsonResponse({ title: 'Gateway Timeout' }, 504)],
    ['server error', () => jsonResponse({ title: 'Error' }, 500)],
    ['unreadable success', () => new Response('<html>', { status: 201 })],
    ['proxy 4xx without problem details', () => new Response('<html>', { status: 404 })],
    ['rate limited', () => jsonResponse({ title: 'Too Many Requests' }, 429)],
  ])('keeps the command when the result is unknown: %s', async (_name, respond) => {
    createFetchMock(respond)
    const { useCardTransferCommand } = await import('../../src/composables/useCardTransferCommand')
    const transfer = useCardTransferCommand()
    const held = transfer.submit(createDraft())
    await settle()

    expect(transfer.command.value).toBe(held)
    expect(transfer.outcome.value).toMatchObject({ kind: 'uncertain', command: held })
  })

  it.each([
    ['success', 201, { id: 10 }],
    ['confirmation', 409, { title: 'Conflict', code: 'confirmation_required' }],
    ['rejected', 409, { title: 'Conflict', code: 'selection_changed' }],
    ['rejected', 404, { title: 'Financial resource not found' }],
    ['terminal', 409, { title: 'Conflict', code: 'idempotency_key_reused' }],
    ['terminal', 410, { title: 'Gone', code: 'result_unavailable' }],
  ])('releases the command once the result is definite: %s (%i)', async (kind, status, body) => {
    createFetchMock(() => jsonResponse(body, status))
    const { useCardTransferCommand } = await import('../../src/composables/useCardTransferCommand')
    const transfer = useCardTransferCommand()
    const held = transfer.submit(createDraft())
    await settle()

    expect(transfer.command.value).toBeNull()
    expect(transfer.outcome.value).toMatchObject({ kind, command: held })
  })

  it.each(['logout', 'expired'])('drops the command on %s and ignores its late response', async reason => {
    const response = deferred<Response>()
    createFetchMock(input => {
      const url = String(input)
      if (url.endsWith('/withdrawals')) return response.promise
      return url.endsWith('/auth/logout') ? jsonResponse({}) : jsonResponse({ title: 'Unauthorized' }, 401)
    })
    const { useAuth } = await import('../../src/composables/useAuth')
    const { request } = await import('../../src/api')
    const { useCardTransferCommand } = await import('../../src/composables/useCardTransferCommand')
    const auth = useAuth()
    const transfer = useCardTransferCommand()
    auth.setAuth('token', user)
    transfer.submit(createDraft())

    if (reason === 'logout') await auth.logout()
    else await request('/protected').catch(() => undefined)
    expect(transfer.command.value).toBeNull()
    expect(transfer.submitting.value).toBe(false)

    auth.setAuth('next-token', user)
    response.reject(new TypeError('connection reset'))
    await settle()
    expect(transfer.command.value).toBeNull()
    expect(transfer.outcome.value).toBeNull()
  })
})
