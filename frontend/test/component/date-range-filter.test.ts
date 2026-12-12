import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import DateRangeFilter from '../../src/components/ui/DateRangeFilter.vue'

/** 掛載以 2026-01-05 為今天、上限一年的日期控制。 */
function mountFilter(props: Record<string, unknown> = {}) {
  return mount(DateRangeFilter, {
    props: { start: '2026-01-01', end: '2026-01-31', today: '2026-01-05', idPrefix: 'test', ...props },
  })
}

/** 設定日期欄位並觸發 change，模擬使用者完成一次輸入。 */
async function changeDate(wrapper: ReturnType<typeof mountFilter>, id: string, value: string): Promise<void> {
  const input = wrapper.get(`#${id}`)
  ;(input.element as HTMLInputElement).value = value
  await input.trigger('change')
}

describe('DateRangeFilter', () => {
  it('labels the controls and shows the matching preset with the effective dates', () => {
    const wrapper = mountFilter()
    expect(wrapper.get('label[for="test-preset"]').text()).toBe('期間')
    expect((wrapper.get('#test-preset').element as HTMLSelectElement).value).toBe('thisMonth')
    expect(wrapper.text()).toContain('套用 2026-01-01 ~ 2026-01-31')
  })

  it('emits a whole preset range at once', async () => {
    const wrapper = mountFilter()
    await wrapper.get('#test-preset').setValue('lastMonth')
    expect(wrapper.emitted('change')).toEqual([[{ start: '2025-12-01', end: '2025-12-31' }]])
  })

  it('explains an invalid custom range without emitting and keeps the previous effective dates', async () => {
    const wrapper = mountFilter()
    await changeDate(wrapper, 'test-start-date', '2026-02-10')
    expect(wrapper.emitted('change')).toBeUndefined()
    expect(wrapper.get('[role="alert"]').text()).toContain('起日不可晚於迄日。')
    expect(wrapper.get('[role="alert"]').text()).toContain('目前仍顯示 2026-01-01 ~ 2026-01-31 的結果')
    expect((wrapper.get('#test-preset').element as HTMLSelectElement).value).toBe('custom')

    await changeDate(wrapper, 'test-end-date', '2026-02-20')
    expect(wrapper.emitted('change')).toEqual([[{ start: '2026-02-10', end: '2026-02-20' }]])
  })

  it('rejects a range longer than the page limit', async () => {
    const wrapper = mountFilter({ maxYears: 5 })
    await changeDate(wrapper, 'test-start-date', '2020-01-01')
    expect(wrapper.get('[role="alert"]').text()).toContain('日期區間最多 5 年。')
    expect(wrapper.emitted('change')).toBeUndefined()
  })
})
