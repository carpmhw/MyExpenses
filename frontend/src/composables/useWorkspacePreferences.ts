import { reactive, readonly, ref } from 'vue'
import { dateRangePresetOptions, getPresetRange, type DateRange, type DateRangePreset } from '../utils/dateRange'

export const PREFERENCES_STORAGE_KEY = 'myexpenses.preferences'
const PREFERENCES_VERSION = 1

export type Density = 'comfortable' | 'compact'
export type DefaultPeriod = 'page-default' | Exclude<DateRangePreset, 'custom'>
export type DashboardBlock = 'upcomingBills' | 'activity' | 'summary'

/** 可設為啟動頁的既有目的地；讀取時限制在此清單內，避免保存值導向不存在或公開頁面。 */
export const startPageOptions = [
  { value: '/dashboard', label: '財務總覽' },
  { value: '/transactions', label: '交易明細' },
  { value: '/installments', label: '信用卡交易' },
  { value: '/withdrawals', label: '提款與轉帳' },
  { value: '/reports', label: '報表分析' },
  { value: '/bank-accounts', label: '銀行帳戶' },
  { value: '/stocks', label: '股票' },
  { value: '/snapshots', label: '財務快照' },
] as const

export const defaultPeriodOptions: { value: DefaultPeriod; label: string }[] = [
  { value: 'page-default', label: '沿用各頁預設' },
  ...dateRangePresetOptions.filter(option => option.value !== 'custom') as { value: DefaultPeriod; label: string }[],
]

export const dashboardBlockKeys: readonly DashboardBlock[] = ['upcomingBills', 'activity', 'summary']

export interface WorkspacePreferences {
  density: Density
  startPage: string
  defaultPeriod: DefaultPeriod
  /** 使用者收合的導覽分組名稱；當前路由所在分組仍會顯示。 */
  collapsedNavGroups: string[]
  dashboardOrder: DashboardBlock[]
  hiddenDashboardBlocks: DashboardBlock[]
}

// 每次呼叫回傳新物件，避免共用陣列被修改後影響之後的預設值。
function defaultPreferences(): WorkspacePreferences {
  return {
    density: 'comfortable',
    startPage: '/dashboard',
    defaultPeriod: 'page-default',
    collapsedNavGroups: [],
    dashboardOrder: [...dashboardBlockKeys],
    hiddenDashboardBlocks: [],
  }
}

// 從不可信的儲存內容逐欄挑出已知值；任何未知或格式錯誤的欄位回到預設，其他欄位仍保留。
function sanitize(raw: unknown): WorkspacePreferences {
  const fallback = defaultPreferences()
  if (!raw || typeof raw !== 'object') return fallback
  const value = raw as Record<string, unknown>
  if (value.version !== PREFERENCES_VERSION) return fallback
  const isBlock = (item: unknown): item is DashboardBlock => dashboardBlockKeys.includes(item as DashboardBlock)
  const order = Array.isArray(value.dashboardOrder) ? value.dashboardOrder.filter(isBlock) : []
  const completeOrder = [...new Set([...order, ...dashboardBlockKeys])]
  return {
    density: value.density === 'compact' || value.density === 'comfortable' ? value.density : fallback.density,
    startPage: startPageOptions.some(option => option.value === value.startPage) ? value.startPage as string : fallback.startPage,
    defaultPeriod: defaultPeriodOptions.some(option => option.value === value.defaultPeriod) ? value.defaultPeriod as DefaultPeriod : fallback.defaultPeriod,
    collapsedNavGroups: Array.isArray(value.collapsedNavGroups) ? value.collapsedNavGroups.filter((item): item is string => typeof item === 'string') : [],
    dashboardOrder: completeOrder,
    hiddenDashboardBlocks: Array.isArray(value.hiddenDashboardBlocks) ? [...new Set(value.hiddenDashboardBlocks.filter(isBlock))] : [],
  }
}

// localStorage 是外部 I/O：停用或滿載時改用記憶體狀態，並提示本次變更不會保存。
function load(): { preferences: WorkspacePreferences; storageAvailable: boolean } {
  try {
    const stored = localStorage.getItem(PREFERENCES_STORAGE_KEY)
    return { preferences: sanitize(stored === null ? null : JSON.parse(stored)), storageAvailable: true }
  } catch {
    return { preferences: defaultPreferences(), storageAvailable: false }
  }
}

const initial = load()
const state = reactive<WorkspacePreferences>(initial.preferences)
const storageAvailable = ref(initial.storageAvailable)

// 寫入本機儲存；失敗時保留記憶體中的新值，讓切換當次仍然生效。
function persist(): void {
  try {
    localStorage.setItem(PREFERENCES_STORAGE_KEY, JSON.stringify({ version: PREFERENCES_VERSION, ...state }))
    storageAvailable.value = true
  } catch {
    storageAvailable.value = false
  }
}

/** 更新部分偏好並保存。 */
function update(patch: Partial<WorkspacePreferences>): void {
  Object.assign(state, patch)
  persist()
}

/** 恢復原首頁、密度、期間、導覽分組與總覽區塊（主題由 useDarkMode 另行回到跟隨系統）。 */
function reset(): void {
  Object.assign(state, defaultPreferences())
  persist()
}

/** 重新讀取儲存；用於其他分頁修改設定或測試重設狀態。 */
function reload(): void {
  const next = load()
  Object.assign(state, next.preferences)
  storageAvailable.value = next.storageAvailable
}

/**
 * 查詢頁的預設日期：使用者選了期間捷徑時以系統時區今天計算，否則沿用該頁原本的預設。
 * 只在沒有明確網址與最近條件時才會用到，因此變更偏好不會改動正在看的查詢。
 */
export function resolveDefaultPeriod(today: string, pageDefault: () => DateRange): DateRange {
  return state.defaultPeriod === 'page-default' ? pageDefault() : getPresetRange(state.defaultPeriod, today)
}

/** 共用的裝置端工作區偏好；與主題、隱私遮蔽分開管理。 */
export function useWorkspacePreferences() {
  return { preferences: readonly(state), storageAvailable: readonly(storageAvailable), update, reset, reload }
}
