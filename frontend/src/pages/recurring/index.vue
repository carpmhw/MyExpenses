<script setup lang="ts">
import { computed, inject, ref, watch } from 'vue'
import { ApiError, api } from '../../api'
import type {
  RecurringConfirmRequest,
  RecurringOccurrenceResult,
  RecurringPendingItem,
  RecurringRule,
  RecurringRulePreview,
  RecurringRuleRequest,
} from '../../types'
import Button from '../../components/ui/Button.vue'
import Card from '../../components/ui/Card.vue'
import ConfirmDialog from '../../components/ui/ConfirmDialog.vue'
import Input from '../../components/ui/Input.vue'
import Modal from '../../components/ui/Modal.vue'
import QueryState from '../../components/ui/QueryState.vue'
import RecurringConfirmForm from '../../components/recurring/RecurringConfirmForm.vue'
import RecurringRuleForm from '../../components/recurring/RecurringRuleForm.vue'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import { useAuth } from '../../composables/useAuth'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useBusinessDayRefresh } from '../../composables/useBusinessDayRefresh'
import { guardAmountEdit, useAmountEditorLock } from '../../composables/usePrivacyMode'
import { useTimeZone } from '../../composables/useTimeZone'
import { formatMoney } from '../../utils/format'
import { createIdempotencyKeyState } from '../../utils/idempotency'
import { describeCadence, recurringKindLabels, recurringStatusLabels } from '../../utils/recurring'
import { formatDateOnly } from '../../utils/timezone'

const PENDING_PAGE_SIZE = 20
const HISTORY_PAGE_SIZE = 20

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const timeZone = useTimeZone()

const pendingPage = ref(1)
const pending = useAsyncQuery({
  key: () => ['recurring-pending', pendingPage.value],
  query: ({ signal }) => api.recurringTransactions.pending(pendingPage.value, PENDING_PAGE_SIZE, { signal }),
  isEmpty: page => page.total === 0,
})
const rules = useAsyncQuery({
  key: () => ['recurring-rules'],
  query: ({ signal }) => api.recurringTransactions.list({ signal }),
  isEmpty: items => items.length === 0,
})
const history = useAsyncQuery({
  key: () => ['recurring-history'],
  query: ({ signal }) => api.recurringTransactions.history(1, HISTORY_PAGE_SIZE, { signal }),
  isEmpty: page => page.total === 0,
})
// 規則與確認草稿需要的參照清單；失敗時仍可瀏覽與略過，只有編輯需要重試。
const references = useAsyncQuery({
  key: () => ['recurring-references'],
  /** 三組選項都取齊後才允許判斷參照是否有效。 */
  query: async ({ signal }) => {
    const [categories, paymentMethods, creditCards] = await Promise.all([
      api.categories.all({ signal }),
      api.paymentMethods.all({ signal }),
      api.creditCards.all({ signal }),
    ])
    return { categories, paymentMethods, creditCards }
  },
})

const subscriptions = computed(() => (rules.data.value ?? []).filter(rule => rule.isSubscription))
const pendingPageCount = computed(() => Math.max(1, Math.ceil((pending.data.value?.total ?? 0) / PENDING_PAGE_SIZE)))
/** 只依最新成功結果縮頁，避免換頁載入時誤回首頁；由查詢鍵變更載入有效頁。 */
watch([pending.data, pending.status], ([, status]) => {
  if (status !== 'success' && status !== 'empty') return
  if (pendingPage.value > pendingPageCount.value) pendingPage.value = pendingPageCount.value
})
const ruleById = computed(() => new Map((rules.data.value ?? []).map(rule => [rule.id, rule])))

/** 處理後同步待辦、規則（待辦數與年度實際值）與紀錄。 */
async function refreshAll(): Promise<void> {
  await Promise.all([pending.refresh(), rules.refresh(), history.refresh()])
}
useBusinessDayRefresh(refreshAll)

/** 本年度估算依據，例如「NT$ 100 × 1 期、NT$ 130 × 10 期」；金額遮蔽時一併隱藏。 */
function estimateBasis(rule: RecurringRule): string {
  const basis = rule.annualEstimate.basis
  return basis.length === 0 ? '本年度沒有預計的期數' : basis.map(item => `${formatMoney(item.amount)} × ${item.count} 期`).join('、')
}

