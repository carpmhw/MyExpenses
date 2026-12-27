<script setup lang="ts">
import { ref, shallowRef, computed, onMounted, watch, inject } from 'vue'
import { ApiError, api, isRequestCancelled } from '../../api'
import type {
  BankAccount,
  CreateWithdrawalRequest,
  CreditCard,
  CurrencyCode,
  UnpaidPaymentItem,
  UpdateWithdrawalRequest,
  Withdrawal,
  WithdrawalKind,
  WithdrawalListResponse,
} from '../../types'
import Card from '../../components/ui/Card.vue'
import Button from '../../components/ui/Button.vue'
import DataTable from '../../components/ui/DataTable.vue'
import Modal from '../../components/ui/Modal.vue'
import ConfirmDialog from '../../components/ui/ConfirmDialog.vue'
import Input from '../../components/ui/Input.vue'
import Select from '../../components/ui/Select.vue'
import Icon from '../../components/ui/Icon.vue'
import { usePagination } from '../../composables/usePagination'
import { amountsHidden, guardAmountEdit, useAmountEditorLock } from '../../composables/usePrivacyMode'
import { formatCurrency } from '../../utils/format'
import { getCurrentMonthRange } from '../../utils/timezone'
import { validateDateRange, type DateRange } from '../../utils/dateRange'
import DateRangeFilter from '../../components/ui/DateRangeFilter.vue'
import { queryFields, useRouteQueryState } from '../../composables/useRouteQueryState'
import { resolveDefaultPeriod } from '../../composables/useWorkspacePreferences'
import { useTimeZone } from '../../composables/useTimeZone'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useFormDefault } from '../../composables/useFormDefault'
import { useCardPaymentTarget, useQuickEntryTarget, type CardPaymentIntent } from '../../composables/useQuickEntry'
import { useCardTransferCommand, useCardTransferOutcome, type CardTransferCommand, type CardTransferOutcome } from '../../composables/useCardTransferCommand'
import { createLatestRequestGuard } from '../../utils/latestRequest'
import { createIdempotencyKeyState } from '../../utils/idempotency'

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const timeZone = useTimeZone()

const pagination = usePagination(1, 15)

const bankAccounts = ref<BankAccount[]>([])
const bankAccountLoading = ref(false)
const bankAccountError = ref<string | null>(null)
const bankAccountGuard = createLatestRequestGuard()
const creditCards = ref<CreditCard[]>([])
const saving = ref(false)

const KIND_LABELS: Record<WithdrawalKind, string> = { Atm: 'ATM 提款', CardTransfer: '網路匯款' }

// 日期、類型、帳戶、信用卡與頁碼與網址同步；明確網址優先，其次本工作階段最近條件，最後為本月預設。
const { startDate, endDate, kind: kindFilter, bankAccountId: accountFilter, cardId: cardFilter, reset: resetQueryState } = useRouteQueryState({
  scope: 'withdrawals',
  page: pagination.page,
  fields: {
    startDate: queryFields.date(getDefaultStartDate),
    endDate: queryFields.date(getDefaultEndDate),
    kind: queryFields.oneOf(['', 'Atm', 'CardTransfer'] as const, ''),
    bankAccountId: queryFields.id(),
    cardId: queryFields.id(),
  },
  sanitize: values => validateDateRange({ start: values.startDate, end: values.endDate }, 1)
    ? { ...values, startDate: getDefaultStartDate(), endDate: getDefaultEndDate() }
    : values,
  isReady: (): boolean => withdrawalQuery.status.value === 'success' || withdrawalQuery.status.value === 'empty',
})

// 套用日期控制送出的完整區間，起迄一起更新只觸發一次查詢。
function applyDateRange(range: DateRange) {
  startDate.value = range.start
  endDate.value = range.end
}

const withdrawalQuery = useAsyncQuery<WithdrawalListResponse>({
  key: () => ['withdrawals', pagination.page.value, pagination.pageSize.value, startDate.value, endDate.value,
    kindFilter.value, accountFilter.value, cardFilter.value],
  query: ({ signal }) => api.withdrawals.list({
    page: pagination.page.value,
    pageSize: pagination.pageSize.value,
    startDate: startDate.value || undefined,
    endDate: endDate.value || undefined,
    kind: kindFilter.value || undefined,
    bankAccountId: accountFilter.value || undefined,
    cardId: cardFilter.value || undefined,
  }, { signal }),
  isEmpty: result => result.items.length === 0,
})

const withdrawals = computed(() => withdrawalQuery.data.value?.items ?? [])
const summary = computed(() => withdrawalQuery.data.value?.summary ?? null)

watch(() => withdrawalQuery.data.value?.total, total => {
  if (total !== undefined) pagination.total.value = total
})

const modalOpen = ref(false)
useAmountEditorLock(modalOpen)
const editingItem = ref<Withdrawal | null>(null)
const form = ref({
  kind: 'Atm' as WithdrawalKind,
  amount: 0,
  date: timeZone.getToday(),
  bankAccountId: 0,
  description: '',
  cardId: 0,
  dueMonth: '',
})
// 實付是否由使用者手動輸入；手動輸入後勾選變動不可靜默覆蓋。
const amountTouched = ref(false)
const selectedPaymentIds = ref<number[]>([])
const unpaidItems = ref<UnpaidPaymentItem[]>([])
const unpaidLoading = ref(false)
const unpaidError = ref<string | null>(null)
// 最近一次成功查詢期款的卡片與月份；與目前選擇不同即視為未知，不可當成查無期款。
const loadedCardMonth = ref('')
const unpaidGuard = createLatestRequestGuard()
const createIdempotency = createIdempotencyKeyState()
// 上一次送出結果不明時保留提示，提醒使用者以相同內容重試。
const uncertainSubmit = ref(false)
// 結果不明的 ATM 新增命令（含已確認值）；表單未改動時原樣重送，避免漏掉確認值而換成新的冪等鍵。
let uncertainCreate: { form: string; request: CreateWithdrawalRequest } | null = null

// 卡費匯款命令獨立於視窗保存；openedTransfer 是目前表單顯示的那一筆，仍未決時整張表單唯讀。
const cardTransfer = useCardTransferCommand()
const pendingTransfer = cardTransfer.command
const openedTransfer = shallowRef<CardTransferCommand | null>(null)
const transferLocked = computed(() => openedTransfer.value !== null && openedTransfer.value === pendingTransfer.value)
const transferSubmitting = computed(() => transferLocked.value && cardTransfer.submitting.value)
const locked = computed(() => saving.value || transferLocked.value)

