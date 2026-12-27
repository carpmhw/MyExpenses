import { onMounted, readonly, ref, shallowReadonly, shallowRef, watch } from 'vue'
import { ApiError, api } from '../api'
import { createIdempotencyKeyState } from '../utils/idempotency'
import type { BankAccount, CreateWithdrawalRequest, CreditCard, UnpaidPaymentItem } from '../types'

/** 送出當下的完整請求與唯讀顯示資料；重試只用這份內容，不從表單或最新期款重建。 */
export interface CardTransferDraft {
  request: CreateWithdrawalRequest
  unpaidItems: UnpaidPaymentItem[]
  account: BankAccount | null
  card: CreditCard | null
}

export interface CardTransferCommand extends CardTransferDraft {
  key: string
}

/**
 * success：已建立或回放；uncertain：可能已扣款，命令仍保留；confirmation／rejected：確定未入帳，可修正後另送；
 * terminal：原鍵已無法重試，須由使用者核對紀錄，不得自動補送。
 */
export type CardTransferOutcome = { command: CardTransferCommand } & (
  | { kind: 'success' }
  | { kind: 'uncertain'; error: unknown }
  | { kind: 'confirmation' | 'rejected' | 'terminal'; error: ApiError }
)

/**
 * 同一登入內至多一筆未決卡費匯款。放在模組層級讓命令不隨視窗或頁面消失；
 * 刻意只留記憶體，不把帳務內容寫入瀏覽器儲存或網址，因此重新載入後無法恢復。
 */
const command = shallowRef<CardTransferCommand | null>(null)
const submitting = ref(false)
const outcome = shallowRef<CardTransferOutcome | null>(null)

/** 登出或登入失效時捨棄命令；送出中的回應因不再持有命令而被忽略。 */
export function clearCardTransferCommand(): void {
  command.value = null
  submitting.value = false
  outcome.value = null
}

/**
 * 判定失敗是否能確定未入帳。後端先查同鍵收據才驗證現況，因此其 ProblemDetails 拒絕代表原命令沒有落帳；
 * 代理、限流或授權層的 4xx 只說明這次沒有處理，無法推論前一次，一律視為結果不明。
 */
function classifyFailure(held: CardTransferCommand, error: unknown): CardTransferOutcome {
  if (!(error instanceof ApiError)) return { kind: 'uncertain', command: held, error }
  if (error.code === 'result_unavailable' || error.code === 'idempotency_key_reused') return { kind: 'terminal', command: held, error }
  if (error.title === null || ![400, 404, 409, 422].includes(error.status ?? 0)) return { kind: 'uncertain', command: held, error }
  return { kind: error.code === 'confirmation_required' ? 'confirmation' : 'rejected', command: held, error }
}

/** 以原鍵原內容送出持有的命令；只有仍持有該命令時才更新狀態。 */
async function send(held: CardTransferCommand): Promise<void> {
  submitting.value = true
  let result: CardTransferOutcome
  try {
    await api.withdrawals.create(held.request, held.key)
    result = { kind: 'success', command: held }
  } catch (error) {
    result = classifyFailure(held, error)
  }
  if (command.value !== held) return
  submitting.value = false
  if (result.kind !== 'uncertain') command.value = null
  outcome.value = result
}

/** 留存快照後送出新匯款；已有未決命令時回傳原命令且不送出，避免被新匯款覆蓋。 */
function submit(draft: CardTransferDraft): CardTransferCommand {
  if (command.value) return command.value
  const request = structuredClone(draft.request)
  const held: CardTransferCommand = {
    ...draft,
    request,
    unpaidItems: draft.unpaidItems.map(item => ({ ...item })),
    key: createIdempotencyKeyState().prepare(request),
  }
  command.value = held
  void send(held)
  return held
}

/** 原樣重試未決命令；送出中不重複送出。 */
function retry(): void {
  if (command.value && !submitting.value) void send(command.value)
}

/** 未決卡費匯款的共用狀態與操作。 */
export function useCardTransferCommand() {
  return { command: shallowReadonly(command), submitting: readonly(submitting), outcome: shallowReadonly(outcome), submit, retry }
}

/** 提款頁註冊結果處理；離開頁面期間完成的結果保留到下次掛載，只消費一次。 */
export function useCardTransferOutcome(handle: (outcome: CardTransferOutcome) => void): void {
  function consume(): void {
    const result = outcome.value
    if (!result) return
    outcome.value = null
    handle(result)
  }
  watch(outcome, consume)
  onMounted(consume)
}
