import { describe, expect, it } from 'vitest'
import { api } from '../../src/api'
import { createFetchMock, jsonResponse } from '../support/deferred'

describe('period summaries API client', () => {
  it('serializes list pagination and forwards AbortSignal', async () => {
    const fetchMock = createFetchMock(() => jsonResponse({}))
    const controller = new AbortController()

    await api.periodSummaries.list({ page: 2, pageSize: 10 }, { signal: controller.signal })
    await api.periodSummaries.list()

    expect(fetchMock).toHaveBeenNthCalledWith(
      1,
      '/api/period-summaries?page=2&pageSize=10',
      expect.objectContaining({ signal: controller.signal }),
    )
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/period-summaries', expect.anything())
  })

  it('requests the unread summary and a single report', async () => {
    const fetchMock = createFetchMock(() => jsonResponse({}))

    await api.periodSummaries.unread()
    await api.periodSummaries.get(7)

    expect(fetchMock).toHaveBeenNthCalledWith(1, '/api/period-summaries/unread', expect.anything())
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/period-summaries/7', expect.anything())
  })

  it('marks a report as read with POST and accepts an empty response', async () => {
    const fetchMock = createFetchMock(() => new Response(null, { status: 204 }))

    await expect(api.periodSummaries.markRead(7)).resolves.toBeUndefined()

    expect(fetchMock).toHaveBeenCalledWith(
      '/api/period-summaries/7/read',
      expect.objectContaining({ method: 'POST' }),
    )
  })
})