/** 參照失效時提示確認前需重選。 */
function hasInvalidReference(item: { references: RecurringRule['references'] }): boolean {
  return Object.values(item.references).includes('Invalid')
}

/** API 錯誤的使用者訊息。 */
function errorMessage(error: unknown, fallback: string): string {
  return error instanceof ApiError ? error.userMessage : fallback
}

// ── 新增規則：先預覽回溯待辦，再建立 ──
const createOpen = ref(false)
useAmountEditorLock(createOpen)
const createKey = ref(0)
const draftRule = ref<RecurringRuleRequest | null>(null)
const preview = ref<RecurringRulePreview | null>(null)
const previewMutation = useAsyncMutation<RecurringRuleRequest, RecurringRulePreview>({
  mutate: data => api.recurringTransactions.preview(data),
})
const createMutation = useAsyncMutation<RecurringRuleRequest, RecurringRule>({
  mutate: data => api.recurringTransactions.create(data),
})
const creating = computed(() => previewMutation.status.value === 'submitting' || createMutation.status.value === 'submitting')
const createServerErrors = computed(() => {
  const error = previewMutation.error.value ?? createMutation.error.value
  return error instanceof ApiError ? error.fieldErrors : {}
})
const createErrorMessage = computed(() => {
  const error = previewMutation.error.value ?? createMutation.error.value
  if (!error) return null
  if (error instanceof ApiError && Object.keys(error.fieldErrors).length > 0) return '請修正標示的欄位。'
  return errorMessage(error, '規則儲存失敗，請重試。')
})

/** 開啟新增；含金額欄位，金額遮蔽時不可開啟。 */
function openCreate(): void {
  if (!guardAmountEdit(toast.error)) return
  previewMutation.reset()
  createMutation.reset()
  draftRule.value = null
  preview.value = null
  createKey.value += 1
  createOpen.value = true
  if (references.status.value === 'error' || references.status.value === 'stale') void references.retry()
}

/** 第一步：伺服器驗證並回報起日回溯會立即產生幾筆待辦；此時尚未寫入。 */
async function requestPreview(data: RecurringRuleRequest): Promise<void> {
  try {
    preview.value = await previewMutation.submit(data)
  } catch {
    return
  }
  draftRule.value = data
}

/** 第二步：建立規則；回溯的到期項目成為待辦，不會自動記帳。 */
async function createRule(): Promise<void> {
  if (!draftRule.value) return
  try {
    await createMutation.submit(draftRule.value)
  } catch {
    return
  }
  createOpen.value = false
  toast.success('規則已建立')
  await refreshAll()
}

/** 返回修改：保留表單內容並回到第一步。 */
function backToForm(): void {
  draftRule.value = null
  preview.value = null
}

/** 送出期間不允許關閉。 */
function handleCreateOpenChange(open: boolean): void {
  if (!open && creating.value) return
  createOpen.value = open
}

// ── 修改金額與描述：隔天生效 ──
const changeOpen = ref(false)
useAmountEditorLock(changeOpen)
const changing = ref<RecurringRule | null>(null)
const changeAmount = ref('')
const changeDescription = ref('')
const changeMutation = useAsyncMutation<{ id: number; amount: number; description: string }, RecurringRule>({
  mutate: input => api.recurringTransactions.update(input.id, { amount: input.amount, description: input.description }),
})
const changeServerErrors = computed(() => changeMutation.error.value instanceof ApiError ? changeMutation.error.value.fieldErrors : {})

/** 開啟修改；預填目前或已排定的下一版內容。 */
function openChange(rule: RecurringRule): void {
  if (!guardAmountEdit(toast.error)) return
  changeMutation.reset()
  changing.value = rule
  changeAmount.value = String(rule.scheduledChange?.amount ?? rule.amount)
  changeDescription.value = rule.scheduledChange?.description ?? rule.description
  changeOpen.value = true
}

