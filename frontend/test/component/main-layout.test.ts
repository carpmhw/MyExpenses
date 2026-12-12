import { mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import MainLayout from '../../src/layouts/MainLayout.vue'
import MobileHeader from '../../src/components/ui/MobileHeader.vue'

const SIDEBAR_COLLAPSED_KEY = 'myexpenses.sidebar.collapsed'

/** 設定整合測試的視窗寬度，模擬實際響應式斷點切換。 */
function setViewportWidth(width: number): void {
  Object.defineProperty(window, 'innerWidth', {
    configurable: true,
    writable: true,
    value: width,
  })
}

/** 建立 MainLayout 測試所需的 router 與主題依賴。 */
async function mountMainLayout() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<div />' } },
      { path: '/dashboard', component: { template: '<div />' } },
      { path: '/:pathMatch(.*)*', component: { template: '<div />' } },
    ],
  })
  await router.push('/')
  await router.isReady()

  const darkMode = { isDark: ref(false), toggle: vi.fn() }
  const wrapper = mount(MainLayout, {
    global: {
      plugins: [router],
      provide: { darkMode },
      stubs: {
        ExchangeRateDialog: { template: '<div />' },
        RouterView: { template: '<div />' },
      },
    },
  })
  await nextTick()
  return { wrapper, router }
}

describe('MainLayout sidebar integration', () => {
  it('persists actual desktop toggle changes and keeps the mobile drawer expanded', async () => {
    localStorage.clear()
    setViewportWidth(1280)
    const { wrapper } = await mountMainLayout()

    expect(wrapper.get('aside').classes()).toContain('w-60')
    const collapse = wrapper.get('button[aria-label="收合側邊欄"]')
    await collapse.trigger('click')
    await nextTick()
    expect(wrapper.get('aside').classes()).toContain('w-16')
    expect(localStorage.getItem(SIDEBAR_COLLAPSED_KEY)).toBe('true')

    setViewportWidth(375)
    window.dispatchEvent(new Event('resize'))
    await nextTick()
    const menu = wrapper.findComponent(MobileHeader).get('button')
    await menu.trigger('click')
    await nextTick()
    expect(wrapper.get('aside').classes()).toContain('w-64')
    expect(wrapper.text()).toContain('MyExpenses')
    expect(wrapper.find('button[aria-label="收合側邊欄"]').exists()).toBe(false)

    await wrapper.get('#mobile-navigation a[href="/dashboard"]').trigger('click')
    await nextTick()
    expect(wrapper.get('aside').classes()).toContain('hidden')
    expect(localStorage.getItem(SIDEBAR_COLLAPSED_KEY)).toBe('true')

    setViewportWidth(1280)
    window.dispatchEvent(new Event('resize'))
    await nextTick()
    expect(wrapper.get('aside').classes()).toContain('w-16')

    const expand = wrapper.get('button[aria-label="展開側邊欄"]')
    await expand.trigger('click')
    await nextTick()
    expect(wrapper.get('aside').classes()).toContain('w-60')
    expect(localStorage.getItem(SIDEBAR_COLLAPSED_KEY)).toBe('false')
    wrapper.unmount()
  })
})

/** 切換視窗寬度並等待斷點與畫面更新。 */
async function resizeTo(width: number): Promise<void> {
  setViewportWidth(width)
  window.dispatchEvent(new Event('resize'))
  await nextTick()
  await nextTick()
}

/** 在抽屜上送出鍵盤事件，模擬焦點在抽屜內時的 Tab／Escape。 */
async function pressInDrawer(key: string, shiftKey = false): Promise<void> {
  const target = document.activeElement ?? document.body
  target.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true, cancelable: true }))
  await nextTick()
  await nextTick()
}

/** 以實際 document 掛載 MainLayout，讓焦點與 inert 屬性可被觀察。 */
async function mountAttachedLayout() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<div />' } },
      { path: '/:pathMatch(.*)*', component: { template: '<div />' } },
    ],
  })
  await router.push('/')
  await router.isReady()
  const attached = mount(MainLayout, {
    attachTo: document.body,
    global: {
      plugins: [router],
      provide: { darkMode: { isDark: ref(false), toggle: vi.fn() } },
      stubs: { ExchangeRateDialog: { template: '<div />' }, RouterView: { template: '<p>頁面內容</p>' } },
    },
  })
  await nextTick()
  return attached
}

describe('MainLayout mobile drawer keyboard access', () => {
  it('names the mobile header controls', async () => {
    setViewportWidth(375)
    const wrapper = await mountAttachedLayout()
    await resizeTo(375)

    const menu = wrapper.get('button[aria-label="開啟選單"]')
    expect(menu.attributes('aria-expanded')).toBe('false')
    expect(menu.attributes('aria-controls')).toBe('mobile-navigation')
    expect(wrapper.find('header button[aria-label="切換為深色模式"]').exists()).toBe(true)
    wrapper.unmount()
  })

  it('moves focus into the drawer, isolates the background, cycles Tab and returns focus on Escape', async () => {
    setViewportWidth(375)
    const wrapper = await mountAttachedLayout()
    await resizeTo(375)
    const menu = wrapper.get('button[aria-label="開啟選單"]')
    ;(menu.element as HTMLButtonElement).focus()
    await menu.trigger('click')
    await nextTick()
    await nextTick()

    const drawer = wrapper.get('#mobile-navigation')
    expect(drawer.attributes('role')).toBe('dialog')
    expect(drawer.attributes('aria-modal')).toBe('true')
    expect(menu.attributes('aria-expanded')).toBe('true')
    expect(document.activeElement?.getAttribute('aria-label')).toBe('關閉選單')
    expect(wrapper.get('header').attributes('inert')).toBeDefined()
    expect(wrapper.get('[data-testid="mobile-content"]').attributes('inert')).toBeDefined()

    const focusables = drawer.findAll('a[href], button:not([disabled])').map(item => item.element as HTMLElement)
    const first = focusables[0]
    const last = focusables.at(-1)!
    expect(first.getAttribute('aria-label')).toBe('關閉選單')
    last.focus()
    await pressInDrawer('Tab')
    expect(document.activeElement).toBe(first)
    await pressInDrawer('Tab', true)
    expect(document.activeElement).toBe(last)

    await pressInDrawer('Escape')
    expect(drawer.classes()).toContain('hidden')
    expect(wrapper.get('header').attributes('inert')).toBeUndefined()
    expect(wrapper.get('[data-testid="mobile-content"]').attributes('inert')).toBeUndefined()
    expect(document.activeElement).toBe(menu.element)
    wrapper.unmount()
  })

  it('returns focus after the close button and releases isolation when switching to desktop', async () => {
    setViewportWidth(375)
    const wrapper = await mountAttachedLayout()
    await resizeTo(375)
    const menu = wrapper.get('button[aria-label="開啟選單"]')
    await menu.trigger('click')
    await nextTick()
    await wrapper.get('button[aria-label="關閉選單"]').trigger('click')
    await nextTick()
    await nextTick()
    expect(document.activeElement).toBe(menu.element)

    await menu.trigger('click')
    await nextTick()
    expect(wrapper.get('[data-testid="mobile-content"]').attributes('inert')).toBeDefined()
    await resizeTo(1280)
    expect(wrapper.find('[inert]').exists()).toBe(false)
    expect(wrapper.find('#mobile-navigation').exists()).toBe(false)

    await resizeTo(375)
    expect(wrapper.find('[inert]').exists()).toBe(false)
    expect(wrapper.get('#mobile-navigation').classes()).toContain('hidden')
    wrapper.unmount()
  })
})
