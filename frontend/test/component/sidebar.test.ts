import { mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import Sidebar from '../../src/layouts/Sidebar.vue'
import { useWorkspacePreferences } from '../../src/composables/useWorkspacePreferences'
import { createFetchMock, jsonResponse } from '../support/deferred'

/** 讓出一個 macrotask，使 mock 回應與後續的畫面更新完成後再斷言。 */
const flush = () => new Promise(resolve => setTimeout(resolve, 0))

/** 以固定未讀數量回應側邊欄的未讀查詢。 */
function mockUnreadCount(unreadCount: number) {
  createFetchMock(() => jsonResponse({ unreadCount, latest: null }))
}

/** 建立 Sidebar 測試所需的 router 與主題注入。 */
async function mountSidebar(props: Record<string, unknown> = {}) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<div />' } },
      { path: '/dashboard', component: { template: '<div />' } },
      { path: '/settings', component: { template: '<div />' } },
      { path: '/:pathMatch(.*)*', component: { template: '<div />' } },
    ],
  })
  await router.push('/')
  await router.isReady()

  const darkMode = { isDark: ref(false), toggle: vi.fn() }
  const wrapper = mount(Sidebar, {
    props,
    global: {
      plugins: [router],
      provide: { darkMode },
    },
  })
  return { wrapper, router, darkMode }
}