/** 送出修改；今天及以前的到期項目沿用舊內容。 */
async function submitChange(): Promise<void> {
  const target = changing.value
  if (!target) return
  try {
    await changeMutation.submit({ id: target.id, amount: Number(changeAmount.value), description: changeDescription.value.trim() })
  } catch {
    return
  }
  changeOpen.value = false
  toast.success('修改已排定，明天起生效')
  await rules.refresh()
}

// ── 暫停、恢復、終止 ──
const statusMutation = useAsyncMutation<{ id: number; action: 'pause' | 'resume' | 'terminate' }, RecurringRule>({
  mutate: input => api.recurringTransactions[input.action](input.id),
})
const terminating = ref<RecurringRule | null>(null)
const terminateOpen = ref(false)
const statusMessages = { pause: '規則已暫停，今天到期的項目仍保留', resume: '規則已恢復，明天起依原日期繼續', terminate: '規則已終止，之後不再產生' } as const

/** 套用狀態變更並重新整理。 */
async function changeStatus(rule: RecurringRule, action: 'pause' | 'resume' | 'terminate'): Promise<void> {
  try {
    await statusMutation.submit({ id: rule.id, action })
  } catch (error) {
    toast.error(errorMessage(error, '狀態更新失敗，請重試。'))
    return
  }
  toast.success(statusMessages[action])
  await refreshAll()
}

/** 開啟終止確認；確認對話框先送出關閉再送出確認，目標另外保存。 */
function confirmTerminate(rule: RecurringRule): void {
  terminating.value = rule
  terminateOpen.value = true
}

/** 執行終止。 */
async function doTerminate(): Promise<void> {
  if (terminating.value) await changeStatus(terminating.value, 'terminate')
  terminating.value = null
}

// ── 逐期確認與略過 ──
const confirmOpen = ref(false)
useAmountEditorLock(confirmOpen)
const confirming = ref<RecurringPendingItem | null>(null)
const confirmFormKey = ref(0)
const confirmKeys = createIdempotencyKeyState()
type ConfirmCommand = {
  item: RecurringPendingItem
  draft: RecurringConfirmRequest
  key: string
  references: typeof references.data.value
  keyConflict?: boolean
}
const unresolved = ref(new Map<string, ConfirmCommand>())

/** 登出會先清除本機工作階段，無須等待路由完成切換。 */
watch(useAuth().authState, state => {
  if (state !== 'guest') return
  unresolved.value.clear()
  confirmOpen.value = false
  confirming.value = null
  confirmKeys.clear()
})

/** 入帳日期可由使用者修改，重試必須依原到期日識別。 */
function occurrenceKey(item: RecurringPendingItem): string {
  return `${item.ruleId}:${item.dueDate}`
}

const retryCommand = computed(() => confirming.value ? unresolved.value.get(occurrenceKey(confirming.value)) : undefined)
const confirmReferences = computed(() => retryCommand.value?.references ?? references.data.value)
const confirmMutation = useAsyncMutation<ConfirmCommand, RecurringOccurrenceResult>({
  /** 原命令可跨表單重開，不依賴目前草稿欄位或新產生的鍵。 */
  mutate: ({ item, draft, key }) => api.recurringTransactions.confirm(item.ruleId, item.dueDate, draft, key),
  /** 只有明確的拒絕或終態才能解除原命令鎖定。 */
  classifyError: error => ({
    uncertain: !(error instanceof ApiError && (
      [400, 401, 403, 404, 422].includes(error.status ?? 0)
      || (error.status === 409 && ['occurrence_processed', 'occurrence_not_due'].includes(error.code ?? ''))
    )),
  }),
})
const confirmSubmitting = computed(() => confirmMutation.status.value === 'submitting')
const confirmServerErrors = computed(() => confirmMutation.error.value instanceof ApiError ? confirmMutation.error.value.fieldErrors : {})
/** 重開後仍須提示尚未核實的入帳結果。 */
const confirmErrorMessage = computed(() => {
  const error = confirmMutation.error.value
  if (retryCommand.value?.keyConflict) return '入帳鍵衝突。請核對最近處理紀錄與帳目，系統不會自動換鍵。'
  if (retryCommand.value) return '無法確認是否已入帳。請按「以相同內容重試」，系統不會重複記帳。'
  if (!error) return null
  if (error instanceof ApiError && error.status === 404) return `${error.userMessage}。請重新選擇失效的項目後再確認。`
  return errorMessage(error, '確認失敗，請重試。')
})

