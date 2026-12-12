import { onScopeDispose, readonly, ref, watch, type Ref } from 'vue'
import { configureAmountMask, MASKED_AMOUNT } from '../utils/format'

export { MASKED_AMOUNT }

const SESSION_KEY = 'myexpenses.amountsHidden'

// 隱私開關屬於登入工作階段而非持久偏好：存在 sessionStorage，重新整理仍維持，關閉分頁或登出即消失。
function readSession(): boolean {
  try {
    return sessionStorage.getItem(SESSION_KEY) === 'true'
  } catch {
    return false
  }
}

// sessionStorage 不可用時只保留在記憶體，當次仍可切換。
function writeSession(value: boolean): void {
  try {
    if (value) sessionStorage.setItem(SESSION_KEY, 'true')
    else sessionStorage.removeItem(SESSION_KEY)
  } catch {
    // 無法保存時維持記憶體狀態即可。
  }
}

const hidden = ref(readSession())
// 正在編輯或確認含金額內容的流程數；大於零時不允許切換，避免遺失草稿或在遮蔽下確認金額。
const activeAmountEditors = ref(0)

export const amountsHidden = readonly(hidden)

// 讓共用格式化函式讀取遮蔽狀態；讀取 ref 本身會被 Vue 追蹤，切換時所有金額文字自動重繪。
configureAmountMask(() => hidden.value)

export type PrivacyToggleResult = 'toggled' | 'blocked-by-editor'

/** 切換遮蔽；有含金額的編輯或確認流程進行中時拒絕切換，由呼叫端提示先完成或取消。 */
export function toggleAmountsHidden(): PrivacyToggleResult {
  if (activeAmountEditors.value > 0) return 'blocked-by-editor'
  hidden.value = !hidden.value
  writeSession(hidden.value)
  return 'toggled'
}

/** 登出或工作階段失效時解除遮蔽，避免下一位登入者沿用。 */
export function clearPrivacyMode(): void {
  hidden.value = false
  activeAmountEditors.value = 0
  writeSession(false)
}

/**
 * 進入含金額的輸入或確認流程前呼叫：遮蔽中時回傳 false，呼叫端應提示先解除遮蔽且不開啟流程（因此不會寫入）。
 */
export function canEditAmounts(): boolean {
  return !hidden.value
}

/** 頁面開啟含金額流程前的共用守門：遮蔽中時以頁面的通知函式提示並回傳 false。 */
export function guardAmountEdit(notify: (message: string) => void): boolean {
  if (canEditAmounts()) return true
  notify(AMOUNT_EDIT_BLOCKED_MESSAGE)
  return false
}

export const AMOUNT_EDIT_BLOCKED_MESSAGE = '金額目前已隱藏，請先解除遮蔽再編輯或確認含金額的資料。'
export const PRIVACY_TOGGLE_BLOCKED_MESSAGE = '請先完成或取消目前含金額的編輯，再切換金額遮蔽。'

/** 頁面以對話框開關狀態登記含金額的編輯流程；開啟期間鎖住遮蔽切換，關閉或卸載時解除。 */
export function useAmountEditorLock(open: Ref<boolean>): void {
  let holding = false
  const release = () => {
    if (holding) activeAmountEditors.value--
    holding = false
  }
  watch(open, value => {
    if (value && !holding) {
      activeAmountEditors.value++
      holding = true
    } else if (!value) {
      release()
    }
  }, { immediate: true })
  onScopeDispose(release)
}

/** 隱私模式的共用狀態與操作。 */
export function usePrivacyMode() {
  return { amountsHidden, toggle: toggleAmountsHidden }
}
