import { onMounted, readonly, ref, watch } from 'vue'
import type { Router } from 'vue-router'

export type QuickEntryKind = 'Expense' | 'Income' | 'creditCard' | 'withdrawal'

export const quickEntryOptions: { kind: QuickEntryKind; label: string; path: string }[] = [
  { kind: 'Expense', label: '支出', path: '/transactions' },
  { kind: 'Income', label: '收入', path: '/transactions' },
  { kind: 'creditCard', label: '信用卡消費', path: '/installments' },
  { kind: 'withdrawal', label: '提款', path: '/withdrawals' },
]

/**
 * 一次性新增意圖只放在記憶體：不寫入網址或瀏覽歷史，因此重新整理、返回或前進都不會重播新增；
 * 目的頁消費後立即清除。刻意不在殼層載入四套表單，沿用各頁既有新增流程與交易邊界。
 */
const pending = ref<QuickEntryKind | null>(null)

export const pendingQuickEntry = readonly(pending)

/** 設定意圖並導向目的頁；同頁時由頁面監看直接開啟，導覽被取消或被導向他處時清除意圖。 */
export async function requestQuickEntry(router: Router, kind: QuickEntryKind): Promise<void> {
  const path = quickEntryOptions.find(option => option.kind === kind)!.path
  pending.value = kind
  if (router.currentRoute.value.path === path) return
  const failure = await router.push(path)
  if (failure || router.currentRoute.value.path !== path) pending.value = null
}

/** 目的頁註冊可處理的意圖：掛載時（跨頁）與意圖變更時（同頁）消費並開啟一次新增表單。 */
export function useQuickEntryTarget(kinds: QuickEntryKind[], open: (kind: QuickEntryKind) => void): void {
  // 先清除再開啟，確保即使 open 觸發重新渲染或錯誤，也不會留下可被重播的意圖。
  function consume(): void {
    const kind = pending.value
    if (!kind || !kinds.includes(kind)) return
    pending.value = null
    open(kind)
  }
  watch(pending, consume)
  onMounted(consume)
}

/** 由應繳群組發起繳款時預選的卡片與截止月份。 */
export interface CardPaymentIntent {
  cardId: number
  dueMonth: string
}

/**
 * 繳款意圖與快速新增相同只放記憶體，不寫入網址，重新整理或返回不會重播；
 * 提款頁掛載或意圖變更時消費一次並開啟預選卡片月份的網路匯款表單。
 */
const pendingCardPayment = ref<CardPaymentIntent | null>(null)

/** 設定繳款意圖並導向提款與轉帳頁；導覽失敗時清除意圖。 */
export async function requestCardPayment(router: Router, intent: CardPaymentIntent): Promise<void> {
  pendingCardPayment.value = intent
  if (router.currentRoute.value.path === '/withdrawals') return
  const failure = await router.push('/withdrawals')
  if (failure || router.currentRoute.value.path !== '/withdrawals') pendingCardPayment.value = null
}

/** 提款頁註冊繳款意圖處理；先清除再開啟，避免錯誤時留下可重播的意圖。 */
export function useCardPaymentTarget(open: (intent: CardPaymentIntent) => void): void {
  function consume(): void {
    const intent = pendingCardPayment.value
    if (!intent) return
    pendingCardPayment.value = null
    open(intent)
  }
  watch(pendingCardPayment, consume)
  onMounted(consume)
}