/** 已送出且結果未明的期別沿用原命令，其他期別才開新草稿。 */
function openConfirm(item: RecurringPendingItem): void {
  if (!guardAmountEdit(toast.error)) return
  confirmMutation.reset()
  const saved = unresolved.value.get(occurrenceKey(item))
  if (!saved) confirmKeys.begin()
  confirming.value = saved?.item ?? item
  confirmFormKey.value += 1
  confirmOpen.value = true
  if (saved || references.status.value === 'error' || references.status.value === 'stale') void references.refresh()
}

/** 送出確認；結果不明時保留原鍵與內容，重試會回放同一結果。已被處理時重新整理待辦。 */
async function submitConfirm(draft: RecurringConfirmRequest): Promise<void> {
  const item = confirming.value
  if (!item || confirmSubmitting.value) return
  const id = occurrenceKey(item)
  const command: ConfirmCommand = retryCommand.value ?? {
    references: references.data.value,
    item, draft: { ...draft }, key: confirmKeys.prepare({ ruleId: item.ruleId, dueDate: item.dueDate, ...draft }),
  }
  try {
    await confirmMutation.submit(command)
  } catch (error) {
    if (!confirming.value) return
    if (confirmMutation.uncertain.value) {
      if (error instanceof ApiError && error.code === 'idempotency_conflict') command.keyConflict = true
      unresolved.value.set(id, command)
    } else {
      unresolved.value.delete(id)
      if (error instanceof ApiError && error.status === 409 && error.code === 'occurrence_processed') {
        confirmOpen.value = false
        toast.error('此期已處理，請核對最近處理紀錄。')
      }
    }
    if (confirmMutation.uncertain.value || (error instanceof ApiError && error.status === 409)) await refreshAll()
    return
  }
  unresolved.value.delete(id)
  confirmKeys.clear()
  confirmOpen.value = false
  toast.success(item.kind === 'CreditCard' ? '已建立刷卡紀錄' : '已記帳')
  await refreshAll()
}

/** 暫時關閉只卸載表單，未明命令仍由管理頁保留。 */
function handleConfirmOpenChange(open: boolean): void {
  if (!open && confirmSubmitting.value) return
  confirmOpen.value = open
}

const skipping = ref<RecurringPendingItem | null>(null)
const skipOpen = ref(false)
const skipMutation = useAsyncMutation<RecurringPendingItem, RecurringOccurrenceResult>({
  mutate: item => api.recurringTransactions.skip(item.ruleId, item.dueDate),
})

/** 結果未明時不能以略過覆蓋原命令。 */
function confirmSkip(item: RecurringPendingItem): void {
  if (unresolved.value.has(occurrenceKey(item))) return
  skipping.value = item
  skipOpen.value = true
}

/** 略過不記帳；若其他裝置已先入帳，也須刷新以移除過期的待辦。 */
async function doSkip(): Promise<void> {
  const target = skipping.value
  if (!target) return
  try {
    await skipMutation.submit(target)
  } catch (error) {
    toast.error(errorMessage(error, '略過失敗，請重試。'))
    if (error instanceof ApiError && error.status === 409) await refreshAll()
    return
  } finally {
    skipping.value = null
  }
  toast.success('已略過這一期')
  await refreshAll()
}
</script>

