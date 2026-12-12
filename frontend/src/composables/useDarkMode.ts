import { ref, onMounted, onUnmounted } from 'vue'

/** localStorage 鍵；'true'／'false' 代表使用者覆寫，缺少代表跟隨系統。與 index.html 的防閃爍 script 共用。 */
const STORAGE_KEY = 'darkMode'

export type ThemePreference = 'light' | 'dark' | 'system'

const isDark = ref(false)
const preference = ref<ThemePreference>('system')
/** 儲存無法使用時保留在記憶體的覆寫，讓當次切換仍然生效。 */
let memoryOverride: boolean | null = null
const storageAvailable = ref(true)

/** 讀取使用者的深色模式覆寫；回傳 null 代表跟隨系統偏好。儲存被停用時改讀記憶體值。 */
function readOverride(): boolean | null {
  try {
    const stored = localStorage.getItem(STORAGE_KEY)
    return stored === null ? null : stored === 'true'
  } catch {
    return memoryOverride
  }
}

/** 寫入或移除覆寫；失敗時改存記憶體並標示本次不會保存。 */
function writeOverride(value: boolean | null): void {
  memoryOverride = value
  try {
    if (value === null) localStorage.removeItem(STORAGE_KEY)
    else localStorage.setItem(STORAGE_KEY, String(value))
    storageAvailable.value = true
  } catch {
    storageAvailable.value = false
  }
}

/**
 * 依覆寫與系統偏好套用目前配色：切換根元素 .dark class（Tailwind 色票依此切換），
 * 並同步 <meta name="color-scheme">，讓原生 UI 與尚未載入 CSS 的畫布一致。不寫入儲存。
 */
function applyScheme(override: boolean | null, systemDark: boolean) {
  isDark.value = override ?? systemDark
  preference.value = override === null ? 'system' : override ? 'dark' : 'light'
  document.documentElement.classList.toggle('dark', isDark.value)
  document.querySelector('meta[name="color-scheme"]')?.setAttribute(
    'content',
    override === null ? 'light dark' : override ? 'dark' : 'light',
  )
}

/**
 * 深色模式 composable：預設跟隨系統偏好。
 * 快捷 toggle 只在與系統不同時保存覆寫、相同則移除（恢復跟隨）；
 * 設定頁的 setPreference 則是明確選擇：固定淺色／深色即使與系統相同也保存，選「跟隨系統」才移除。
 * 同步系統偏好與其他分頁的變更。
 */
export function useDarkMode() {
  let mediaQuery: MediaQueryList | null = null

  /** 系統偏好改變時，若沒有覆寫就跟著切換；已保存的覆寫一律保留。 */
  function handleSystemChange() {
    if (mediaQuery) applyScheme(readOverride(), mediaQuery.matches)
  }

  /** 其他分頁修改覆寫（或清空儲存）時同步本分頁配色。 */
  function handleStorage(event: StorageEvent) {
    if (event.key === STORAGE_KEY || event.key === null) handleSystemChange()
  }

  /** 切換成目前畫面配色的相反；目標與系統偏好相同時移除覆寫，否則保存覆寫。 */
  function toggle() {
    const systemDark = mediaQuery?.matches ?? false
    const target = !isDark.value
    writeOverride(target === systemDark ? null : target)
    applyScheme(readOverride(), systemDark)
  }

  /** 設定頁的明確選擇：light／dark 一律保存，system 移除覆寫並立即採用系統偏好。 */
  function setPreference(next: ThemePreference) {
    writeOverride(next === 'system' ? null : next === 'dark')
    applyScheme(readOverride(), mediaQuery?.matches ?? false)
  }

  onMounted(() => {
    mediaQuery = window.matchMedia('(prefers-color-scheme: dark)')
    mediaQuery.addEventListener('change', handleSystemChange)
    window.addEventListener('storage', handleStorage)
    handleSystemChange()
  })

  onUnmounted(() => {
    mediaQuery?.removeEventListener('change', handleSystemChange)
    window.removeEventListener('storage', handleStorage)
  })

  return { isDark, preference, storageAvailable, toggle, setPreference }
}