describe('Sidebar responsive presentation', () => {
  beforeEach(() => mockUnreadCount(0))

  it('renders the expanded desktop brand and navigation labels', async () => {
    const { wrapper } = await mountSidebar({ isCollapsed: false })

    expect(wrapper.get('aside').classes()).toContain('w-60')
    expect(wrapper.text()).toContain('MyExpenses')
    expect(wrapper.text()).toContain('日常記帳')
    expect(wrapper.text()).toContain('儀表板')
    wrapper.unmount()
  })

  it('renders a collapsed desktop rail and emits when the control is activated', async () => {
    const { wrapper } = await mountSidebar({ isCollapsed: true })

    expect(wrapper.get('aside').classes()).toContain('w-16')
    expect(wrapper.text()).not.toContain('MyExpenses')
    const toggle = wrapper.get('button[aria-label="展開側邊欄"]')
    expect(toggle.attributes('title')).toBe('展開側邊欄')
    await toggle.trigger('click')
    expect(wrapper.emitted('toggle-collapse')).toHaveLength(1)
    wrapper.unmount()
  })

  it('keeps tablet compact and does not render the desktop collapse control', async () => {
    const { wrapper } = await mountSidebar({ isTablet: true, isCollapsed: false })

    expect(wrapper.get('aside').classes()).toContain('w-16')
    expect(wrapper.text()).not.toContain('MyExpenses')
    expect(wrapper.find('button[aria-label="收合側邊欄"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="展開側邊欄"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('keeps the mobile drawer expanded even when the desktop preference is collapsed', async () => {
    const { wrapper } = await mountSidebar({ isMobile: true, isSidebarOpen: true, isCollapsed: true })

    expect(wrapper.get('aside').classes()).toContain('w-64')
    expect(wrapper.text()).toContain('MyExpenses')
    expect(wrapper.text()).toContain('日常記帳')
    expect(wrapper.find('button[aria-label="收合側邊欄"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="展開側邊欄"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('retains every navigation icon and hides compact-only text and section headings', async () => {
    const labels = [
      '儀表板', '交易明細', '提款與轉帳', '信用卡交易', '常用範本', '固定收支', '銀行帳戶', '信用卡管理', '股票', '財務快照',
      '消費明細', '報表分析', '總結報告', '業務排程', '分類管理', '支付方式管理', '使用者設定',
    ]
    const { wrapper } = await mountSidebar({ isCollapsed: true })

    const links = wrapper.findAll('a')
    expect(links).toHaveLength(labels.length)
    labels.forEach(label => {
      const link = wrapper.get(`a[title="${label}"]`)
      expect(link.attributes('aria-label')).toBe(label)
      expect(link.find('svg').exists()).toBe(true)
    })
    expect(wrapper.text()).not.toContain('日常記帳')
    expect(wrapper.text()).not.toContain('資產管理')
    expect(wrapper.text()).not.toContain('系統管理')
    expect(wrapper.text()).not.toContain('匯率計算機')
    expect(wrapper.text()).not.toContain('深色模式')
    wrapper.unmount()
  })

  it('removes compact-only navigation titles in expanded mode and preserves active styling', async () => {
    const { wrapper, router } = await mountSidebar({ isCollapsed: false })

    expect(wrapper.findAll('a[title]')).toHaveLength(0)
    await router.push('/dashboard')
    await nextTick()
    expect(wrapper.get('a[href="/dashboard"]').classes()).toContain('bg-bg-sidebar-active')
    wrapper.unmount()
  })

  it('keeps compact footer actions named and functional', async () => {
    const { wrapper, darkMode, router } = await mountSidebar({ isCollapsed: true })

    const theme = wrapper.get('button[title="深色模式"]')
    expect(theme.attributes('aria-label')).toBe('深色模式')
    await theme.trigger('click')
    expect(darkMode.toggle).toHaveBeenCalledTimes(1)

    const calculator = wrapper.get('button[title="匯率計算機"]')
    expect(calculator.attributes('aria-label')).toBe('匯率計算機')
    await calculator.trigger('click')
    expect(wrapper.emitted('open-exchange-rate')).toHaveLength(1)

    const user = wrapper.get('button[title="使用者"]')
    expect(user.attributes('aria-label')).toBe('使用者設定')
    await user.trigger('click')
    await router.isReady()
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(router.currentRoute.value.path).toBe('/settings')
    wrapper.unmount()
  })

  it('keeps mobile backdrop and navigation clicks closing the drawer', async () => {
    const { wrapper } = await mountSidebar({ isMobile: true, isSidebarOpen: true })

    const backdrop = wrapper.find('div.fixed.inset-0')
    expect(backdrop.exists()).toBe(true)
    await backdrop.trigger('click')
    expect(wrapper.emitted('close')).toHaveLength(1)

    await wrapper.get('a[href="/dashboard"]').trigger('click')
    expect(wrapper.emitted('close')).toHaveLength(2)
    wrapper.unmount()
  })
})

describe('Sidebar unread period summary dot', () => {
  const modes: Array<[string, Record<string, unknown>]> = [
    ['expanded', { isCollapsed: false }],
    ['collapsed', { isCollapsed: true }],
    ['mobile drawer', { isMobile: true, isSidebarOpen: true }],
  ]

  it.each(modes)('shows an accessible unread dot in %s mode', async (_mode, props) => {
    mockUnreadCount(2)
    const { wrapper } = await mountSidebar(props)
    await flush()

    const link = wrapper.get('a[href="/summaries"]')
    expect(link.find('[role="img"][aria-label="有未讀報告"]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('names the unread state on the collapsed rail link, whose label replaces its content', async () => {
    mockUnreadCount(1)
    const { wrapper } = await mountSidebar({ isCollapsed: true })
    await flush()

    expect(wrapper.get('a[href="/summaries"]').attributes('aria-label')).toBe('總結報告（有未讀報告）')
    wrapper.unmount()
  })

  it.each(modes)('shows no dot in %s mode when everything is read', async (_mode, props) => {
    mockUnreadCount(0)
    const { wrapper } = await mountSidebar(props)
    await flush()

    expect(wrapper.find('[aria-label="有未讀報告"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('keeps the navigation item active on a single report', async () => {
    mockUnreadCount(0)
    const { wrapper, router } = await mountSidebar()
    await router.push('/summaries/3')
    await nextTick()

    expect(wrapper.get('a[href="/summaries"]').classes()).toContain('bg-bg-sidebar-active')
    wrapper.unmount()
  })
})

describe('Sidebar task groups', () => {
  beforeEach(() => mockUnreadCount(0))
  afterEach(() => useWorkspacePreferences().reset())

  it('groups destinations into daily entry, assets, analysis and system administration', async () => {
    const { wrapper } = await mountSidebar({ isCollapsed: false })
    const headers = wrapper.findAll('nav button[aria-expanded]')
    expect(headers.map(header => header.text())).toEqual(['日常記帳', '資產管理', '分析報告', '系統管理'])
    expect(wrapper.get('#nav-group-1').text()).toContain('信用卡管理')
    expect(wrapper.get('#nav-group-0').text()).toContain('信用卡交易')
    wrapper.unmount()
  })

  it('remembers a collapsed group across reloads without touching the desktop sidebar preference', async () => {
    const first = await mountSidebar({ isCollapsed: false })
    await first.wrapper.findAll('nav button[aria-expanded]')[2].trigger('click')
    expect(first.wrapper.findAll('nav button[aria-expanded]')[2].attributes('aria-expanded')).toBe('false')
    expect(first.wrapper.get('#nav-group-2').attributes('style')).toContain('display: none')
    first.wrapper.unmount()

    useWorkspacePreferences().reload()
    const second = await mountSidebar({ isCollapsed: false })
    expect(second.wrapper.findAll('nav button[aria-expanded]')[2].attributes('aria-expanded')).toBe('false')
    expect(localStorage.getItem('myexpenses.sidebar.collapsed')).toBeNull()
    second.wrapper.unmount()
  })

  it('keeps the group of the current route visible and shows hidden unread reports on its title', async () => {
    mockUnreadCount(2)
    useWorkspacePreferences().update({ collapsedNavGroups: ['分析報告'] })
    const { wrapper, router } = await mountSidebar({ isCollapsed: false })
    await flush()

    const analysis = wrapper.findAll('nav button[aria-expanded]')[2]
    expect(analysis.attributes('aria-expanded')).toBe('false')
    expect(analysis.attributes('aria-label')).toBe('分析報告（有未讀報告）')

    await router.push('/reports')
    await nextTick()
    expect(analysis.attributes('aria-expanded')).toBe('true')
    expect(wrapper.get('#nav-group-2').attributes('style') ?? '').not.toContain('display: none')
    expect(analysis.attributes('aria-label')).toBeUndefined()
    wrapper.unmount()
  })

  it('offers a named text menu only on the tablet rail and keeps quick entry', async () => {
    const tablet = await mountSidebar({ isTablet: true })
    expect(tablet.wrapper.find('button[aria-label="開啟文字導覽"]').exists()).toBe(true)
    expect(tablet.wrapper.find('button[aria-label="快速新增"]').exists()).toBe(true)
    expect(tablet.wrapper.get('aside').classes()).toContain('w-16')
    tablet.wrapper.unmount()

    const desktop = await mountSidebar({ isCollapsed: false })
    expect(desktop.wrapper.find('button[aria-label="開啟文字導覽"]').exists()).toBe(false)
    desktop.wrapper.unmount()
  })
})