<template>
  <div class="p-4 lg:p-6 space-y-4 md:space-y-6">
    <div class="flex items-center justify-between gap-3">
      <div class="min-w-0">
        <h1 class="text-2xl font-bold text-text-primary">固定收支</h1>
        <p class="hidden text-xs text-text-secondary mt-1 md:block">依週期提醒收入、支出與訂閱，每期確認後才記帳 · Recurring</p>
      </div>
      <Button class="shrink-0" @click="openCreate">+ 新增規則</Button>
    </div>

    <Card v-if="unresolved.size" class="max-md:p-3">
      <section aria-labelledby="recurring-unresolved-heading">
        <h2 id="recurring-unresolved-heading" class="text-base font-bold text-text-primary">入帳結果待確認</h2>
        <p class="my-2 text-sm text-text-secondary">離開本頁、重新整理或登出會清除重試資料。之後請先核對處理紀錄與帳目。</p>
        <ul class="divide-y divide-border-default">
          <li v-for="[id, command] in unresolved" :key="id" class="flex items-center justify-between gap-3 py-2">
            <span class="wrap-anywhere">{{ command.draft.description }} · {{ formatDateOnly(command.item.dueDate) }} 到期</span>
            <Button variant="ghost" class="min-h-11 shrink-0" :aria-label="`核對 ${command.draft.description} ${command.item.dueDate}`" @click="openConfirm(command.item)">核對</Button>
          </li>
        </ul>
      </section>
    </Card>

    <Card class="max-md:p-3">
      <section aria-labelledby="recurring-pending-heading" :aria-busy="pending.status.value === 'loading' ? 'true' : undefined">
        <h2 id="recurring-pending-heading" class="mb-3 text-base font-bold text-text-primary">
          待確認<span v-if="pending.data.value" class="ml-2 text-sm font-normal text-text-secondary">共 {{ pending.data.value.total }} 筆</span>
        </h2>
        <QueryState
          :status="pending.status.value"
          error-message="待確認項目載入失敗，請重試。"
          empty-message="目前沒有待確認的項目。"
          :last-success-at="pending.lastSuccessAt.value"
          :retry="pending.retry"
        >
          <ul class="divide-y divide-border-default">
            <li v-for="item in pending.data.value?.items ?? []" :key="`${item.ruleId}-${item.dueDate}`" class="flex flex-col gap-2 py-3 sm:flex-row sm:items-center">
              <div class="min-w-0 flex-1">
                <p class="flex flex-wrap items-center gap-2">
                  <span class="font-medium text-text-primary wrap-anywhere">{{ item.description }}</span>
                  <span class="inline-flex items-center rounded-md bg-bg-raised px-2 py-0.5 text-xs text-text-secondary">{{ recurringKindLabels[item.kind] }}</span>
                </p>
                <p class="text-sm text-text-secondary tabular-nums">{{ formatDateOnly(item.dueDate) }} 到期 · {{ formatMoney(item.amount) }}</p>
                <p v-if="hasInvalidReference(item)" class="text-xs text-color-warning-text">部分類別、支付方式或信用卡已失效，確認時須重新選擇</p>
              </div>
              <div class="-mr-2 flex shrink-0 items-center gap-1">
                <Button variant="ghost" class="min-h-11" :aria-label="`確認 ${item.description} ${item.dueDate}`" @click="openConfirm(item)">確認</Button>
                <Button variant="ghost" class="min-h-11" :disabled="unresolved.has(occurrenceKey(item))" :aria-label="`略過 ${item.description} ${item.dueDate}`" @click="confirmSkip(item)">略過</Button>
              </div>
            </li>
          </ul>
          <nav v-if="pendingPageCount > 1" aria-label="待確認分頁" class="mt-3 flex items-center justify-end gap-2 text-sm text-text-secondary">
            <Button variant="ghost" :disabled="pendingPage <= 1" @click="pendingPage--">上一頁</Button>
            <span>{{ pendingPage }} / {{ pendingPageCount }}</span>
            <Button variant="ghost" :disabled="pendingPage >= pendingPageCount" @click="pendingPage++">下一頁</Button>
          </nav>
        </QueryState>
      </section>
    </Card>

    <Card class="max-md:p-3">
      <section aria-labelledby="recurring-subscriptions-heading">
        <h2 id="recurring-subscriptions-heading" class="mb-3 text-base font-bold text-text-primary">訂閱</h2>
        <QueryState
          :status="rules.status.value"
          error-message="規則載入失敗，請重試。"
          empty-message="尚無規則。"
          :last-success-at="rules.lastSuccessAt.value"
          :retry="rules.retry"
        >
          <p v-if="subscriptions.length === 0" class="text-sm text-text-secondary">尚無訂閱。新增支出或刷卡規則時可標記為訂閱。</p>
          <ul v-else class="divide-y divide-border-default" aria-label="訂閱清單">
            <li v-for="rule in subscriptions" :key="rule.id" class="py-3 space-y-1">
              <p class="flex flex-wrap items-center gap-2">
                <span class="font-medium text-text-primary wrap-anywhere">{{ rule.description }}</span>
                <span class="inline-flex items-center rounded-md bg-bg-raised px-2 py-0.5 text-xs text-text-secondary">{{ recurringStatusLabels[rule.status] }}</span>
              </p>
              <p class="text-sm text-text-secondary tabular-nums">
                {{ describeCadence(rule.intervalUnit, rule.intervalCount) }} {{ formatMoney(rule.amount) }} ·
                {{ rule.nextDueDate ? `下次續訂 ${formatDateOnly(rule.nextDueDate)}` : '沒有下次續訂' }}<template v-if="rule.pendingCount > 0"> · {{ rule.pendingCount }} 筆待確認</template>
              </p>
              <p class="text-sm text-text-primary tabular-nums">
                {{ rule.annualEstimate.year }} 年預估 {{ formatMoney(rule.annualEstimate.plannedAmount) }}
                <span class="text-text-secondary">（{{ estimateBasis(rule) }}；依目前規則推估，已略過不計）</span>
              </p>
              <p class="text-sm text-text-secondary tabular-nums">實際已入帳 {{ formatMoney(rule.annualEstimate.actualAmount) }}（{{ rule.annualEstimate.actualCount }} 筆）</p>
            </li>
          </ul>
        </QueryState>
      </section>
    </Card>

    <Card class="max-md:p-3">
      <section aria-labelledby="recurring-rules-heading">
        <h2 id="recurring-rules-heading" class="mb-3 text-base font-bold text-text-primary">全部規則</h2>
        <QueryState
          :status="rules.status.value"
          error-message="規則載入失敗，請重試。"
          empty-message="尚無規則。按右上角新增固定收入、支出或訂閱。"
          :last-success-at="rules.lastSuccessAt.value"
          :retry="rules.retry"
        >
          <ul class="divide-y divide-border-default">
            <li v-for="rule in rules.data.value ?? []" :key="rule.id" class="flex flex-col gap-2 py-3 sm:flex-row sm:items-center">
              <div class="min-w-0 flex-1">
                <p class="flex flex-wrap items-center gap-2">
                  <span class="font-medium text-text-primary wrap-anywhere">{{ rule.description }}</span>
                  <span class="inline-flex items-center rounded-md bg-bg-raised px-2 py-0.5 text-xs text-text-secondary">{{ recurringKindLabels[rule.kind] }}</span>
                  <span class="inline-flex items-center rounded-md bg-bg-raised px-2 py-0.5 text-xs text-text-secondary">{{ recurringStatusLabels[rule.status] }}</span>
                </p>
                <p class="text-sm text-text-secondary tabular-nums">
                  {{ describeCadence(rule.intervalUnit, rule.intervalCount) }} · {{ formatMoney(rule.amount) }} · {{ formatDateOnly(rule.startDate) }} 起<template v-if="rule.endDate">，至 {{ formatDateOnly(rule.endDate) }}</template>
                </p>
                <p v-if="rule.scheduledChange" class="text-xs text-text-secondary tabular-nums">
                  {{ formatDateOnly(rule.scheduledChange.effectiveFrom) }} 起改為 {{ formatMoney(rule.scheduledChange.amount) }}「{{ rule.scheduledChange.description }}」
                </p>
              </div>
              <div v-if="rule.status === 'Active' || rule.status === 'Paused'" class="-mr-2 flex shrink-0 flex-wrap items-center gap-1">
                <Button variant="ghost" class="min-h-11" :aria-label="`修改 ${rule.description}`" @click="openChange(rule)">修改</Button>
                <Button v-if="rule.status === 'Active'" variant="ghost" class="min-h-11" :aria-label="`暫停 ${rule.description}`" @click="changeStatus(rule, 'pause')">暫停</Button>
                <Button v-else variant="ghost" class="min-h-11" :aria-label="`恢復 ${rule.description}`" @click="changeStatus(rule, 'resume')">恢復</Button>
                <Button variant="ghost" class="min-h-11 text-color-expense-text" :aria-label="`終止 ${rule.description}`" @click="confirmTerminate(rule)">終止</Button>
              </div>
            </li>
          </ul>
        </QueryState>
      </section>
    </Card>

    <Card class="max-md:p-3">
      <section aria-labelledby="recurring-history-heading">
        <h2 id="recurring-history-heading" class="mb-3 text-base font-bold text-text-primary">最近處理紀錄</h2>
        <QueryState
          :status="history.status.value"
          error-message="處理紀錄載入失敗，請重試。"
          empty-message="尚無處理紀錄。"
          :last-success-at="history.lastSuccessAt.value"
          :retry="history.retry"
        >
          <ul class="divide-y divide-border-default text-sm">
            <li v-for="item in history.data.value?.items ?? []" :key="`${item.ruleId}-${item.dueDate}`" class="flex flex-wrap items-center gap-2 py-2">
              <span class="tabular-nums text-text-secondary">{{ formatDateOnly(item.dueDate) }}</span>
              <span class="text-text-primary wrap-anywhere">{{ item.description }}</span>
              <span class="text-text-secondary">{{ item.status === 'Confirmed' ? '已確認' : '已略過' }}</span>
              <span v-if="item.status === 'Confirmed' && !item.sourceAvailable" class="text-xs text-color-warning-text">紀錄已刪除</span>
              <span class="ml-auto text-xs text-text-secondary">{{ timeZone.formatDateTime(item.processedAtUtc) }}</span>
            </li>
          </ul>
        </QueryState>
      </section>
    </Card>

    <Modal
      :open="createOpen"
      :title="draftRule ? '確認新增規則' : '新增規則'"
      description="設定類型、金額與週期；每期確認後才會記帳"
      size="lg"
      mobile-full-screen
      :close-disabled="creating"
      @update:open="handleCreateOpenChange"
    >
      <div v-if="references.status.value === 'error' || references.status.value === 'stale'" role="alert" class="mb-4 flex items-center justify-between gap-3 rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
        <span>類別、支付方式或信用卡資料載入失敗，請重試。</span>
        <Button type="button" variant="ghost" @click="references.retry">重試</Button>
      </div>
      <p v-if="createErrorMessage" role="alert" class="mb-4 rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text">
        {{ createErrorMessage }}
      </p>
      <div v-show="!draftRule">
        <RecurringRuleForm
          v-if="createOpen"
          :key="createKey"
          :today="timeZone.getToday()"
          :categories="references.data.value?.categories ?? []"
          :payment-methods="references.data.value?.paymentMethods ?? []"
          :credit-cards="references.data.value?.creditCards ?? []"
          :references-ready="references.data.value !== undefined"
          :submitting="creating"
          :server-errors="createServerErrors"
          @submit="requestPreview"
          @cancel="handleCreateOpenChange(false)"
        />
      </div>
      <div v-if="draftRule && preview" class="space-y-4" data-testid="recurring-preview">
        <p class="text-sm text-text-primary">
          <template v-if="preview.pendingCount > 0">
            起始日在過去，建立後會立即產生 <strong>{{ preview.pendingCount }} 筆待確認</strong>（最早 {{ formatDateOnly(preview.firstPendingDate!) }}），需要逐筆確認或略過，不會自動記帳。
          </template>
          <template v-else>建立後不會產生已到期的待確認項目。</template>
        </p>
        <p class="text-sm text-text-secondary">{{ preview.nextDueDate ? `下一次日期：${formatDateOnly(preview.nextDueDate)}` : '之後沒有新的日期' }}</p>
        <div class="flex justify-end gap-3 pt-2">
          <Button type="button" variant="ghost" :disabled="creating" @click="backToForm">返回修改</Button>
          <Button type="button" :loading="creating" @click="createRule">建立規則</Button>
        </div>
      </div>
    </Modal>

    <Modal
      :open="changeOpen"
      title="修改規則"
      description="修改金額與描述，明天起生效；今天及以前的到期項目沿用原內容"
      :close-disabled="changeMutation.status.value === 'submitting'"
      @update:open="changeOpen = $event"
    >
      <form class="space-y-4" novalidate @submit.prevent="submitChange">
        <p v-if="changeMutation.error.value && Object.keys(changeServerErrors).length === 0" role="alert" class="rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text">
          {{ errorMessage(changeMutation.error.value, '修改失敗，請重試。') }}
        </p>
        <div>
          <label for="change-amount" class="block text-sm font-medium text-text-primary mb-1">每期金額</label>
          <Input id="change-amount" v-model="changeAmount" type="number" inputmode="decimal" step="0.01" :min="0" :error="changeServerErrors.amount?.join('；')" />
        </div>
        <div>
          <label for="change-description" class="block text-sm font-medium text-text-primary mb-1">描述</label>
          <Input id="change-description" v-model="changeDescription" :error="changeServerErrors.description?.join('；')" />
        </div>
        <p class="text-xs text-text-secondary">類型、週期與參照無法修改；需要時請終止後另建規則。</p>
        <div class="flex justify-end gap-3 pt-2">
          <Button type="button" variant="ghost" @click="changeOpen = false">取消</Button>
          <Button type="submit" :loading="changeMutation.status.value === 'submitting'">儲存</Button>
        </div>
      </form>
    </Modal>

    <Modal
      :open="confirmOpen"
      :title="confirming ? `確認「${confirming.description}」` : '確認入帳'"
      description="檢查這一期的金額與日期，確認後才會記帳"
      size="lg"
      mobile-full-screen
      :close-disabled="confirmSubmitting"
      @update:open="handleConfirmOpenChange"
    >
      <p v-if="retryCommand" class="mb-3 text-sm text-text-secondary">暫時關閉後可從「入帳結果待確認」重開。離開本頁、重新整理或登出會清除重試資料。</p>
      <div v-else-if="references.status.value === 'error' || references.status.value === 'stale'" role="alert" class="mb-4 flex items-center justify-between gap-3 rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
        <span>類別、支付方式或信用卡資料載入失敗，請重試。</span>
        <Button type="button" variant="ghost" @click="references.retry">重試</Button>
      </div>
      <p v-if="confirmErrorMessage" role="alert" class="mb-4 rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text">
        {{ confirmErrorMessage }}
      </p>
      <p v-if="confirming && ruleById.get(confirming.ruleId)?.status === 'Paused'" class="mb-4 text-sm text-text-secondary">此規則目前暫停中，這一期在暫停前已到期。</p>
      <RecurringConfirmForm
        v-if="confirmOpen && confirming"
        :key="confirmFormKey"
        :item="confirming"
        :categories="confirmReferences?.categories ?? []"
        :payment-methods="confirmReferences?.paymentMethods ?? []"
        :credit-cards="confirmReferences?.creditCards ?? []"
        :references-ready="confirmReferences !== undefined"
        :submitting="confirmSubmitting"
        :server-errors="confirmServerErrors"
        :retry-draft="retryCommand?.draft"
        @submit="submitConfirm"
        @cancel="handleConfirmOpenChange(false)"
      />
    </Modal>

    <ConfirmDialog
      :open="skipOpen"
      title="略過這一期"
      :description="`確定要略過「${skipping?.description ?? ''}」${skipping ? formatDateOnly(skipping.dueDate) : ''} 這一期嗎？略過後不會記帳，也不再提示。`"
      variant="warning"
      confirm-text="略過"
      @update:open="skipOpen = $event"
      @confirm="doSkip"
    />

    <ConfirmDialog
      :open="terminateOpen"
      title="終止規則"
      :description="`確定要終止「${terminating?.description ?? ''}」嗎？今天到期的項目仍保留，之後不再產生，終止後無法恢復。`"
      variant="danger"
      confirm-text="終止"
      @update:open="terminateOpen = $event"
      @confirm="doTerminate"
    />
  </div>
</template>