const formDefault = useFormDefault({
  resource: 'bankAccounts',
  items: bankAccounts,
  loadOptions: fetchBankAccounts,
  get: api.bankAccounts.get,
  // 預設只寫入目前新增表單，不回寫伺服器偏好。
  apply: id => { form.value.bankAccountId = id },
  canApply: () => modalOpen.value && !editingItem.value && !saving.value,
})
// 任何關閉途徑均讓本次新增查詢失效，並捨棄未完成的冪等鍵。
watch(modalOpen, open => {
  if (open) return
  formDefault.close()
  createIdempotency.clear()
  uncertainSubmit.value = false
  uncertainCreate = null
  openedTransfer.value = null
  // 關閉後才抵達的期款不可寫入下一個開啟的表單。
  unpaidGuard.next()
}, { flush: 'sync' })

/** 伺服器要求確認時保存待確認的命令與揭露內容。 */
interface PendingConfirmation {
  currentBalance: number | null
  resultingBalance: number | null
  currencyCode: CurrencyCode
  difference: number | null
  requiresBalance: boolean
  requiresDifference: boolean
}
const confirmation = ref<PendingConfirmation | null>(null)
const confirmationOpen = computed({
  get: () => confirmation.value !== null,
  set: open => { if (!open) confirmation.value = null },
})

const confirmOpen = ref(false)
const deletingItem = ref<Withdrawal | null>(null)
const detailItem = ref<Withdrawal | null>(null)

const columns = [
  { key: 'seq', label: '序號' },
  { key: 'date', label: '日期' },
  { key: 'kind', label: '類型' },
  { key: 'bankAccount', label: '銀行帳戶' },
  { key: 'card', label: '信用卡' },
  { key: 'amount', label: '金額', align: 'right' as const },
  { key: 'description', label: '說明' },
]

const bankAccountOptions = computed(() =>
  withSnapshot(bankAccounts.value, openedTransfer.value?.account).map(b => ({ value: b.id, label: `${b.bankName} (${b.accountNumber}) · ${b.currencyCode}` }))
)
const cardOptions = computed(() =>
  withSnapshot(creditCards.value, openedTransfer.value?.card).map(card => ({ value: card.id, label: `${card.bankName} (${card.lastFourDigits})` }))
)

// 選項尚未載入或已不含原匯款的項目時補上送出當下的快照，避免恢復後顯示成未選擇。
function withSnapshot<T extends { id: number }>(items: T[], snapshot: T | null | undefined): T[] {
  return snapshot && !items.some(item => item.id === snapshot.id) ? [...items, snapshot] : items
}
const kindFilterOptions = [
  { value: 'Atm', label: KIND_LABELS.Atm },
  { value: 'CardTransfer', label: KIND_LABELS.CardTransfer },
]

const stats = computed(() => ({
  total: summary.value?.totalAmount ?? 0,
  count: summary.value?.count ?? 0,
  atm: summary.value?.atmAmount ?? 0,
  atmCount: summary.value?.atmCount ?? 0,
  transfer: summary.value?.cardTransferAmount ?? 0,
  transferCount: summary.value?.cardTransferCount ?? 0,
}))

// 將提款查詢錯誤轉成安全的畫面訊息。
function withdrawalErrorMessage(): string {
  return withdrawalQuery.error.value instanceof ApiError
    ? withdrawalQuery.error.value.userMessage
    : '載入失敗，請重試。'
}

const withdrawalListError = computed(() => {
  if (withdrawalQuery.status.value === 'error') return withdrawalErrorMessage()
  if (withdrawalQuery.status.value === 'stale') return '資料可能已過期，請重試'
  return null
})

const isTransfer = computed(() => form.value.kind === 'CardTransfer')
const editingTransfer = computed(() => editingItem.value?.kind === 'CardTransfer')
const selectedAccount = computed(() => bankAccounts.value.find(account => account.id === form.value.bankAccountId) ?? null)
const selectedTotal = computed(() => unpaidItems.value
  .filter(item => selectedPaymentIds.value.includes(item.paymentId))
  .reduce((sum, item) => sum + item.amount, 0))
const difference = computed(() => Math.round((form.value.amount - selectedTotal.value) * 100) / 100)
const cardMonth = computed(() => form.value.cardId && /^\d{4}-\d{2}$/.test(form.value.dueMonth)
  ? `${form.value.cardId}|${form.value.dueMonth}`
  : '')
const unpaidReady = computed(() => cardMonth.value !== '' && loadedCardMonth.value === cardMonth.value)
// 期款仍載入中或查詢失敗時不可新增匯款，避免把未知狀態當成沒有期款。
const awaitingUnpaid = computed(() => isTransfer.value && !editingItem.value && cardMonth.value !== '' && !unpaidReady.value)
const allSelected = computed(() => unpaidItems.value.length > 0 && selectedPaymentIds.value.length === unpaidItems.value.length)

/**
 * 扣款預覽以帳戶目前原幣餘額計算；編輯同步 ATM 時同帳戶只看差額，換帳戶看新帳戶全額，
 * 未同步的歷史紀錄與匯款備註修改不影響餘額，因此不顯示預覽。
 */
const balancePreview = computed(() => {
  const account = selectedAccount.value
  // 未決匯款可能已扣款，以目前餘額再扣一次會誤導。
  if (!account || form.value.amount <= 0 || transferLocked.value) return null
  const editing = editingItem.value
  if (editing && (!editing.balanceApplied || editing.kind === 'CardTransfer')) return null
  const deduction = editing && editing.bankAccountId === account.id
    ? form.value.amount - editing.amount
    : form.value.amount
  return { before: account.balance, after: account.balance - deduction, currencyCode: account.currencyCode }
})

const formErrors = computed(() => {
  const errs: Record<string, string> = {}
  if (transferLocked.value) return errs
  if (!form.value.amount || form.value.amount <= 0) errs.amount = '金額必須大於零'
  if (!form.value.bankAccountId || form.value.bankAccountId <= 0) errs.bankAccountId = '請選擇銀行帳戶'
  if (isTransfer.value && !editingItem.value) {
    if (!form.value.cardId) errs.cardId = '請選擇信用卡'
    if (!/^\d{4}-\d{2}$/.test(form.value.dueMonth)) errs.dueMonth = '請選擇截止月份'
    if (selectedAccount.value && selectedAccount.value.currencyCode !== 'TWD') errs.bankAccountId = '信用卡繳款請改選 TWD 帳戶'
  }
  return errs
})

