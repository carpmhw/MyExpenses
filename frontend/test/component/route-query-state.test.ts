import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { defineComponent, h, nextTick, ref } from 'vue'
import { RouterView, createRouter, createWebHistory, type Router } from 'vue-router'
import { clearQueryHistory, queryFields, useRouteQueryState } from '../../src/composables/useRouteQueryState'
import { useAuth } from '../../src/composables/useAuth'

const ready = ref(false)
let exposed: ReturnType<typeof useListState> | null = null
let pageRef = ref(1)

/** 測試頁使用的欄位：日期區間、類別與頁碼。 */
function useListState() {
  pageRef = ref(1)
  return {
    page: pageRef,
    ...useRouteQueryState({
      scope: 'test-list',
      page: pageRef,
      fields: {
        startDate: queryFields.date(() => '2026-12-01'),
        endDate: queryFields.date(() => '2026-12-31'),
        categoryId: queryFields.id(),
      },
      sanitize: values => (values.startDate > values.endDate ? { ...values, startDate: '2026-12-01', endDate: '2026-12-31' } : values),
      isReady: () => ready.value,
    }),
  }
}

const ListPage = defineComponent({
  setup() {
    exposed = useListState()
    return () => h('p', 'list')
  },
})

/** 讓路由導覽、watcher 與 nextTick 完成。 */
async function flush(): Promise<void> {
  for (let index = 0; index < 3; index++) {
    await new Promise(resolve => setTimeout(resolve, 0))
    await nextTick()
  }
}

/** 以網頁歷史路由掛載含捲動容器的測試 App，起點為指定網址。 */
async function mountAt(url: string): Promise<{ router: Router; container: HTMLElement; unmount: () => void }> {
  window.history.replaceState(null, '', '/')
  const router = createRouter({
    history: createWebHistory(),
    routes: [
      { path: '/', component: { render: () => h('p', 'home') } },
      { path: '/list', component: ListPage },
      { path: '/other', component: { render: () => h('p', 'other') } },
    ],
  })
  await router.push(url)
  await router.isReady()
  const wrapper = mount(defineComponent({ render: () => h('div', { 'data-scroll-container': '' }, [h(RouterView)]) }), {
    attachTo: document.body,
    global: { plugins: [router] },
  })
  await flush()
  const container = wrapper.get('[data-scroll-container]').element as HTMLElement
  Object.defineProperty(container, 'scrollHeight', { configurable: true, value: 1000 })
  Object.defineProperty(container, 'clientHeight', { configurable: true, value: 400 })
  return { router, container, unmount: () => wrapper.unmount() }
}

describe('useRouteQueryState', () => {
  beforeEach(() => {
    clearQueryHistory()
    ready.value = false
  })
  afterEach(() => {
    document.body.innerHTML = ''
  })

  it('prefers an explicit URL without mixing in remembered filters', async () => {
    const first = await mountAt('/list?startDate=2026-11-01&endDate=2026-11-30&categoryId=2&page=3')
    expect(exposed!.categoryId.value).toBe(2)
    expect(exposed!.page.value).toBe(3)
    first.unmount()

    const second = await mountAt('/list?startDate=2026-10-01&endDate=2026-10-31')
    expect(exposed!.startDate.value).toBe('2026-10-01')
    expect(exposed!.categoryId.value).toBe('')
    expect(exposed!.page.value).toBe(1)
    second.unmount()
  })

  it('falls back to defaults for invalid values and rewrites the URL', async () => {
    const { router, unmount } = await mountAt('/list?startDate=2026-12-20&endDate=2026-12-01&categoryId=abc&page=-2')
    expect(exposed!.startDate.value).toBe('2026-12-01')
    expect(exposed!.endDate.value).toBe('2026-12-31')
    expect(exposed!.categoryId.value).toBe('')
    expect(exposed!.page.value).toBe(1)
    expect(router.currentRoute.value.query).toEqual({ startDate: '2026-12-01', endDate: '2026-12-31' })
    unmount()
  })

  it('restores the recent conditions of this session when the URL has none, and resets to page one on filter change', async () => {
    const first = await mountAt('/list?startDate=2026-11-01&endDate=2026-11-30&categoryId=2&page=2')
    first.unmount()

    const { router, unmount } = await mountAt('/list')
    expect(exposed!.categoryId.value).toBe(2)
    expect(exposed!.page.value).toBe(2)
    expect(router.currentRoute.value.query).toEqual({ startDate: '2026-11-01', endDate: '2026-11-30', categoryId: '2', page: '2' })

    const length = window.history.length
    exposed!.categoryId.value = 5
    await flush()
    expect(exposed!.page.value).toBe(1)
    expect(router.currentRoute.value.query).toEqual({ startDate: '2026-11-01', endDate: '2026-11-30', categoryId: '5' })
    expect(window.history.length).toBe(length)
    unmount()
  })

  it('returns to the second filtered page and restores scroll once its data is ready, clamped to the available range', async () => {
    const { router, container, unmount } = await mountAt('/list?startDate=2026-11-01&endDate=2026-11-30&categoryId=2&page=2')
    ready.value = true
    container.scrollTop = 900
    await router.push('/other')
    await flush()
    ready.value = false

    router.back()
    await flush()
    expect(router.currentRoute.value.path).toBe('/list')
    expect(exposed!.categoryId.value).toBe(2)
    expect(exposed!.page.value).toBe(2)
    container.scrollTop = 0
    ready.value = true
    await flush()
    expect(container.scrollTop).toBe(600)
    unmount()
  })

  it('does not restore scroll onto a different query when filters change before the data arrives', async () => {
    const { router, container, unmount } = await mountAt('/list?startDate=2026-11-01&endDate=2026-11-30&page=2')
    ready.value = true
    container.scrollTop = 300
    await router.push('/other')
    await flush()
    ready.value = false

    router.back()
    await flush()
    container.scrollTop = 0
    exposed!.categoryId.value = 7
    ready.value = true
    await flush()
    expect(container.scrollTop).toBe(0)
    unmount()
  })

  it('clears to the page defaults and forgets conditions after logout', async () => {
    const { router, unmount } = await mountAt('/list?startDate=2026-11-01&endDate=2026-11-30&categoryId=2&page=2')
    exposed!.reset()
    await flush()
    expect(exposed!.categoryId.value).toBe('')
    expect(exposed!.page.value).toBe(1)
    expect(router.currentRoute.value.query).toEqual({ startDate: '2026-12-01', endDate: '2026-12-31' })

    exposed!.categoryId.value = 3
    await flush()
    unmount()
    await useAuth().logout().catch(() => undefined)

    const after = await mountAt('/list')
    expect(exposed!.categoryId.value).toBe('')
    after.unmount()
  })
})
