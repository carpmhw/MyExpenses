import { afterEach, beforeEach, vi } from 'vitest'
import { clearQueryHistory } from '../src/composables/useRouteQueryState'
import { useWorkspacePreferences } from '../src/composables/useWorkspacePreferences'
import { clearPrivacyMode } from '../src/composables/usePrivacyMode'

// Resets browser globals between component and composable tests.
beforeEach(() => {
  localStorage.clear()
  // 查詢條件以模組狀態保存於工作階段，測試之間不得互相沿用。
  clearQueryHistory()
  useWorkspacePreferences().reload()
  clearPrivacyMode()
  document.body.innerHTML = ''
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    onchange: null,
    addListener: () => undefined,
    removeListener: () => undefined,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
    dispatchEvent: () => false,
  }))
  vi.stubGlobal('ResizeObserver', class {
    observe() { return undefined }
    unobserve() { return undefined }
    disconnect() { return undefined }
  })
})

// Releases browser stubs and mounted DOM after each isolated test.
afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  document.body.innerHTML = ''
})
