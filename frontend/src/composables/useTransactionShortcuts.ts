import { reactive, readonly } from 'vue'

const SHORTCUT_LIMIT = 4
const HISTORY_LIMIT = 20

// 只保存在本次工作階段的記憶體中：常用捷徑是輸入加速，不是使用者設定，重新整理後回到選單前四筆即可。
const recent = reactive({ categoryIds: [] as number[], paymentMethodIds: [] as number[] })

export const recentTransactionSelections = readonly(recent)

// 把剛使用的 id 移到最前面；保留比捷徑數更多的歷史，讓類型切換後仍有相容的近期選項。
function pushRecent(list: number[], id: number | null): void {
  if (id === null) return
  const index = list.indexOf(id)
  if (index >= 0) list.splice(index, 1)
  list.unshift(id)
  list.splice(HISTORY_LIMIT)
}

/** 交易確認寫入成功後才記錄，避免失敗或結果不明的選項出現在常用捷徑。 */
export function recordTransactionUsage(values: { categoryId: number | null; paymentMethodId: number | null }): void {
  pushRecent(recent.categoryIds, values.categoryId)
  pushRecent(recent.paymentMethodIds, values.paymentMethodId)
}

/** 從目前可選的相容選項中挑出捷徑：近期使用者優先，不足四筆時以選單順序補滿。 */
export function pickShortcuts<T extends { value: number }>(options: T[], recentIds: readonly number[]): T[] {
  const byId = new Map(options.map(option => [option.value, option]))
  const picked = recentIds.flatMap(id => byId.get(id) ?? [])
  for (const option of options) {
    if (picked.length >= SHORTCUT_LIMIT) break
    if (!picked.includes(option)) picked.push(option)
  }
  return picked.slice(0, SHORTCUT_LIMIT)
}