// 金額、勾選或其他命令內容一改動，先前揭露的確認即失效，須由伺服器重新核對。
watch(() => JSON.stringify(buildCreateRequest()), () => { confirmation.value = null }, { flush: 'sync' })

// 預設起日：使用者設定了預設查詢期間時依偏好計算，否則為本月區間。
function getDefaultStartDate() {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentMonthRange(new Date(), timeZone.timeZoneId.value)).start
}

// 預設迄日：使用者設定了預設查詢期間時依偏好計算，否則為本月區間。
function getDefaultEndDate() {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentMonthRange(new Date(), timeZone.timeZoneId.value)).end
}

/**
 * 建立空白的新增表單（預設 ATM），可由應繳群組預選卡片與月份，再安全載入伺服器固定預設帳戶。
 * 仍有未決匯款時，應繳群組的預選不生效，改為恢復原匯款。
 */
function openCreate(intent?: CardPaymentIntent) {
  if (intent && pendingTransfer.value) {
    resumeTransfer()
    return
  }
  if (!guardAmountEdit(toast.error)) return
  editingItem.value = null
  form.value = {
    kind: intent ? 'CardTransfer' : 'Atm',
    amount: 0,
    date: timeZone.getToday(),
    bankAccountId: 0,
    description: '',
    cardId: intent?.cardId ?? 0,
    dueMonth: intent?.dueMonth ?? '',
  }
  amountTouched.value = false
  resetUnpaidItems()
  createIdempotency.begin()
  uncertainSubmit.value = false
  openedTransfer.value = null
  modalOpen.value = true
  formDefault.begin()
  if (intent) void loadUnpaidItems(true)
}

// 保留歷史帳戶的可見選項，再將指定紀錄帶入編輯表單；匯款只開放說明。
function openEdit(item: Withdrawal) {
  if (!guardAmountEdit(toast.error)) return
  formDefault.close()
  if (!bankAccounts.value.some(account => account.id === item.bankAccountId)) {
    bankAccounts.value.push({
      ...item.bankAccount,
      accountType: '',
      createdAt: '',
    })
  }
  editingItem.value = item
  form.value = {
    kind: item.kind,
    amount: item.amount,
    date: item.date.slice(0, 10),
    bankAccountId: item.bankAccountId,
    description: item.description || '',
    cardId: item.cardId ?? 0,
    dueMonth: item.dueMonth ?? '',
  }
  uncertainSubmit.value = false
  openedTransfer.value = null
  modalOpen.value = true
}

// 以匯款命令的快照填回表單；期款沿用送出當下的清單，不重新查詢，原期款已結清時也能如實顯示。
function showTransfer(transfer: CardTransferCommand) {
  formDefault.close()
  resetUnpaidItems()
  const { request } = transfer
  editingItem.value = null
  form.value = {
    kind: 'CardTransfer',
    amount: request.amount,
    date: request.date,
    bankAccountId: request.bankAccountId,
    description: request.description ?? '',
    cardId: request.cardId!,
    dueMonth: request.dueMonth!,
  }
  amountTouched.value = true
  unpaidItems.value = transfer.unpaidItems
  selectedPaymentIds.value = [...request.installmentPaymentIds!]
  loadedCardMonth.value = cardMonth.value
  openedTransfer.value = transfer
  modalOpen.value = true
}

// 恢復未決匯款供核對與重試；只顯示、不送出，金額遮蔽時先要求解除。
function resumeTransfer() {
  if (pendingTransfer.value && guardAmountEdit(toast.error)) showTransfer(pendingTransfer.value)
}

// 切換類型時清除匯款專屬欄位與自動帶入的合計，避免 ATM 夾帶期款；仍有未決匯款時切到匯款只會恢復原匯款。
function setKind(kind: WithdrawalKind) {
  if (kind === 'CardTransfer' && pendingTransfer.value) {
    resumeTransfer()
    return
  }
  form.value.kind = kind
  if (kind === 'Atm') {
    resetUnpaidItems()
    syncAmountWithSelection()
  } else if (form.value.cardId && form.value.dueMonth) {
    void loadUnpaidItems(true)
  }
}

// 捨棄目前期款、勾選與進行中的查詢，讓遲到的回應無法寫回。
function resetUnpaidItems() {
  unpaidGuard.next()
  unpaidLoading.value = false
  unpaidError.value = null
  unpaidItems.value = []
  selectedPaymentIds.value = []
  loadedCardMonth.value = ''
}

/**
 * 依卡片與截止月份重新取得全部未繳期款；selectAll 為 true 時預設全選。
 * 讀取失敗時保留錯誤與重試，不把失敗當成沒有應繳。
 */
async function loadUnpaidItems(selectAll = false): Promise<void> {
  resetUnpaidItems()
  syncAmountWithSelection()
  const requested = cardMonth.value
  if (!requested) return
  const generation = unpaidGuard.next()
  unpaidLoading.value = true
  try {
    const result = await api.installments.unpaidItems({ cardId: form.value.cardId, dueMonth: form.value.dueMonth })
    if (!unpaidGuard.isLatest(generation)) return
    unpaidItems.value = result.items
    loadedCardMonth.value = requested
    if (selectAll) selectedPaymentIds.value = result.items.map(item => item.paymentId)
    syncAmountWithSelection()
  } catch (error) {
    if (unpaidGuard.isLatest(generation) && !isRequestCancelled(error)) {
      unpaidError.value = error instanceof ApiError ? error.userMessage : '應繳期款載入失敗，請重試。'
    }
  } finally {
    if (unpaidGuard.isLatest(generation)) unpaidLoading.value = false
  }
}

// 勾選合計預填實付；使用者手動改過實付後不再覆蓋。
function syncAmountWithSelection() {
  if (!amountTouched.value) form.value.amount = selectedTotal.value
}

// 切換單筆期款勾選。
function togglePayment(paymentId: number, checked: boolean) {
  selectedPaymentIds.value = checked
    ? [...selectedPaymentIds.value, paymentId]
    : selectedPaymentIds.value.filter(id => id !== paymentId)
  syncAmountWithSelection()
}

// 全選或取消全選目前卡片月份的應繳期款。
function toggleAll(checked: boolean) {
  selectedPaymentIds.value = checked ? unpaidItems.value.map(item => item.paymentId) : []
  syncAmountWithSelection()
}

/**
 * 建立新增命令；確認值只在使用者確認後加入，並一併納入冪等內容。
 * 未勾選期款時明確送出空清單且省略合計，代表只記錄扣款。
 */
function buildCreateRequest(confirmed?: PendingConfirmation): CreateWithdrawalRequest {
  const base: CreateWithdrawalRequest = {
    kind: form.value.kind,
    amount: form.value.amount,
    date: form.value.date,
    bankAccountId: form.value.bankAccountId,
    description: form.value.description.trim() || null,
  }
  if (form.value.kind === 'CardTransfer') {
    base.cardId = form.value.cardId
    base.dueMonth = form.value.dueMonth
    base.installmentPaymentIds = [...selectedPaymentIds.value].sort((a, b) => a - b)
    if (selectedPaymentIds.value.length > 0) base.expectedSelectedTotal = selectedTotal.value
  }
  if (confirmed?.requiresDifference && confirmed.difference !== null) base.confirmedDifference = confirmed.difference
  if (confirmed?.requiresBalance && confirmed.resultingBalance !== null) base.confirmedResultingBalance = confirmed.resultingBalance
  return base
}

/** 建立修改命令；匯款只會被後端接受說明變更，其餘欄位維持原值。 */
function buildUpdateRequest(confirmed?: PendingConfirmation): UpdateWithdrawalRequest {
  return {
    amount: form.value.amount,
    date: form.value.date,
    bankAccountId: form.value.bankAccountId,
    description: form.value.description.trim() || null,
    ...(confirmed?.requiresBalance && confirmed.resultingBalance !== null
      ? { confirmedResultingBalance: confirmed.resultingBalance }
      : {}),
  }
}

/**
 * 送出提款命令。卡費匯款交給獨立於視窗的命令處理，未決時只原樣重試，不經表單驗證或重新產鍵。
 * ATM 沿用凍結的冪等鍵：結果不明且表單未改動時，以原鍵重送含確認值的原內容；
 * 後端要求確認時開啟確認視窗，確認後以含確認值的新內容重送。寫入成功後的重整失敗不會重送命令。
 */
async function save(confirmed?: PendingConfirmation): Promise<void> {
  if (transferLocked.value) {
    cardTransfer.retry()
    return
  }
  const errs = formErrors.value
  if (saving.value || bankAccountLoading.value || bankAccountError.value || awaitingUnpaid.value || Object.keys(errs).length > 0) return

  formDefault.freeze()
  const editing = editingItem.value
  if (!editing && isTransfer.value) {
    openedTransfer.value = cardTransfer.submit({
      request: buildCreateRequest(confirmed),
      unpaidItems: unpaidItems.value,
      account: selectedAccount.value,
      card: creditCards.value.find(card => card.id === form.value.cardId) ?? null,
    })
    return
  }
  saving.value = true
  const submittedForm = JSON.stringify(buildCreateRequest())
  const request = !confirmed && uncertainCreate?.form === submittedForm
    ? uncertainCreate.request
    : buildCreateRequest(confirmed)
  try {
    if (editing) {
      await api.withdrawals.update(editing.id, buildUpdateRequest(confirmed))
      toast.success(editing.kind === 'CardTransfer' ? '匯款說明已更新' : '提款已更新')
    } else {
      const key = createIdempotency.prepare(request)
      await api.withdrawals.create(request, key)
      createIdempotency.clear()
      toast.success('提款已建立')
    }
    confirmation.value = null
    uncertainSubmit.value = false
    modalOpen.value = false
  } catch (e) {
    if (e instanceof ApiError && e.code === 'confirmation_required') {
      // 後端先查回執才要求確認，因此可確定這份內容尚未寫入。
      uncertainSubmit.value = false
      uncertainCreate = null
      requestConfirmation(e)
      return
    }
    confirmation.value = null
    // 4xx 為確定未寫入；網路中斷或 5xx 結果不明，保留原鍵以相同內容重試。
    uncertainSubmit.value = !(e instanceof ApiError && e.status !== null && e.status < 500)
    uncertainCreate = uncertainSubmit.value && !editing ? { form: submittedForm, request } : null
    toast.error(e instanceof ApiError ? e.userMessage : '儲存失敗')
    return
  } finally {
    saving.value = false
  }
  await refreshAfterMutation()
}

// 以後端揭露的影響開啟確認視窗；確認前不會重送。
function requestConfirmation(error: ApiError) {
  confirmation.value = {
    currentBalance: error.details?.currentBalance ?? null,
    resultingBalance: error.details?.resultingBalance ?? null,
    currencyCode: (error.details?.currencyCode as CurrencyCode | undefined) ?? selectedAccount.value?.currencyCode ?? 'TWD',
    difference: error.details?.difference ?? null,
    requiresBalance: error.details?.requiresBalanceConfirmation === true,
    requiresDifference: error.details?.requiresDifferenceConfirmation === true,
  }
}

/**
 * 處理卡費匯款結果；結果可能在離開頁面期間產生，因此只在表單正顯示該筆匯款時關閉或接續視窗，
 * 不覆蓋使用者已開啟的其他表單。成功先解除命令再刷新，刷新失敗不會重送。
 */
function handleTransferOutcome(result: CardTransferOutcome): void {
  const showing = openedTransfer.value === result.command
  if (result.kind === 'success') {
    if (showing) modalOpen.value = false
    toast.success('匯款已建立')
    void refreshAfterMutation()
    return
  }
  const message = result.error instanceof ApiError ? result.error.userMessage : '儲存失敗'
  if (result.kind === 'uncertain') {
    toast.error(message)
    return
  }
  if (result.kind === 'terminal') {
    if (showing) modalOpen.value = false
    toast.error(`${message}。已停止重試，請先核對提款與轉帳紀錄，再決定是否新增。`)
    void withdrawalQuery.refresh()
    return
  }
  if (!showing) {
    if (modalOpen.value || amountsHidden.value) {
      toast.error(`網路匯款尚未建立：${message}`)
      return
    }
    showTransfer(result.command)
  }
  if (result.kind === 'confirmation') {
    requestConfirmation(result.error)
    return
  }
  if (result.error.code === 'selection_changed') {
    // 期款已變更時連同實付一併清除，避免勾選消失後原金額被直接當成未關聯匯款送出。
    amountTouched.value = false
    void loadUnpaidItems()
  }
  toast.error(message)
}

// 使用者確認差額與負餘額後，以伺服器揭露的數值重送；匯款送出後改由表單顯示進度，先收起確認視窗。
function acceptConfirmation() {
  const confirmed = confirmation.value
  if (!confirmed) return
  if (isTransfer.value) confirmation.value = null
  void save(confirmed)
}

// 匯款沒有任何關聯期款即為只記錄實付的未關聯匯款；ATM 不適用此標示。
function isUnlinkedTransfer(item: Withdrawal): boolean {
  return item.kind === 'CardTransfer' && item.payments.length === 0
}

// 開啟刪除確認並揭露退款帳戶、金額與要還原的期款。
function confirmDelete(item: Withdrawal) {
  deletingItem.value = item
  confirmOpen.value = true
}

const deleteDescription = computed(() => {
  const item = deletingItem.value
  if (!item) return ''
  if (!item.balanceApplied) return '此為升級前的歷史紀錄，刪除不影響任何帳戶餘額。此操作無法復原。'
  const refund = `${item.bankAccount.bankName} 將加回 ${formatCurrency(item.amount, item.bankAccount.currencyCode)}`
  if (item.kind !== 'CardTransfer') return `${refund}。此操作無法復原。`
  if (isUnlinkedTransfer(item)) return `${refund}。此匯款未關聯期款，刪除不影響任何期款。此操作無法復原。`
  return `${refund}，所選 ${item.payments.length} 筆期款（合計 ${formatCurrency(item.selectedTotal, 'TWD')}）將恢復未繳並清除實繳日。此操作無法復原。`
})

// 刪除提款 command，並在確認成功後獨立重新整理列表。
async function doDelete(): Promise<void> {
  const item = deletingItem.value
  if (item === null) return
  try {
    await api.withdrawals.delete(item.id)
    confirmOpen.value = false
    deletingItem.value = null
    toast.success(item.kind !== 'CardTransfer' ? '提款已刪除' : isUnlinkedTransfer(item) ? '匯款已刪除' : '匯款已刪除，期款已還原')
  } catch (e) {
    toast.error(e instanceof ApiError ? e.userMessage : '刪除失敗')
    return
  }
  await refreshAfterMutation()
}

// 取得提款表單可選的銀行帳戶與其原幣資訊。
async function fetchBankAccounts(signal?: AbortSignal): Promise<boolean> {
  const generation = bankAccountGuard.next()
  bankAccountLoading.value = true
  bankAccountError.value = null
  try {
    const result = await api.bankAccounts.list({ pageSize: 100 }, { signal })
    if (!bankAccountGuard.isLatest(generation)) return false
    // 候選分頁刷新不可讓已選的分頁外帳戶從表單消失。
    const selected = modalOpen.value ? bankAccounts.value.find(account => account.id === form.value.bankAccountId) : undefined
    bankAccounts.value = result.items
    if (selected && !bankAccounts.value.some(account => account.id === selected.id)) bankAccounts.value.push(selected)
    return true
  } catch (error) {
    if (bankAccountGuard.isLatest(generation) && !isRequestCancelled(error)) bankAccountError.value = '銀行帳戶選項載入失敗，請重試。'
    return false
  } finally {
    if (bankAccountGuard.isLatest(generation)) bankAccountLoading.value = false
  }
}

// 讀取匯款與篩選用的信用卡；失敗時只影響卡片選項，不阻擋 ATM。
async function fetchCreditCards(): Promise<void> {
  try {
    creditCards.value = (await api.creditCards.list({ pageSize: 100 })).items
  } catch {
    creditCards.value = []
  }
}

// 在已確認 mutation 成功後重新整理列表與帳戶餘額，並獨立回報 refresh failure，不重送命令。
async function refreshAfterMutation(): Promise<void> {
  await Promise.all([withdrawalQuery.refresh(), fetchBankAccounts()])
  if (withdrawalQuery.status.value === 'error' || withdrawalQuery.status.value === 'stale') {
    toast.error('提款已成功，但資料重新整理失敗，請稍後重試')
  }
}

onMounted(async () => {
  await Promise.all([fetchBankAccounts(), fetchCreditCards()])
})

// 先處理離開頁面期間完成的匯款，再消費新的開啟意圖。
useCardTransferOutcome(handleTransferOutcome)
useQuickEntryTarget(['withdrawal'], () => openCreate())
useCardPaymentTarget(intent => openCreate(intent))
</script>

<template>
  <div class="p-4 lg:p-6">
    <div class="flex items-center justify-between mb-6">
      <div>
        <h1 class="text-2xl font-bold text-text-primary">提款與轉帳</h1>
        <p class="text-xs text-text-secondary mt-1">所有提款與轉帳紀錄</p>
      </div>
      <Button @click="openCreate()">+ 新增提款與轉帳</Button>
    </div>

    <section
      v-if="pendingTransfer"
      aria-label="未確認的網路匯款"
      class="mb-6 flex flex-wrap items-center justify-between gap-3 rounded-lg bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text"
    >
      <p role="status">
        {{ cardTransfer.submitting.value ? '網路匯款送出中：' : '有一筆網路匯款尚未確認結果，可能已扣款：' }}{{ pendingTransfer.card ? `${pendingTransfer.card.bankName} (${pendingTransfer.card.lastFourDigits}) · ` : '' }}{{ pendingTransfer.request.dueMonth }} · {{ formatCurrency(pendingTransfer.request.amount, 'TWD') }}
      </p>
      <Button type="button" variant="ghost" class="min-h-11" @click="resumeTransfer">查看原匯款</Button>
    </section>

    <div v-if="summary" class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4 mb-6">
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-expense-action flex items-center justify-center">
            <Icon name="banknote" :size="22" class="text-color-expense-action-text" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">本期流出總額</p>
            <p class="text-xl font-bold text-text-primary">{{ formatCurrency(stats.total, 'TWD') }}</p>
            <p v-if="!summary.conversionAvailable" class="mt-1 text-xs text-color-warning-text">折合 TWD 不可用</p>
          </div>
        </div>
      </Card>
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-warning flex items-center justify-center">
            <Icon name="wallet" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">ATM 提款</p>
            <p class="text-xl font-bold text-text-primary">{{ formatCurrency(stats.atm, 'TWD') }}</p>
            <p class="mt-1 text-xs text-text-tertiary">{{ stats.atmCount }} 筆</p>
          </div>
        </div>
      </Card>
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-info flex items-center justify-center">
            <Icon name="credit-card" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">網路匯款</p>
            <p class="text-xl font-bold text-text-primary">{{ formatCurrency(stats.transfer, 'TWD') }}</p>
            <p class="mt-1 text-xs text-text-tertiary">{{ stats.transferCount }} 筆</p>
          </div>
        </div>
      </Card>
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-income flex items-center justify-center">
            <Icon name="hash" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">總筆數</p>
            <p class="text-xl font-bold text-text-primary">{{ stats.count }} 筆</p>
          </div>
        </div>
      </Card>
    </div>

    <div v-if="summary?.exchangeRateIsStale" class="mb-6 rounded-lg bg-color-warning-bg px-3 py-2 text-xs text-color-warning-text">
      提款摘要使用過期匯率{{ summary.exchangeRateUpdatedAt ? `，更新於 ${timeZone.formatDateTime(summary.exchangeRateUpdatedAt)}` : '' }}
    </div>

    <Card>
      <search class="mb-4 flex flex-wrap items-end gap-3">
        <DateRangeFilter
          id-prefix="withdrawal"
          :start="startDate"
          :end="endDate"
          :today="timeZone.getToday()"
          @change="applyDateRange"
        />
        <div class="min-w-[9rem]">
          <label for="withdrawal-filter-kind" class="block text-xs text-text-secondary mb-1">類型</label>
          <Select
            id="withdrawal-filter-kind"
            :model-value="kindFilter"
            :options="kindFilterOptions"
            placeholder="全部類型"
            @update:model-value="kindFilter = ($event as '' | WithdrawalKind)"
          />
        </div>
        <div class="min-w-[11rem]">
          <label for="withdrawal-filter-account" class="block text-xs text-text-secondary mb-1">銀行帳戶</label>
          <Select
            id="withdrawal-filter-account"
            :model-value="accountFilter"
            :options="bankAccountOptions"
            placeholder="全部帳戶"
            @update:model-value="accountFilter = $event ? Number($event) : ''"
          />
        </div>
        <div class="min-w-[11rem]">
          <label for="withdrawal-filter-card" class="block text-xs text-text-secondary mb-1">信用卡</label>
          <Select
            id="withdrawal-filter-card"
            :model-value="cardFilter"
            :options="cardOptions"
            placeholder="全部信用卡"
            @update:model-value="cardFilter = $event ? Number($event) : ''"
          />
        </div>
        <button
          type="button"
          class="min-h-11 rounded-lg px-3 text-sm font-medium text-accent-primary cursor-pointer hover:bg-bg-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
          @click="resetQueryState"
        >清除條件</button>
      </search>

      <DataTable caption="提款與轉帳紀錄"
        :columns="columns"
        :loading="withdrawalQuery.status.value === 'loading'"
        :items="withdrawals"
        :refreshing="withdrawalQuery.status.value === 'refreshing'"
        :error="withdrawalListError"
        :retry="withdrawalQuery.retry"
      >
        <template #empty>
          <div class="text-center text-text-tertiary py-4">尚無提款與轉帳紀錄</div>
        </template>
        <tr v-for="(item, idx) in withdrawals" :key="item.id" class="border-b border-border-default hover:bg-bg-raised">
          <td class="py-3 px-4 text-text-secondary text-sm w-[60px]">{{ (pagination.page.value - 1) * pagination.pageSize.value + idx + 1 }}</td>
          <td class="py-3 px-4 text-text-primary text-sm whitespace-nowrap w-[100px]">{{ item.date.slice(0, 10) }}</td>
          <td class="py-3 px-4 text-sm whitespace-nowrap">
            {{ KIND_LABELS[item.kind] }}
            <span v-if="!item.balanceApplied" class="ml-1 text-xs text-text-tertiary">（歷史，未同步餘額）</span>
            <span v-if="isUnlinkedTransfer(item)" class="ml-1 text-xs text-text-tertiary">（未關聯期款）</span>
          </td>
          <td class="py-3 px-4 w-[180px]">
            <span class="inline-flex items-center px-2 py-0.5 rounded-md text-xs border border-color-info bg-color-info-bg text-color-info-text">
              {{ item.bankAccount?.bankName }} · {{ item.bankAccount?.currencyCode }}
            </span>
          </td>
          <td class="py-3 px-4 text-sm text-text-secondary whitespace-nowrap">
            {{ item.card ? `${item.card.bankName} (${item.card.lastFourDigits})` : '—' }}
          </td>
          <td class="py-3 px-4 text-right w-[130px]">
            <span class="font-semibold text-sm text-color-expense-text">
              {{ formatCurrency(item.amount, item.bankAccount?.currencyCode ?? 'TWD') }}
            </span>
          </td>
          <td class="py-3 px-4 text-text-tertiary text-sm">{{ item.description }}</td>
          <td class="py-3 px-4 w-[120px]">
            <div class="flex items-center gap-1">
              <button
                v-if="item.kind === 'CardTransfer'"
                type="button"
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors"
                :aria-label="`查看匯款明細 ${item.date.slice(0, 10)}`"
                @click="detailItem = item"
              >
                <Icon name="receipt" :size="16" />
              </button>
              <button
                type="button"
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors"
                :aria-label="`編輯 ${KIND_LABELS[item.kind]} ${item.date.slice(0, 10)}`"
                @click="openEdit(item)"
              >
                <Icon name="pencil" :size="16" />
              </button>
              <button
                type="button"
                class="p-1.5 rounded-lg hover:bg-bg-raised text-color-expense-text cursor-pointer transition-colors"
                :aria-label="`刪除 ${KIND_LABELS[item.kind]} ${item.date.slice(0, 10)}`"
                @click="confirmDelete(item)"
              >
                <Icon name="trash-2" :size="16" />
              </button>
            </div>
          </td>
        </tr>
      </DataTable>

      <div v-if="withdrawalQuery.data.value" class="flex items-center justify-between px-4 py-3 border-t border-border-default">
        <span class="text-sm text-text-secondary">共 {{ pagination.total.value }} 筆</span>
        <div class="flex items-center gap-2">
          <Button variant="ghost" :disabled="!pagination.hasPrev.value" @click="pagination.prev()">上一頁</Button>
          <span class="text-sm text-text-secondary">{{ pagination.page.value }} / {{ pagination.totalPages.value }}</span>
          <Button variant="ghost" :disabled="!pagination.hasNext.value" @click="pagination.next()">下一頁</Button>
        </div>
      </div>
    </Card>

    <Modal
      :open="modalOpen"
      :title="editingItem ? (editingTransfer ? '編輯網路匯款' : '編輯提款') : '新增提款與轉帳'"
      :close-disabled="transferSubmitting"
      @update:open="modalOpen = $event"
    >
      <form class="space-y-4" aria-label="提款與轉帳表單" @submit.prevent="save()">
        <fieldset v-if="!editingItem">
          <legend class="block text-sm font-medium text-text-primary mb-1">類型</legend>
          <div class="flex gap-4">
            <label class="inline-flex items-center gap-2 text-sm text-text-primary min-h-11">
              <input type="radio" name="withdrawal-kind" value="Atm" :checked="form.kind === 'Atm'" :disabled="locked || uncertainSubmit" @change="setKind('Atm')">
              ATM 提款
            </label>
            <label class="inline-flex items-center gap-2 text-sm text-text-primary min-h-11">
              <input type="radio" name="withdrawal-kind" value="CardTransfer" :checked="form.kind === 'CardTransfer'" :disabled="locked || uncertainSubmit" @change="setKind('CardTransfer')">
              網路匯款（繳卡費）
            </label>
          </div>
        </fieldset>
        <p v-else-if="editingTransfer" class="rounded-lg bg-bg-raised px-3 py-2 text-xs text-text-secondary">
          網路匯款只可修改說明；如需更正金額、帳戶或期款，請刪除後重新登記。
        </p>
        <p v-else-if="!editingItem.balanceApplied" class="rounded-lg bg-bg-raised px-3 py-2 text-xs text-text-secondary">
          此為升級前的歷史提款，修改不會影響任何帳戶餘額。
        </p>

        <template v-if="isTransfer && !editingItem">
          <div>
            <label for="withdrawal-card" class="block text-sm font-medium text-text-primary mb-1">信用卡</label>
            <Select
              id="withdrawal-card"
              :model-value="form.cardId || ''"
              :options="cardOptions"
              placeholder="選擇信用卡"
              :error="formErrors.cardId"
              :disabled="locked"
              @update:model-value="form.cardId = Number($event); loadUnpaidItems(true)"
            />
          </div>
          <div>
            <label for="withdrawal-due-month" class="block text-sm font-medium text-text-primary mb-1">截止月份</label>
            <input
              id="withdrawal-due-month"
              v-model="form.dueMonth"
              type="month"
              class="w-full px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
              :disabled="locked"
              @change="loadUnpaidItems(true)"
            />
          </div>
          <fieldset class="rounded-lg border border-border-default p-3">
            <legend class="px-1 text-sm font-medium text-text-primary">應繳期款</legend>
            <p v-if="unpaidLoading" role="status" class="text-sm text-text-secondary">載入應繳期款中…</p>
            <div v-else-if="unpaidError" role="alert" class="text-sm text-color-warning-text">
              {{ unpaidError }}
              <Button type="button" variant="ghost" @click="loadUnpaidItems(true)">重試</Button>
            </div>
            <p v-else-if="unpaidReady && unpaidItems.length === 0" role="status" class="text-sm text-text-secondary">此卡此月份沒有未繳期款，可直接輸入實付金額記錄繳款。</p>
            <template v-else-if="unpaidReady">
              <label class="flex items-center gap-2 text-sm text-text-primary min-h-11">
                <input type="checkbox" :checked="allSelected" :disabled="locked" @change="toggleAll(($event.target as HTMLInputElement).checked)">
                全選（{{ unpaidItems.length }} 筆）
              </label>
              <ul class="divide-y divide-border-default">
                <li v-for="item in unpaidItems" :key="item.paymentId">
                  <label class="flex items-center gap-2 py-2 text-sm text-text-primary">
                    <input
                      type="checkbox"
                      :checked="selectedPaymentIds.includes(item.paymentId)"
                      :disabled="locked"
                      @change="togglePayment(item.paymentId, ($event.target as HTMLInputElement).checked)"
                    >
                    <span class="flex-1">
                      {{ item.description || '未命名項目' }}
                      <span class="text-text-tertiary">· 第 {{ item.period }}/{{ item.periods }} 期 · 截止 {{ item.dueDate }}</span>
                    </span>
                    <span class="font-medium">{{ formatCurrency(item.amount, 'TWD') }}</span>
                  </label>
                </li>
              </ul>
              <p v-if="selectedPaymentIds.length === 0" role="status" class="mt-1 text-xs text-color-warning-text">未勾選期款：只記錄帳戶扣款，上列期款維持未繳。</p>
            </template>
          </fieldset>
        </template>

        <div>
          <label for="withdrawal-amount" class="block text-sm font-medium text-text-primary mb-1">
            {{ isTransfer ? '實付金額' : '金額' }}
          </label>
          <Input
            id="withdrawal-amount"
            :model-value="form.amount || ''"
            type="number"
            step="0.01"
            :disabled="editingTransfer || locked"
            :error="formErrors.amount"
            @update:model-value="amountTouched = true; form.amount = Number($event) || 0"
          />
        </div>
        <div v-if="isTransfer && !editingItem && selectedPaymentIds.length > 0 && !amountsHidden" class="rounded-lg bg-bg-raised px-3 py-2 text-sm text-text-secondary" aria-live="polite">
          勾選合計 {{ formatCurrency(selectedTotal, 'TWD') }}
          <span v-if="difference !== 0" class="ml-2 font-medium" :class="difference < 0 ? 'text-color-warning-text' : 'text-color-info-text'">
            差額 {{ difference > 0 ? '+' : '' }}{{ formatCurrency(difference, 'TWD') }}（{{ difference < 0 ? '少繳，例如回饋折抵' : '多繳' }}）
          </span>
        </div>
        <div>
          <label for="withdrawal-date" class="block text-sm font-medium text-text-primary mb-1">日期</label>
          <input
            id="withdrawal-date"
            v-model="form.date"
            type="date"
            class="w-full px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
            :disabled="editingTransfer || locked"
            required
          />
        </div>
        <div>
          <label for="withdrawal-bank-account" class="block text-sm font-medium text-text-primary mb-1">銀行帳戶</label>
          <Select
            id="withdrawal-bank-account"
            :model-value="form.bankAccountId || ''"
            :options="bankAccountOptions"
            placeholder="選擇銀行帳戶"
            :disabled="bankAccountLoading || Boolean(bankAccountError) || locked || editingTransfer"
            :error="formErrors.bankAccountId"
            @update:model-value="formDefault.touch(); form.bankAccountId = Number($event)"
          />
          <p v-if="bankAccountError" role="alert" class="mt-1 text-xs text-color-warning-text">{{ bankAccountError }}</p>
          <div v-if="!editingItem && formDefault.errorMessage.value" role="status" class="mt-1 text-xs text-color-warning-text">
            {{ formDefault.errorMessage.value }}
            <Button type="button" variant="ghost" :disabled="formDefault.loading.value || saving" @click="formDefault.retry">重試預設設定</Button>
          </div>
          <Button v-if="editingItem && bankAccountError" type="button" variant="ghost" @click="fetchBankAccounts()">重試帳戶選項</Button>
          <p v-if="formErrors.bankAccountId" class="mt-1 text-xs text-color-expense-text">{{ formErrors.bankAccountId }}</p>
          <p v-if="balancePreview && !amountsHidden" class="mt-1 text-xs text-text-secondary" data-testid="balance-preview">
            扣款前 {{ formatCurrency(balancePreview.before, balancePreview.currencyCode) }} → 扣款後
            <span :class="balancePreview.after < 0 ? 'text-color-expense-text font-medium' : ''">
              {{ formatCurrency(balancePreview.after, balancePreview.currencyCode) }}
            </span>
          </p>
        </div>
        <div>
          <label for="withdrawal-description" class="block text-sm font-medium text-text-primary mb-1">說明</label>
          <Input id="withdrawal-description" v-model="form.description" placeholder="說明（選填）" :disabled="locked" />
        </div>
        <p v-if="transferLocked && !transferSubmitting" role="alert" class="rounded-lg bg-color-warning-bg px-3 py-2 text-xs text-color-warning-text">
          無法確認上一次送出是否完成，可能已扣款。請以原內容重試，系統會以相同識別避免重複扣款；也可暫時關閉，稍後再回來重試。登出或重新載入頁面後無法再重試，請先核對紀錄再新增。
        </p>
        <p v-if="uncertainSubmit" role="alert" class="rounded-lg bg-color-warning-bg px-3 py-2 text-xs text-color-warning-text">
          無法確認上一次送出是否完成。請勿修改內容直接重新送出，系統會以相同識別避免重複扣款。
        </p>
        <div class="flex justify-end gap-3 pt-2">
          <Button variant="ghost" type="button" :disabled="transferSubmitting" @click="modalOpen = false">{{ transferLocked && !transferSubmitting ? '暫時關閉' : '取消' }}</Button>
          <Button type="submit" :loading="saving || transferSubmitting" :disabled="awaitingUnpaid">{{ transferSubmitting ? '送出中…' : transferLocked ? '重試原匯款' : '儲存' }}</Button>
        </div>
      </form>
    </Modal>

    <Modal :open="confirmationOpen" title="確認扣款影響" @update:open="confirmationOpen = $event">
      <div class="space-y-3 text-sm text-text-primary" aria-live="polite">
        <p v-if="confirmation?.requiresDifference">
          實付與勾選合計差額為
          <strong>{{ (confirmation.difference ?? 0) > 0 ? '+' : '' }}{{ formatCurrency(confirmation.difference, 'TWD') }}</strong>，
          所選期款仍會全部標示為已繳，不另產生一般收支。
        </p>
        <p v-if="confirmation?.requiresBalance">
          目前餘額 {{ formatCurrency(confirmation.currentBalance, confirmation.currencyCode) }}，扣款後將為
          <strong class="text-color-expense-text">{{ formatCurrency(confirmation.resultingBalance, confirmation.currencyCode) }}</strong>（負餘額）。
        </p>
        <div class="flex justify-end gap-3 pt-2">
          <Button variant="ghost" type="button" @click="confirmation = null">取消</Button>
          <Button type="button" :loading="saving" @click="acceptConfirmation">確認並送出</Button>
        </div>
      </div>
    </Modal>

    <Modal :open="detailItem !== null" title="匯款明細" @update:open="!$event && (detailItem = null)">
      <div v-if="detailItem" class="space-y-3 text-sm text-text-primary">
        <p>
          {{ detailItem.card ? `${detailItem.card.bankName} (${detailItem.card.lastFourDigits})` : '' }} · 截止月份 {{ detailItem.dueMonth }}
        </p>
        <p v-if="isUnlinkedTransfer(detailItem)">
          實付 {{ formatCurrency(detailItem.amount, 'TWD') }} · 未關聯期款，只記錄帳戶扣款
        </p>
        <p v-else>
          實付 {{ formatCurrency(detailItem.amount, 'TWD') }} · 勾選合計 {{ formatCurrency(detailItem.selectedTotal, 'TWD') }} · 差額
          {{ (detailItem.difference ?? 0) > 0 ? '+' : '' }}{{ formatCurrency(detailItem.difference, 'TWD') }}
        </p>
        <ul v-if="detailItem.payments.length > 0" class="divide-y divide-border-default">
          <li v-for="payment in detailItem.payments" :key="payment.installmentPaymentId" class="flex justify-between py-2">
            <span>{{ payment.description || '未命名項目' }} · 第 {{ payment.period }}/{{ payment.periods }} 期 · 截止 {{ payment.dueDate }}</span>
            <span>{{ formatCurrency(payment.amount, 'TWD') }}</span>
          </li>
        </ul>
      </div>
    </Modal>

    <ConfirmDialog
      :open="confirmOpen"
      :title="deletingItem?.kind === 'CardTransfer' ? '刪除網路匯款' : '刪除提款'"
      :description="deleteDescription"
      variant="danger"
      @update:open="confirmOpen = $event"
      @confirm="doDelete"
    />
  </div>
</template>
