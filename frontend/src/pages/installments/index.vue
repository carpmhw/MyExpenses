<script setup lang="ts">
import { ref, computed, inject, onMounted, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ApiError, api, isRequestCancelled } from '../../api'
import type { Installment, Category, CreditCard, UnpaidPaymentGroup, UnpaidPaymentGroupsResponse, UnpaidPaymentItemsResponse, TransactionTemplate } from '../../types'
import Card from '../../components/ui/Card.vue'
import Button from '../../components/ui/Button.vue'
import DataTable from '../../components/ui/DataTable.vue'
import Modal from '../../components/ui/Modal.vue'
import ConfirmDialog from '../../components/ui/ConfirmDialog.vue'
import Input from '../../components/ui/Input.vue'
import Select from '../../components/ui/Select.vue'
import Icon from '../../components/ui/Icon.vue'
import QueryState from '../../components/ui/QueryState.vue'
import InstallmentCategoryDialog, { type InstallmentCategoryTarget } from '../../components/installments/InstallmentCategoryDialog.vue'
import { formatMoney } from '../../utils/format'
import { usePagination } from '../../composables/usePagination'
import { guardAmountEdit, useAmountEditorLock } from '../../composables/usePrivacyMode'
import { useTimeZone } from '../../composables/useTimeZone'
import { formatDateOnly, getCurrentMonthRange, isDateOnlyBefore } from '../../utils/timezone'
import { describeDueDate, validateDateRange, type DateRange } from '../../utils/dateRange'
import DateRangeFilter from '../../components/ui/DateRangeFilter.vue'
import { queryFields, useRouteQueryState } from '../../composables/useRouteQueryState'
import { resolveDefaultPeriod } from '../../composables/useWorkspacePreferences'
import { createIdempotencyKeyState } from '../../utils/idempotency'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import { useFormDefault } from '../../composables/useFormDefault'
import { requestCardPayment, useQuickEntryTarget, type QuickEntryKind } from '../../composables/useQuickEntry'
import SaveTemplateDialog from '../../components/transactions/SaveTemplateDialog.vue'
import { templateDraftFromCard, type TemplateDraft } from '../../utils/transactionTemplate'
import { createLatestRequestGuard } from '../../utils/latestRequest'

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const timeZone = useTimeZone()

const creditCards = ref<CreditCard[]>([])
const creditCardLoading = ref(false)
const creditCardError = ref<string | null>(null)
const creditCardGuard = createLatestRequestGuard()
// 未指定分類的草稿可直接建立；範本已指定的分類則須等選項載入後核對。
const categories = ref<Category[]>([])
const categoriesLoading = ref(false)
const categoriesError = ref<string | null>(null)
const expenseCategoryOptions = computed(() => categories.value
  .filter(category => category.type === 'Expense')
  .map(category => ({ value: category.id, label: category.name })))
const categoryTarget = ref<InstallmentCategoryTarget | null>(null)
const categoryDialogOpen = ref(false)
const pagination = usePagination(1, 15)


// 預設起日：使用者設定了預設查詢期間時依偏好計算，否則為本月區間。
function getDefaultStartDate(): string {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentMonthRange(new Date(), timeZone.timeZoneId.value)).start
}
// 預設迄日：使用者設定了預設查詢期間時依偏好計算，否則為本月區間。
function getDefaultEndDate(): string {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentMonthRange(new Date(), timeZone.timeZoneId.value)).end
}

// 篩選與網址同步；網址鍵沿用 startDate/endDate，送 API 時再轉成 dateStart/dateEnd。
// view=same-card 為舊版同卡連結，只代表一般卡片篩選，不宣稱是應繳明細。
const {
  cardId: filterCardId,
  status: filterStatus,
  startDate,
  endDate,
  view: queryView,
  reset: resetQueryState,
} = useRouteQueryState({
  scope: 'installments',
  page: pagination.page,
  fields: {
    cardId: queryFields.id(),
    status: queryFields.oneOf(['', 'Active', 'PaidOff'] as const, ''),
    startDate: queryFields.date(getDefaultStartDate),
    endDate: queryFields.date(getDefaultEndDate),
    view: queryFields.oneOf(['', 'same-card'] as const, ''),
  },
  sanitize: values => validateDateRange({ start: values.startDate, end: values.endDate }, 1)
    ? { ...values, startDate: getDefaultStartDate(), endDate: getDefaultEndDate() }
    : values,
  isReady: (): boolean => installmentListQuery.status.value === 'success' || installmentListQuery.status.value === 'empty',
})

// 套用日期控制送出的完整區間，起迄一起更新只觸發一次查詢。
function applyDateRange(range: DateRange): void {
  startDate.value = range.start
  endDate.value = range.end
}

const installmentListQuery = useAsyncQuery({
  key: () => [
    'installments',
    pagination.page.value,
    pagination.pageSize.value,
    filterCardId.value,
    filterStatus.value,
    startDate.value,
    endDate.value,
  ],
  query: ({ signal }) => api.installments.list({
    page: pagination.page.value,
    pageSize: pagination.pageSize.value,
    cardId: filterCardId.value || undefined,
    dateStart: startDate.value || undefined,
    dateEnd: endDate.value || undefined,
    status: filterStatus.value || undefined,
  }, { signal }),
  isEmpty: result => result.items.length === 0,
})
// 未繳應付款由全部付款時程按卡片與截止年月彙總，排序與總額由後端以完整資料計算。
const unpaidGroupsQuery = useAsyncQuery<UnpaidPaymentGroupsResponse>({
  key: () => ['unpaid-groups', filterCardId.value],
  query: ({ signal }) => api.installments.unpaidGroups({ cardId: filterCardId.value || undefined }, { signal }),
  isEmpty: result => result.items.length === 0,
})
// 群組明細每次開啟都重新取得，反映最新的手動付款、匯款與撤銷。
const unpaidDetailGroup = ref<UnpaidPaymentGroup | null>(null)
const unpaidDetailQuery = useAsyncQuery<UnpaidPaymentItemsResponse | null>({
  key: () => ['unpaid-items', unpaidDetailGroup.value?.cardId ?? null, unpaidDetailGroup.value?.dueMonth ?? null, unpaidDetailGroup.value !== null],
  query: ({ signal }) => unpaidDetailGroup.value === null
    ? Promise.resolve(null)
    : api.installments.unpaidItems({ cardId: unpaidDetailGroup.value.cardId, dueMonth: unpaidDetailGroup.value.dueMonth }, { signal }),
  isEmpty: result => result === null || result.items.length === 0,
})
const scheduleInstallmentId = ref<number | null>(null)
const scheduleQuery = useAsyncQuery<Installment | null>({
  key: () => ['installment-detail', scheduleInstallmentId.value],
  query: ({ signal }) => scheduleInstallmentId.value === null
    ? Promise.resolve(null)
    : api.installments.get(scheduleInstallmentId.value, { signal }),
  isEmpty: result => result === null,
})

const installments = computed(() => installmentListQuery.data.value?.items ?? [])
const summary = computed(() => installmentListQuery.data.value?.summary ?? null)
const unpaidGroups = computed(() => unpaidGroupsQuery.data.value?.items ?? [])
// 預設只列近期（逾期、本月、下月）群組；展開狀態只切換顯示列，不改變查詢、排序或兩項金額。
const unpaidExpanded = ref(false)
// 舊版後端缺少近期欄位時無法判斷區間，改列完整群組並標示近期金額不可用。
const unpaidRecentThrough = computed(() => {
  const data = unpaidGroupsQuery.data.value
  return data?.recentThrough !== undefined && data.recentAmount !== undefined ? data.recentThrough : null
})
// 後端已依最早截止日排序；以日期字串比較，未定期限不屬於近期。
const recentUnpaidGroups = computed(() => unpaidRecentThrough.value === null
  ? unpaidGroups.value
  : unpaidGroups.value.filter(group => group.earliestDueDate !== null && group.earliestDueDate.slice(0, 10) <= unpaidRecentThrough.value!))
const hiddenUnpaidGroupCount = computed(() => unpaidGroups.value.length - recentUnpaidGroups.value.length)
const visibleUnpaidGroups = computed(() => unpaidExpanded.value ? unpaidGroups.value : recentUnpaidGroups.value)
// 切換卡片代表新的查看範圍，回到近期模式。
watch(filterCardId, () => {
  unpaidExpanded.value = false
})
const route = useRoute()
const router = useRouter()
// 舊同卡連結的說明只在仍指定該卡時顯示；改選其他卡片即不再是「同卡」語意。
const sameCardCard = computed(() => queryView.value === 'same-card' && filterCardId.value !== ''
  ? creditCards.value.find(card => card.id === filterCardId.value) ?? null
  : null)
// 卡片與網址不一致代表使用者在頁內改選（由網址套用時兩者相同），此時移除同卡說明。
watch(filterCardId, cardId => {
  if (String(cardId) !== route.query.cardId) queryView.value = ''
})

// 群組顯示名稱；未綁卡的分期以「未指定信用卡」表示。
function groupCardLabel(group: UnpaidPaymentGroup): string {
  return group.cardId === null ? '未指定信用卡' : `${group.cardBankName} (${group.cardLastFourDigits})`
}

// 由應繳群組發起網路匯款：導向提款與轉帳頁並預選卡片與截止月份。
function payUnpaidGroup(group: UnpaidPaymentGroup): void {
  if (group.cardId === null || group.dueMonth === null) return
  if (!guardAmountEdit(toast.error)) return
  void requestCardPayment(router, { cardId: group.cardId, dueMonth: group.dueMonth })
}

// 由群組明細開啟原分期的付款時程。
function openScheduleById(installmentId: number): void {
  scheduleInstallmentId.value = installmentId
  scheduleOpen.value = true
}

const scheduleInstallment = computed(() => scheduleQuery.data.value)
const loading = computed(() => installmentListQuery.status.value === 'loading' || installmentListQuery.status.value === 'refreshing')
const saving = computed(() => mutation.status.value === 'submitting' || deleteMutation.status.value === 'submitting' || paymentMutation.status.value === 'submitting')


const modalOpen = ref(false)
useAmountEditorLock(modalOpen)
const editingItem = ref<Installment | null>(null)
const MAX_INSTALLMENT_PERIODS = 60
const form = ref({
  transactionId: null as number | null,
  cardId: null as number | null,
  totalAmount: 0,
  periods: 3,
  perPeriod: 0,
  purchaseDate: timeZone.getToday(),
  description: '',
  categoryId: null as number | null,
})

const formDefault = useFormDefault({
  resource: 'creditCards',
  items: creditCards,
  /** 頁面已在取得完整清單時共用該請求，避免取消表單也讓頁面失去選項。 */
  loadOptions: signal => pageCardLoad ?? fetchCreditCards(signal),
  get: api.creditCards.get,
  // 只預選新增交易的卡片，保留原有付款時程與冪等流程。
  apply: id => { form.value.cardId = id },
  canApply: () => modalOpen.value && !editingItem.value && !saving.value,
})
// 即使由儲存成功或其他途徑關閉，也不得再接受舊預設回應。
watch(modalOpen, open => { if (!open) formDefault.close() }, { flush: 'sync' })
// 範本卡片失效時會清空選擇，需另行提示；分類則保留 ID 並由欄位即時驗證。
const draftNotices = ref<string[]>([])
// 使用者是否實際改過草稿；程式套用的預設或範本不算。
const draftDirty = ref(false)
const saveTemplateOpen = ref(false)
const templateDraft = ref<TemplateDraft | null>(null)
const replaceConfirmOpen = ref(false)
let pendingReplace: (() => void) | null = null
// 每次開啟表單都遞增；套用範本需等參考資料，等待期間若已開啟其他表單則放棄套用。
let draftSession = 0
let pageCardLoad: Promise<boolean> | null = null
let initialCategories: Promise<void> = Promise.resolve()

const scheduleOpen = ref(false)

const confirmOpen = ref(false)
const deletingId = ref<number | null>(null)

const paymentConfirmOpen = ref(false)
useAmountEditorLock(paymentConfirmOpen)
const payingPaymentId = ref<number | null>(null)
const markingAsPaid = ref(true)
const paidDate = ref(timeZone.getToday())
// 確認視窗需要讓使用者核對「哪張卡、哪個項目、第幾期、多少錢、要改成什麼狀態」。
const payingPayment = computed(() => scheduleInstallment.value?.payments.find(payment => payment.id === payingPaymentId.value) ?? null)
const standaloneInstallmentIdempotency = createIdempotencyKeyState()

type InstallmentMutationInput =
  | { operation: 'create'; data: Parameters<typeof api.installments.create>[0]; idempotencyKey: string }
  | { operation: 'update'; id: number; data: Parameters<typeof api.installments.update>[1] }

const mutation = useAsyncMutation<InstallmentMutationInput, unknown>({
  mutate: input => input.operation === 'create'
    ? api.installments.create(input.data, input.idempotencyKey)
    : api.installments.update(input.id, input.data),
  classifyError: error => ({ uncertain: !(error instanceof ApiError && [400, 404, 409, 422].includes(error.status ?? 0)) }),
})
const deleteMutation = useAsyncMutation<number, void>({
  mutate: id => api.installments.delete(id),
  classifyError: error => ({ uncertain: !(error instanceof ApiError && [400, 404, 409, 422].includes(error.status ?? 0)) }),
})
const paymentMutation = useAsyncMutation<
  { id: number; paymentId: number; data: { isPaid: boolean; paidDate?: string } },
  ReturnType<typeof api.installments.markPayment> extends Promise<infer T> ? T : never
>({
  mutate: input => api.installments.markPayment(input.id, input.paymentId, input.data),
  classifyError: error => ({ uncertain: !(error instanceof ApiError && [400, 404, 409, 422].includes(error.status ?? 0)) }),
})

const columns = [
  { key: 'seq', label: '序號' },
  { key: 'purchaseDate', label: '刷卡日期' },
  { key: 'description', label: '描述' },
  { key: 'category', label: '分類' },
  { key: 'card', label: '信用卡' },
  { key: 'totalAmount', label: '總金額', align: 'right' as const },
  { key: 'periods', label: '期數' },
  { key: 'perPeriod', label: '每期金額', align: 'right' as const },
  { key: 'remaining', label: '剩餘期數' },
  { key: 'status', label: '狀態' },
  { key: 'progress', label: '進度' },
]

const cardOptions = computed(() =>
  creditCards.value.map(c => ({
    value: c.id,
    label: `${c.bankName} (${c.lastFourDigits})`,
  }))
)

const stats = computed(() => {
  if (!summary.value) return { total: null, active: null, monthlyDue: null }
  return {
    total: summary.value.totalCount,
    active: summary.value.activeCount,
    monthlyDue: summary.value.dueAmount,
  }
})

// 格式化可為空的信用卡交易摘要，避免把查詢失敗誤呈現為零。
function formatSummaryValue(value: number | null): string {
  return value === null ? '—' : formatMoney(value)
}

// 將列表或明細錯誤轉換為安全的行內訊息。
function queryErrorMessage(error: unknown): string {
  return error instanceof ApiError ? error.userMessage : '信用卡交易資料載入失敗，請重試。'
}

const hasPaidPayments = computed(() =>
  editingItem.value?.payments?.some(p => p.isPaid) ?? false
)

/** 分類選項未完整載入前保留原 ID，避免誤判失效或把未知分類當成未分類送出。 */
const formErrors = computed(() => {
  const errs: Record<string, string> = {}
  if (!form.value.totalAmount || form.value.totalAmount <= 0) errs.totalAmount = '總金額必須大於零'
  if (!Number.isInteger(form.value.periods) || form.value.periods < 1 || form.value.periods > MAX_INSTALLMENT_PERIODS) {
    errs.periods = '期數必須為 1 至 60 期'
  }
  if (!form.value.cardId) errs.cardId = '請選擇信用卡'
  if (!form.value.purchaseDate) errs.purchaseDate = '請選擇刷卡日期'
  if (!form.value.description?.trim()) errs.description = '請填寫交易描述'
  if (!editingItem.value && form.value.categoryId !== null) {
    if (categoriesLoading.value || categoriesError.value) {
      errs.categoryId = '範本指定的分類尚未確認，請重試分類選項或改為未分類。'
    } else if (!expenseCategoryOptions.value.some(option => option.value === form.value.categoryId)) {
      errs.categoryId = '範本指定的分類已失效，請重新選擇或改為未分類。'
    }
  }
  return errs
})

interface SchedulePreviewPayment {
  period: number
  amount: number
  dueDate: string
}

// 依後端相同的拆分規則計算信用卡交易付款預覽金額。
function calculatePreviewAmounts(totalAmount: number, periods: number): number[] {
  if (!Number.isFinite(totalAmount) || totalAmount <= 0 || !Number.isInteger(periods) || periods < 1 || periods > MAX_INSTALLMENT_PERIODS) return []
  const perPeriod = Math.floor(totalAmount / periods)
  const remainder = totalAmount - perPeriod * periods
  return Array.from({ length: periods }, (_, index) => index === periods - 1 ? perPeriod + remainder : perPeriod)
}

/**
 * 依信用卡結帳週期計算付款預覽到期日，規則須與後端 InstallmentScheduleCalculator 一致：
 * 刷卡日晚於結帳日才進入次月結帳，繳款日早於結帳日再順延一月，最後才依期序加月並限制月底。
 * 在前端計算以免輸入時反覆呼叫 API。
 */
function calculatePreviewDueDate(purchaseDate: string, selectedCard: CreditCard, period: number): string {
  const [year, month, day] = purchaseDate.slice(0, 10).split('-').map(Number)
  const statementOffset = day > selectedCard.statementDay ? 1 : 0
  const dueOffset = selectedCard.dueDay < selectedCard.statementDay ? 1 : 0
  const monthIndex = month - 1 + statementOffset + dueOffset + period - 1
  const targetYear = year + Math.floor(monthIndex / 12)
  const targetMonth = (monthIndex % 12) + 1
  const targetDay = Math.min(selectedCard.dueDay, new Date(targetYear, targetMonth, 0).getDate())
  return `${targetYear}-${String(targetMonth).padStart(2, '0')}-${String(targetDay).padStart(2, '0')}`
}

// 將一期交易顯示為一次付清，其餘期數保留一般期數文字。
function formatPeriodLabel(periods: number): string {
  return periods === 1 ? '1 期（一次付清）' : `${periods} 期`
}

const schedulePreview = computed<SchedulePreviewPayment[]>(() => {
  const selectedCard = creditCards.value.find(card => card.id === form.value.cardId)
  if (!selectedCard || !form.value.purchaseDate) return []
  return calculatePreviewAmounts(form.value.totalAmount, form.value.periods).map((amount, index) => ({
    period: index + 1,
    amount,
    dueDate: calculatePreviewDueDate(form.value.purchaseDate, selectedCard, index + 1),
  }))
})

watch([() => form.value.totalAmount, () => form.value.periods], () => {
  if (form.value.totalAmount > 0 && Number.isInteger(form.value.periods) && form.value.periods > 0 && form.value.periods <= MAX_INSTALLMENT_PERIODS) {
    form.value.perPeriod = Math.floor(form.value.totalAmount / form.value.periods)
  } else {
    form.value.perPeriod = 0
  }
})

watch(() => installmentListQuery.data.value?.total, total => {
  if (total !== undefined) pagination.total.value = total
})


/** 頁面首次載入與重試由頁面持有，表單可共用進行中的請求，完成後仍可獨立刷新。 */
async function loadPageCards(): Promise<void> {
  pageCardLoad = fetchCreditCards()
  await pageCardLoad
  pageCardLoad = null
}

/** 只發布最新的完整卡片清單，避免用部分頁面判定範本卡片已失效。 */
async function fetchCreditCards(signal?: AbortSignal): Promise<boolean> {
  const generation = creditCardGuard.next()
  creditCardLoading.value = true
  creditCardError.value = null
  try {
    const result = await api.creditCards.all({ signal })
    if (!creditCardGuard.isLatest(generation)) return false
    // 僅保留當前表單的明確選擇，避免分頁重讀使其看似被清空。
    const selected = modalOpen.value ? creditCards.value.find(card => card.id === form.value.cardId) : undefined
    creditCards.value = result
    if (selected && !creditCards.value.some(card => card.id === selected.id)) creditCards.value.push(selected)
    return true
  } catch (error) {
    if (creditCardGuard.isLatest(generation) && !isRequestCancelled(error)) creditCardError.value = error instanceof ApiError ? error.userMessage : '信用卡選項載入失敗，請重試。'
    return false
  } finally {
    if (creditCardGuard.isLatest(generation)) creditCardLoading.value = false
  }
}

/** 重試只更新完整選項，保留草稿中的手動修改與明確清除的分類。 */
async function fetchCategories(): Promise<void> {
  categoriesLoading.value = true
  categoriesError.value = null
  try {
    categories.value = await api.categories.all()
  } catch (error) {
    if (!isRequestCancelled(error)) categoriesError.value = error instanceof ApiError ? error.userMessage : '分類選項載入失敗，請重試。'
  } finally {
    categoriesLoading.value = false
  }
}

/** 開啟補分類視窗；只改分類，因此不受金額隱私鎖或已繳期款限制。 */
function openCategory(item: Installment): void {
  categoryTarget.value = { id: item.id, description: item.description, categoryId: item.categoryId ?? null }
  categoryDialogOpen.value = true
}

/** 補分類成功後重新查詢列表，確保分類欄與篩選結果來自伺服器。 */
async function handleCategorySaved(): Promise<void> {
  toast.success('分類已更新')
  await installmentListQuery.refresh()
  if (installmentListQuery.status.value === 'stale') toast.error('分類已更新，但信用卡交易列表重新整理失敗')
}

/**
 * 開啟全新的刷卡新增草稿並開始新的邏輯送出；日期一律為業務今日，不帶交易關聯或冪等鍵。
 * 只有卡片未指定時才讀取預設卡；已指定（含已失效）時關閉舊的預設查詢，避免遲到的預設覆蓋。
 */
function showCreateForm(values: Partial<typeof form.value>, notices: string[], useDefaultCard: boolean): void {
  draftSession++
  standaloneInstallmentIdempotency.clear()
  editingItem.value = null
  form.value = {
    transactionId: null,
    cardId: null,
    totalAmount: 0,
    periods: 3,
    perPeriod: 0,
    purchaseDate: timeZone.getToday(),
    description: '',
    categoryId: null,
    ...values,
  }
  draftNotices.value = notices
  draftDirty.value = false
  modalOpen.value = true
  if (useDefaultCard) formDefault.begin()
  else formDefault.close()
}

// 重設 standalone 信用卡交易表單並開始新的邏輯送出。
function openCreate(): void {
  if (!guardAmountEdit(toast.error)) return
  showCreateForm({}, [], true)
}

/**
 * 以刷卡範本開啟新草稿。等卡片與分類載入後才解析參照，才能分辨未指定與已失效；
 * 卡片清單載入失敗時不開啟半套草稿。失效卡片清空要求重選，失效分類保留原 ID 由驗證擋下。
 */
async function openTemplate(template: TransactionTemplate): Promise<void> {
  if (!guardAmountEdit(toast.error)) return
  const session = ++draftSession
  await Promise.all([pageCardLoad, initialCategories])
  if (session !== draftSession) return
  if (creditCardError.value) {
    toast.error('信用卡選項載入失敗，未套用範本；請稍後再從快速新增選擇範本。')
    return
  }
  const notices: string[] = []
  const cardId = template.cardId === null ? null : creditCards.value.find(card => card.id === template.cardId)?.id ?? null
  if (template.cardId !== null && cardId === null) notices.push('範本指定的信用卡已失效，請重新選擇。')
  showCreateForm({
    cardId,
    totalAmount: template.amount ?? 0,
    periods: template.periods ?? 3,
    description: template.description ?? '',
    categoryId: template.categoryId,
  }, notices, template.cardId === null)
}

/** 快速新增的入口；表單已開啟且使用者改過內容時，先確認是否捨棄，不默默覆蓋手動輸入。 */
function handleQuickEntry(_kind: QuickEntryKind, template: TransactionTemplate | null): void {
  const open = () => template ? void openTemplate(template) : openCreate()
  if (modalOpen.value && !editingItem.value && draftDirty.value) {
    pendingReplace = open
    replaceConfirmOpen.value = true
    return
  }
  open()
}

/** 使用者確認捨棄目前草稿後，才開啟新的草稿。 */
function confirmReplaceDraft(): void {
  const open = pendingReplace
  pendingReplace = null
  replaceConfirmOpen.value = false
  open?.()
}

/** 另存可省略金額，但和建立交易一樣不能複製無法確認的分類。 */
function openSaveTemplate(): void {
  if (formErrors.value.categoryId) return
  templateDraft.value = templateDraftFromCard(form.value)
  saveTemplateOpen.value = true
}

/** 範本儲存成功的回饋與記帳結果分開呈現，明確告知未建立交易。 */
function handleTemplateSaved(template: TransactionTemplate): void {
  toast.success(`已儲存範本「${template.name}」，尚未建立交易`)
}

// 關閉信用卡交易表單時捨棄本次開啟期間的冪等命令狀態。
function handleModalOpenChange(open: boolean): void {
  modalOpen.value = open
  if (!open) standaloneInstallmentIdempotency.clear()
}

// 補齊歷史卡片選項與付款預覽，再載入編輯表單，不先進行 optimistic 變更。
function openEdit(item: Installment): void {
  if (!guardAmountEdit(toast.error)) return
  draftSession++
  draftNotices.value = []
  formDefault.close()
  if (item.card?.id === item.cardId && !creditCards.value.some(card => card.id === item.cardId)) {
    creditCards.value.push(item.card)
  }
  editingItem.value = item
  form.value = {
    transactionId: item.transactionId,
    cardId: item.cardId,
    totalAmount: item.totalAmount,
    periods: item.periods,
    perPeriod: item.perPeriod,
    purchaseDate: item.purchaseDate?.slice(0, 10) || timeZone.getToday(),
    description: item.description || '',
    categoryId: item.categoryId ?? null,
  }
  modalOpen.value = true
}

// 以單一冪等命令建立或原子更新信用卡交易付款時程。
async function save(): Promise<void> {
  const errs = formErrors.value
  if (saving.value || creditCardLoading.value || creditCardError.value || Object.keys(errs).length > 0) return

  formDefault.freeze()
  let mutationSucceeded = false
  try {
    if (editingItem.value) {
      await mutation.submit({ operation: 'update', id: editingItem.value.id, data: {
        cardId: form.value.cardId,
        totalAmount: form.value.totalAmount,
        periods: form.value.periods,
        purchaseDate: form.value.purchaseDate,
        description: form.value.description,
      } })
      toast.success('信用卡交易已更新')
    } else {
      const createRequest = {
        transactionId: form.value.transactionId,
        cardId: form.value.cardId,
        totalAmount: form.value.totalAmount,
        periods: form.value.periods,
        purchaseDate: form.value.purchaseDate,
        description: form.value.description,
        // 未選分類時不送欄位，維持舊冪等雜湊；選了分類則改變內容並取得新的冪等鍵。
        ...(form.value.categoryId === null ? {} : { categoryId: form.value.categoryId }),
      }
      const idempotencyKey = standaloneInstallmentIdempotency.prepare(createRequest)
      await mutation.submit({ operation: 'create', data: createRequest, idempotencyKey })
      standaloneInstallmentIdempotency.clear()
      toast.success('信用卡交易已建立')
    }
    modalOpen.value = false
    mutationSucceeded = true
  } catch (e) {
      toast.error(e instanceof ApiError ? e.userMessage : '信用卡交易儲存失敗')
  }

  if (mutationSucceeded) {
    await installmentListQuery.refresh()
    if (installmentListQuery.status.value === 'stale') {
      toast.error('已儲存，但信用卡交易列表重新整理失敗')
    }
  }
}

// 開啟指定信用卡交易的刪除確認視窗。
function confirmDelete(id: number): void {
  deletingId.value = id
  confirmOpen.value = true
}

// 確認刪除信用卡交易後重新整理目前查詢。
async function doDelete(): Promise<void> {
  if (deletingId.value !== null) {
    const id = deletingId.value
    confirmOpen.value = false
    deletingId.value = null

    try {
      await deleteMutation.submit(id)
       toast.success('信用卡交易已刪除')
      await installmentListQuery.refresh()
      if (installmentListQuery.status.value === 'stale') {
         toast.error('已刪除，但信用卡交易列表重新整理失敗')
      }
    } catch (e) {
      toast.error(e instanceof ApiError ? e.userMessage : '刪除失敗')
    }
  }
}

// 選取信用卡交易並開啟獨立擁有的付款時程查詢。
function openSchedule(item: Installment): void {
  scheduleInstallmentId.value = item.id
  scheduleOpen.value = true
}

// 以明確目標狀態開啟付款確認視窗，而不是依賴 toggle。
function confirmMarkPayment(paymentId: number, isPaid: boolean): void {
  if (!guardAmountEdit(toast.error)) return
  // 匯款已繳的期款須經由刪除匯款還原，不提供手動取消或改實繳日。
  if (scheduleInstallment.value?.payments.find(payment => payment.id === paymentId)?.linkedWithdrawalId) return
  payingPaymentId.value = paymentId
  markingAsPaid.value = !isPaid
  paidDate.value = timeZone.getToday()
  paymentConfirmOpen.value = true
}

// 套用確認後的已繳或未繳狀態並重新整理衍生信用卡交易資料。
async function doMarkPayment(): Promise<void> {
  if (!scheduleInstallment.value || payingPaymentId.value === null) return

  const id = scheduleInstallment.value.id
  const paymentId = payingPaymentId.value

  if (markingAsPaid.value && !paidDate.value) {
    toast.error('請選擇實際繳款日')
    return
  }

  try {
    const paymentRequest = markingAsPaid.value
      ? { isPaid: true, paidDate: paidDate.value }
      : { isPaid: false }
    const updated = await paymentMutation.submit({ id, paymentId, data: paymentRequest })
    paymentConfirmOpen.value = false
    payingPaymentId.value = null
    toast.success(markingAsPaid.value ? '已標記為已繳款' : '已取消繳款標記')
    if (scheduleQuery.data.value) {
      scheduleQuery.data.value = {
        ...scheduleQuery.data.value,
        remainingPeriods: updated.remainingPeriods,
        status: updated.status,
        payments: updated.payments,
      }
    }
    await Promise.all([installmentListQuery.refresh(), unpaidGroupsQuery.refresh()])
    if (installmentListQuery.status.value === 'stale' || unpaidGroupsQuery.status.value === 'stale') {
       toast.error('付款狀態已更新，但信用卡交易列表重新整理失敗')
    }
  } catch (e) {
     toast.error(e instanceof ApiError ? e.userMessage : '信用卡付款狀態更新失敗')
  }
}

// 格式化信用卡交易列表中的信用卡名稱。
function getCardDisplay(inst: Installment): string {
  if (inst.card) return `${inst.card.bankName} (${inst.card.lastFourDigits})`
  return '-'
}

// 格式化可選日期，不自行捏造缺少的日期。
function formatDate(dateStr: string | undefined | null): string {
  if (!dateStr) return '-'
  return formatDateOnly(dateStr)
}

// 計算信用卡交易已繳期數的進度百分比。
function progressPercent(inst: Installment): number {
  if (inst.periods === 0) return 0
  return Math.round(((inst.periods - inst.remainingPeriods) / inst.periods) * 100)
}

/** 預設卡僅需等卡片清單，套用範本則同時等待分類。 */
onMounted(() => {
  void loadPageCards()
  initialCategories = fetchCategories()
})

useQuickEntryTarget(['creditCard'], handleQuickEntry)
</script>

<template>
  <div class="p-4 lg:p-6">
    <div class="flex items-center justify-between mb-6">
      <div>
        <h1 class="text-2xl font-bold text-text-primary">信用卡交易</h1>
        <p class="text-xs text-text-secondary mt-1">刷卡消費與付款管理 · Credit Card Transactions</p>
      </div>
      <Button @click="openCreate">+ 新增交易</Button>
    </div>

    <div class="grid grid-cols-1 sm:grid-cols-3 gap-4 mb-6">
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-info flex items-center justify-center">
            <Icon name="receipt" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">總交易筆數</p>
            <p class="text-xl font-bold text-text-primary">{{ stats.total ?? '—' }} 筆</p>
          </div>
        </div>
      </Card>
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-warning flex items-center justify-center">
            <Icon name="clock" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">進行中</p>
            <p class="text-xl font-bold text-text-primary">{{ stats.active ?? '—' }} 筆</p>
          </div>
        </div>
      </Card>
      <Card>
        <div class="flex items-center gap-4">
          <div class="w-11 h-11 rounded-xl bg-color-credit flex items-center justify-center">
            <Icon name="credit-card" :size="22" class="text-text-on-accent" />
          </div>
          <div>
            <p class="text-xs text-text-secondary">本月應繳總額</p>
            <p class="text-xl font-bold text-color-credit-text">{{ formatSummaryValue(stats.monthlyDue) }}</p>
          </div>
        </div>
      </Card>
    </div>

    <section aria-labelledby="unpaid-groups-title" class="mb-6">
      <Card>
        <div class="flex flex-wrap items-center justify-between gap-2 mb-1">
          <h2 id="unpaid-groups-title" class="text-sm font-semibold text-text-primary">未繳應付款</h2>
          <span v-if="unpaidGroupsQuery.data.value" class="text-xs text-text-secondary">{{ unpaidGroupsQuery.data.value.groupCount }} 組</span>
        </div>
        <p class="mb-3 text-xs text-text-tertiary">依付款時程按信用卡與截止月份估算，非銀行正式帳單。</p>
        <QueryState
          v-if="unpaidGroupsQuery.status.value === 'loading' || unpaidGroupsQuery.status.value === 'error'"
          :status="unpaidGroupsQuery.status.value"
          :error-message="queryErrorMessage(unpaidGroupsQuery.error.value)"
          :retry="unpaidGroupsQuery.retry"
        />
        <div v-else-if="unpaidGroups.length === 0" class="flex items-center gap-2 text-sm text-color-income-text">
          <Icon name="check-circle" :size="18" />
          <span>目前無未繳應付款</span>
        </div>
        <template v-else>
          <div id="unpaid-groups-region">
            <p v-if="visibleUnpaidGroups.length === 0" class="py-2 text-sm text-text-secondary">近期無應繳款項</p>
            <div v-else class="overflow-x-auto">
              <table class="w-full text-sm">
                <caption class="sr-only">{{ unpaidExpanded || unpaidRecentThrough === null ? '未繳應付款' : '近期未繳應付款' }}</caption>
                <thead>
                  <tr class="border-b border-border-default">
                    <th scope="col" class="text-left py-2 pr-2 text-text-secondary font-medium">信用卡</th>
                    <th scope="col" class="text-left py-2 pr-2 text-text-secondary font-medium">截止月份</th>
                    <th scope="col" class="text-right py-2 pr-2 text-text-secondary font-medium">筆數</th>
                    <th scope="col" class="text-right py-2 pr-2 text-text-secondary font-medium">應繳金額</th>
                    <th scope="col" class="text-left py-2 pr-2 text-text-secondary font-medium">最早截止日</th>
                    <th scope="col" class="text-left py-2 pr-2 text-text-secondary font-medium">狀態</th>
                    <th scope="col" class="py-2 text-text-secondary font-medium"><span class="sr-only">操作</span></th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="group in visibleUnpaidGroups" :key="`${group.cardId}-${group.dueMonth}`" class="border-b border-border-default last:border-b-0">
                    <td class="py-2 pr-2 text-text-primary">{{ groupCardLabel(group) }}</td>
                    <td class="py-2 pr-2 text-text-primary">{{ group.dueMonth ?? '未定期限' }}</td>
                    <td class="py-2 pr-2 text-right text-text-primary">{{ group.count }}</td>
                    <td class="py-2 pr-2 text-right text-text-primary font-medium">{{ formatMoney(group.amount) }}</td>
                    <td
                      class="py-2 pr-2"
                      :class="group.earliestDueDate && isDateOnlyBefore(group.earliestDueDate, timeZone.getToday()) ? 'text-color-expense-text font-medium' : 'text-text-primary'"
                    >
                      {{ formatDate(group.earliestDueDate) }}
                    </td>
                    <td
                      class="py-2 pr-2 text-xs font-medium"
                      :class="group.earliestDueDate ? {
                        'text-color-expense-text': describeDueDate(group.earliestDueDate, timeZone.getToday()).tone === 'overdue',
                        'text-color-warning-text': describeDueDate(group.earliestDueDate, timeZone.getToday()).tone === 'soon',
                        'text-text-secondary': describeDueDate(group.earliestDueDate, timeZone.getToday()).tone === 'normal',
                      } : 'text-text-secondary'"
                    >
                      {{ group.earliestDueDate ? describeDueDate(group.earliestDueDate, timeZone.getToday()).text : '未定期限' }}
                    </td>
                    <td class="py-1 text-right whitespace-nowrap">
                      <button
                        type="button"
                        :aria-label="`查看 ${groupCardLabel(group)} ${group.dueMonth ?? '未定期限'} 的應繳明細`"
                        class="inline-flex min-h-11 items-center rounded-lg px-2 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                        @click="unpaidDetailGroup = group"
                      >查看明細</button>
                      <button
                        v-if="group.cardId !== null && group.dueMonth !== null"
                        type="button"
                        :aria-label="`繳納 ${groupCardLabel(group)} ${group.dueMonth} 卡費`"
                        class="inline-flex min-h-11 items-center rounded-lg px-2 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                        @click="payUnpaidGroup(group)"
                      >繳款</button>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
          </div>
          <div class="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 pt-2 mt-2 border-t border-border-default">
            <button
              v-if="hiddenUnpaidGroupCount > 0"
              type="button"
              aria-controls="unpaid-groups-region"
              :aria-expanded="unpaidExpanded"
              class="inline-flex min-h-11 items-center gap-1 rounded-lg px-2 text-sm font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
              @click="unpaidExpanded = !unpaidExpanded"
            >{{ unpaidExpanded ? '收合為近期' : `展開其餘 ${hiddenUnpaidGroupCount} 組` }}</button>
            <div class="ml-auto flex flex-wrap justify-end gap-x-4 gap-y-1 text-sm text-text-secondary">
              <span v-if="unpaidRecentThrough !== null">近期應繳（截至 {{ formatDate(unpaidRecentThrough) }}） <strong class="text-text-primary">{{ formatMoney(unpaidGroupsQuery.data.value?.recentAmount ?? 0) }}</strong></span>
              <span v-else>近期應繳 <strong class="text-text-primary">暫不可用</strong></span>
              <span>未繳總額 <strong class="text-text-primary">{{ formatMoney(unpaidGroupsQuery.data.value?.totalAmount ?? 0) }}</strong></span>
            </div>
          </div>
        </template>
      </Card>
    </section>

    <div v-if="creditCardLoading || creditCardError" class="mb-6">
      <Card>
        <div v-if="creditCardLoading" role="status" aria-live="polite" class="py-2 text-center text-sm text-text-tertiary">
          正在載入信用卡選項...
        </div>
        <div v-else role="alert" class="flex items-center justify-between gap-3 text-sm text-color-warning-text">
          <span>{{ creditCardError }}</span>
          <Button type="button" variant="ghost" @click="loadPageCards">重試信用卡選項</Button>
        </div>
      </Card>
    </div>

    <Card>
      <div v-if="sameCardCard" role="status" class="mb-4 rounded-lg border border-color-info-text/40 bg-color-info-bg px-3 py-2 text-sm text-color-info-text">
        <p class="font-medium">同卡交易查詢，非應繳明細</p>
        <p class="mt-1 text-xs">顯示 {{ sameCardCard.bankName }} ({{ sameCardCard.lastFourDigits }}) 於 {{ startDate }} ~ {{ endDate }} 刷卡的交易，可調整下方期間；各期應繳請由上方「未繳應付款」查看明細。</p>
      </div>
      <div class="flex flex-wrap items-center gap-3 mb-4">
        <DateRangeFilter
          class="w-full md:w-auto"
          id-prefix="installment"
          :start="startDate"
          :end="endDate"
          :today="timeZone.getToday()"
          @change="applyDateRange"
        />
        <span class="text-sm font-medium text-text-primary ml-2">信用卡</span>
        <select
          v-model="filterCardId"
          :disabled="creditCardLoading || Boolean(creditCardError)"
          class="px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        >
          <option value="">全部</option>
          <option v-for="c in creditCards" :key="c.id" :value="c.id">{{ c.bankName }} ({{ c.lastFourDigits }})</option>
        </select>
        <span class="text-sm font-medium text-text-primary ml-2">狀態</span>
        <select
          v-model="filterStatus"
          class="px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        >
          <option value="">全部</option>
          <option value="Active">進行中</option>
          <option value="PaidOff">已結清</option>
        </select>
        <button
          type="button"
          class="min-h-11 rounded-lg px-3 text-sm font-medium text-accent-primary cursor-pointer hover:bg-bg-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
          @click="resetQueryState"
        >清除條件</button>
      </div>
      <DataTable caption="信用卡交易"
        :columns="columns"
        :loading="loading"
        :items="installments"
        :error="installmentListQuery.status.value === 'error' || installmentListQuery.status.value === 'stale' ? queryErrorMessage(installmentListQuery.error.value) : null"
        :refreshing="installmentListQuery.status.value === 'refreshing'"
        :retry="installmentListQuery.retry"
      >
        <template #empty>
          <div class="text-center text-text-tertiary py-4">尚無信用卡交易資料</div>
        </template>
        <tr v-for="(item, idx) in installments" :key="item.id" class="border-b border-border-default hover:bg-bg-raised">
          <td class="py-3 px-4 text-text-secondary text-sm w-[60px]">{{ (pagination.page.value - 1) * pagination.pageSize.value + idx + 1 }}</td>
          <td class="py-3 px-4 text-text-primary text-sm whitespace-nowrap w-[100px]">{{ formatDate(item.purchaseDate) }}</td>
          <td class="py-3 px-4 text-text-primary text-sm">{{ item.description }}</td>
          <td class="py-3 px-4 text-sm" :class="item.categoryName ? 'text-text-primary' : 'text-text-tertiary'">{{ item.categoryName ?? '未分類' }}</td>
          <td class="py-3 px-4 text-text-primary text-sm">{{ getCardDisplay(item) }}</td>
          <td class="py-3 px-4 text-text-primary font-bold text-sm w-[130px] text-right">{{ formatMoney(item.totalAmount) }}</td>
           <td class="py-3 px-4 text-text-primary text-sm w-[140px]">{{ formatPeriodLabel(item.periods) }}</td>
          <td class="py-3 px-4 text-text-primary text-sm w-[120px] text-right">{{ formatMoney(item.perPeriod) }}</td>
          <td class="py-3 px-4 text-text-primary text-sm w-[90px]">{{ item.remainingPeriods }}</td>
          <td class="py-3 px-4 w-[90px]">
            <span
              class="inline-flex items-center px-2 py-0.5 rounded text-xs font-medium"
              :class="item.status === 'PaidOff'
                 ? 'bg-color-income-bg text-color-income-text'
                 : 'bg-color-info-bg text-color-info-text'"
            >
              {{ item.status === 'PaidOff' ? '已結清' : '進行中' }}
            </span>
          </td>
          <td class="py-3 px-4 w-[130px]">
            <div class="flex items-center gap-2">
              <div class="flex-1 h-2 bg-bg-raised rounded-full overflow-hidden">
                <div
                  class="h-full rounded-full transition-all"
                  :class="progressPercent(item) >= 100 ? 'bg-color-income' : 'bg-color-info'"
                  :style="{ width: `${progressPercent(item)}%` }"
                />
              </div>
              <span class="text-xs text-text-secondary w-[40px]">{{ progressPercent(item) }}%</span>
            </div>
          </td>
          <td class="py-3 px-4 w-[120px]">
            <div class="flex items-center gap-1">
              <button
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors"
                title="檢視時程"
                :aria-label="`檢視 ${item.description} 的付款時程`"
                @click="openSchedule(item)"
              >
                <Icon name="calendar" :size="16" />
              </button>
              <button
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors"
                title="設定分類"
                :aria-label="`設定 ${item.description} 的分類`"
                @click="openCategory(item)"
              >
                <Icon name="hash" :size="16" />
              </button>
              <button
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors"
                title="編輯"
                @click="openEdit(item)"
              >
                <Icon name="pencil" :size="16" />
              </button>
              <button
                class="p-1.5 rounded-lg hover:bg-bg-raised text-color-expense-text cursor-pointer transition-colors"
                title="刪除"
                @click="confirmDelete(item.id)"
              >
                <Icon name="trash-2" :size="16" />
              </button>
            </div>
          </td>
        </tr>
      </DataTable>

      <div class="flex items-center justify-between px-4 py-3 border-t border-border-default">
        <span class="text-sm text-text-secondary">共 {{ pagination.total.value }} 筆</span>
        <div class="flex items-center gap-2">
          <Button variant="ghost" :disabled="!pagination.hasPrev.value" @click="pagination.prev()">上一頁</Button>
          <span class="text-sm text-text-secondary">{{ pagination.page.value }} / {{ pagination.totalPages.value }}</span>
          <Button variant="ghost" :disabled="!pagination.hasNext.value" @click="pagination.next()">下一頁</Button>
        </div>
      </div>
    </Card>

    <Modal :open="modalOpen" :title="editingItem ? '編輯信用卡交易' : '新增信用卡交易'" @update:open="handleModalOpenChange">
      <form class="space-y-4" @submit.prevent="save" @input="draftDirty = true">
        <div v-if="!editingItem && draftNotices.length > 0" role="status" class="rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
          <p v-for="notice in draftNotices" :key="notice">{{ notice }}</p>
        </div>
        <div>
          <label for="credit-card-transaction-description" class="block text-sm font-medium text-text-primary mb-1">交易描述</label>
          <Input id="credit-card-transaction-description" v-model="form.description" :error="formErrors.description" />
        </div>
        <div class="grid grid-cols-2 gap-4">
          <div>
            <label for="credit-card-transaction-total-amount" class="block text-sm font-medium text-text-primary mb-1">總金額</label>
            <Input
              id="credit-card-transaction-total-amount"
              :model-value="form.totalAmount || ''"
              type="number"
              step="0.01"
              :disabled="hasPaidPayments"
              :error="formErrors.totalAmount"
              @update:model-value="form.totalAmount = Number($event) || 0"
            />
            <p v-if="hasPaidPayments" class="mt-1 text-xs text-color-warning-text">已有繳款記錄，不可修改</p>
          </div>
          <div>
            <label for="credit-card-transaction-periods" class="block text-sm font-medium text-text-primary mb-1">期數</label>
            <Input
              id="credit-card-transaction-periods"
              :model-value="form.periods"
              type="number"
              step="1"
              :min="1"
              :max="MAX_INSTALLMENT_PERIODS"
              :disabled="hasPaidPayments"
              :error="formErrors.periods"
              @update:model-value="form.periods = Number.isFinite(Number($event)) ? Number($event) : 0"
            />
            <p v-if="!hasPaidPayments && !formErrors.periods" class="mt-1 text-xs text-text-tertiary">期數必須為 1 至 60 期</p>
            <p v-if="hasPaidPayments" class="mt-1 text-xs text-color-warning-text">已有繳款記錄，不可修改</p>
          </div>
        </div>
        <div>
          <label for="credit-card-transaction-card" class="block text-sm font-medium text-text-primary mb-1">信用卡</label>
          <Select
            id="credit-card-transaction-card"
            :model-value="form.cardId ?? ''"
            :options="cardOptions"
            placeholder="選擇信用卡"
            :disabled="hasPaidPayments || creditCardLoading || Boolean(creditCardError)"
            @update:model-value="formDefault.touch(); form.cardId = Number($event) || null"
          />
          <p v-if="hasPaidPayments" class="mt-1 text-xs text-color-warning-text">已有繳款記錄，不可修改</p>
          <p v-else-if="formErrors.cardId" class="mt-1 text-xs text-color-expense-text">{{ formErrors.cardId }}</p>
          <div v-if="!editingItem && formDefault.errorMessage.value" role="status" class="mt-1 text-xs text-color-warning-text">
            {{ formDefault.errorMessage.value }}
            <Button type="button" variant="ghost" :disabled="formDefault.loading.value || saving" @click="formDefault.retry">重試預設設定</Button>
          </div>
        </div>
        <div>
          <label v-if="!editingItem" for="credit-card-transaction-category" class="block text-sm font-medium text-text-primary mb-1">支出分類（選填）</label>
          <p v-else class="block text-sm font-medium text-text-primary mb-1">支出分類</p>
          <Select
            v-if="!editingItem"
            id="credit-card-transaction-category"
            :model-value="form.categoryId ?? ''"
            :options="expenseCategoryOptions"
            placeholder="未分類"
            :error="formErrors.categoryId"
            :disabled="categoriesLoading || Boolean(categoriesError)"
            @update:model-value="form.categoryId = Number($event) || null"
          />
          <p v-else class="text-sm text-text-secondary">
            {{ editingItem.categoryName ?? '未分類' }}（請在列表使用「設定分類」變更）
          </p>
          <div v-if="!editingItem && (categoriesError || categoriesLoading || formErrors.categoryId)" class="mt-1 flex flex-wrap items-center gap-2 text-xs text-color-warning-text">
            <span v-if="categoriesLoading" role="status">正在載入分類選項…</span>
            <span v-else-if="categoriesError" role="status">{{ categoriesError }}{{ form.categoryId === null ? '，仍可儲存為未分類。' : '' }}</span>
            <Button v-if="categoriesError" type="button" variant="ghost" @click="fetchCategories">重試分類選項</Button>
            <Button v-if="formErrors.categoryId" type="button" variant="ghost" @click="form.categoryId = null; draftDirty = true">改為未分類</Button>
          </div>
        </div>
        <div>
          <label for="credit-card-transaction-date" class="block text-sm font-medium text-text-primary mb-1">刷卡日期</label>
          <input
            id="credit-card-transaction-date"
            v-model="form.purchaseDate"
            type="date"
            :disabled="hasPaidPayments"
            class="w-full px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary disabled:opacity-60 disabled:cursor-not-allowed"
          />
          <p v-if="hasPaidPayments" class="mt-1 text-xs text-color-warning-text">已有繳款記錄，不可修改</p>
          <p v-else-if="formErrors.purchaseDate" class="mt-1 text-xs text-color-expense-text">{{ formErrors.purchaseDate }}</p>
        </div>
        <div v-if="schedulePreview.length > 0" data-testid="credit-card-transaction-schedule-preview" class="rounded-lg border border-border-default bg-bg-raised p-3">
          <div class="flex items-center justify-between gap-3 mb-2">
            <h3 class="text-sm font-semibold text-text-primary">付款時程預覽</h3>
            <span class="text-xs text-text-secondary">{{ formatPeriodLabel(form.periods) }}</span>
          </div>
          <div class="space-y-2 text-xs">
            <div v-for="payment in schedulePreview" :key="payment.period" class="flex items-center justify-between gap-3 text-text-secondary">
              <span>第 {{ payment.period }} 期 · {{ formatDate(payment.dueDate) }}</span>
              <span class="font-medium text-text-primary">{{ formatMoney(payment.amount) }}</span>
            </div>
          </div>
        </div>
        <div class="flex flex-wrap justify-end gap-3 pt-2">
          <Button variant="ghost" type="button" class="mr-auto" :disabled="saving || Boolean(formErrors.categoryId)" @click="openSaveTemplate">另存為範本</Button>
          <Button variant="ghost" type="button" @click="handleModalOpenChange(false)">取消</Button>
          <Button type="submit" :loading="saving" :disabled="Boolean(formErrors.categoryId)">儲存</Button>
        </div>
      </form>
    </Modal>

    <SaveTemplateDialog v-model:open="saveTemplateOpen" :draft="templateDraft" @saved="handleTemplateSaved" />

    <ConfirmDialog
      :open="replaceConfirmOpen"
      title="捨棄目前的草稿？"
      description="目前的新增表單有尚未儲存的修改，開啟新的草稿會捨棄這些內容。"
      confirm-text="捨棄並開啟"
      variant="warning"
      @update:open="replaceConfirmOpen = $event"
      @confirm="confirmReplaceDraft"
    />

    <Modal :open="scheduleOpen" title="付款時程" size="lg" @update:open="scheduleOpen = $event">
      <QueryState
        :status="scheduleQuery.status.value"
        :error-message="queryErrorMessage(scheduleQuery.error.value)"
        :retry="scheduleQuery.retry"
      >
      <div v-if="scheduleInstallment" class="space-y-4">
        <div class="flex items-center justify-between text-sm">
          <span class="text-text-secondary">
            {{ scheduleInstallment.description }} · {{ formatPeriodLabel(scheduleInstallment.periods) }}
          </span>
          <span class="font-medium text-text-primary">{{ formatMoney(scheduleInstallment.totalAmount) }}</span>
        </div>
        <table class="w-full text-sm">
          <thead>
            <tr class="border-b border-border-default">
              <th class="text-left py-2 px-2 text-text-secondary font-medium">期數</th>
              <th class="text-right py-2 px-2 text-text-secondary font-medium">應繳金額</th>
              <th class="text-left py-2 px-2 text-text-secondary font-medium">預計繳款截止日</th>
              <th class="text-left py-2 px-2 text-text-secondary font-medium">實際繳款日</th>
              <th class="text-center py-2 px-2 text-text-secondary font-medium">狀態</th>
              <th class="py-2 px-2 w-[60px]"></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in scheduleInstallment.payments" :key="p.id" class="border-b border-border-default">
              <td class="py-2 px-2 text-text-primary">第 {{ p.period }} 期</td>
              <td class="py-2 px-2 text-right text-text-primary font-medium">{{ formatMoney(p.amount) }}</td>
              <td class="py-2 px-2 text-text-primary">{{ p.dueDate ? formatDate(p.dueDate) : '-' }}</td>
              <td class="py-2 px-2 text-text-primary">{{ p.paidDate ? formatDate(p.paidDate) : '-' }}</td>
              <td class="py-2 px-2 text-center">
                <span
                  class="inline-flex items-center px-2 py-0.5 rounded text-xs font-medium"
                  :class="p.isPaid
                     ? 'bg-color-income-bg text-color-income-text'
                     : 'bg-bg-raised text-text-secondary'"
                >
                  {{ p.linkedWithdrawalId ? '匯款已繳' : p.isPaid ? '已繳' : '未繳' }}
                </span>
              </td>
              <td class="py-2 px-2 text-center">
                <RouterLink
                  v-if="p.linkedWithdrawalId"
                  :to="{ path: '/withdrawals', query: { kind: 'CardTransfer', cardId: scheduleInstallment.cardId ?? undefined, startDate: p.paidDate ?? undefined, endDate: p.paidDate ?? undefined } }"
                  class="inline-flex min-h-11 items-center px-2 text-xs font-medium text-accent-primary hover:underline"
                  @click="scheduleOpen = false"
                >查看匯款紀錄</RouterLink>
                <button
                  v-else-if="!p.isPaid"
                  class="px-2 py-1 rounded text-xs font-medium bg-color-income-bg text-color-income-text hover:bg-bg-raised cursor-pointer transition-colors"
                  @click="confirmMarkPayment(p.id, false)"
                >
                  標記已繳
                </button>
                <button
                  v-else
                  class="px-2 py-1 rounded text-xs font-medium bg-bg-raised text-text-secondary hover:bg-bg-active cursor-pointer transition-colors"
                  @click="confirmMarkPayment(p.id, true)"
                >
                  取消已繳
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      </QueryState>
    </Modal>

    <InstallmentCategoryDialog
      :open="categoryDialogOpen"
      :target="categoryTarget"
      :categories="categories"
      :categories-loading="categoriesLoading"
      :categories-error="categoriesError"
      @update:open="categoryDialogOpen = $event"
      @saved="handleCategorySaved"
      @retry-categories="fetchCategories"
    />

    <ConfirmDialog
      :open="confirmOpen"
       title="刪除信用卡交易"
       description="確定要刪除此信用卡交易嗎？相關的付款記錄也將一併刪除。"
      variant="danger"
      @update:open="confirmOpen = $event"
      @confirm="doDelete"
    />

    <Modal
      :open="unpaidDetailGroup !== null"
      :title="unpaidDetailGroup ? `${groupCardLabel(unpaidDetailGroup)} · ${unpaidDetailGroup.dueMonth ?? '未定期限'} 應繳明細` : '應繳明細'"
      size="lg"
      @update:open="!$event && (unpaidDetailGroup = null)"
    >
      <QueryState
        :status="unpaidDetailQuery.status.value"
        :error-message="queryErrorMessage(unpaidDetailQuery.error.value)"
        :retry="unpaidDetailQuery.retry"
        empty-message="此群組已沒有未繳期款"
      >
        <div v-if="unpaidDetailQuery.data.value" class="space-y-3">
          <p v-if="unpaidDetailGroup?.dueMonth === null" class="text-xs text-text-tertiary">
            這些期款沒有截止日，無法歸入月份繳款；請查看原時程確認。
          </p>
          <div class="overflow-x-auto">
            <table class="w-full text-sm">
              <caption class="sr-only">應繳期款明細</caption>
              <thead>
                <tr class="border-b border-border-default">
                  <th scope="col" class="text-left py-2 px-2 text-text-secondary font-medium">項目</th>
                  <th scope="col" class="text-left py-2 px-2 text-text-secondary font-medium">期別</th>
                  <th scope="col" class="text-left py-2 px-2 text-text-secondary font-medium">刷卡日</th>
                  <th scope="col" class="text-left py-2 px-2 text-text-secondary font-medium">截止日</th>
                  <th scope="col" class="text-right py-2 px-2 text-text-secondary font-medium">金額</th>
                  <th scope="col" class="py-2 px-2"><span class="sr-only">操作</span></th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="item in unpaidDetailQuery.data.value.items" :key="item.paymentId" class="border-b border-border-default">
                  <td class="py-2 px-2 text-text-primary wrap-anywhere">{{ item.description || '未命名項目' }}</td>
                  <td class="py-2 px-2 text-text-primary">第 {{ item.period }}/{{ item.periods }} 期</td>
                  <td class="py-2 px-2 text-text-primary">{{ formatDate(item.purchaseDate) }}</td>
                  <td class="py-2 px-2 text-text-primary">{{ formatDate(item.dueDate) }}</td>
                  <td class="py-2 px-2 text-right text-text-primary font-medium">{{ formatMoney(item.amount) }}</td>
                  <td class="py-1 px-2 text-right">
                    <button
                      type="button"
                      class="inline-flex min-h-11 items-center rounded-lg px-2 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer"
                      :aria-label="`查看 ${item.description || '未命名項目'} 的付款時程`"
                      @click="unpaidDetailGroup = null; openScheduleById(item.installmentId)"
                    >查看時程</button>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
          <div class="flex items-center justify-between border-t border-border-default pt-2">
            <span class="text-sm text-text-secondary">
              共 {{ unpaidDetailQuery.data.value.count }} 筆 · 合計 <strong class="text-text-primary">{{ formatMoney(unpaidDetailQuery.data.value.totalAmount) }}</strong>
            </span>
            <Button
              v-if="unpaidDetailGroup && unpaidDetailGroup.cardId !== null && unpaidDetailGroup.dueMonth !== null"
              type="button"
              @click="payUnpaidGroup(unpaidDetailGroup)"
            >繳款</Button>
          </div>
        </div>
      </QueryState>
    </Modal>

    <Modal :open="paymentConfirmOpen" :title="markingAsPaid ? '標記已繳款' : '取消已繳款'" size="sm" @update:open="paymentConfirmOpen = $event">
      <p class="text-sm text-text-secondary mb-3">{{ markingAsPaid ? '確定要將此期標記為已繳款？' : '確定要取消此期的已繳款標記？' }}</p>
      <dl v-if="scheduleInstallment && payingPayment" data-testid="payment-confirm-details" class="mb-4 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 rounded-lg bg-bg-raised px-3 py-2 text-sm">
        <dt class="text-text-secondary">信用卡</dt>
        <dd class="text-text-primary">{{ getCardDisplay(scheduleInstallment) }}</dd>
        <dt class="text-text-secondary">項目</dt>
        <dd class="text-text-primary wrap-anywhere">{{ scheduleInstallment.description }}</dd>
        <dt class="text-text-secondary">期數</dt>
        <dd class="text-text-primary">第 {{ payingPayment.period }} 期 / 共 {{ scheduleInstallment.periods }} 期</dd>
        <dt class="text-text-secondary">金額</dt>
        <dd class="text-text-primary font-medium">{{ formatMoney(payingPayment.amount) }}</dd>
        <dt class="text-text-secondary">變更為</dt>
        <dd class="font-medium" :class="markingAsPaid ? 'text-color-income-text' : 'text-text-primary'">{{ markingAsPaid ? '已繳' : '未繳' }}</dd>
      </dl>
      <p class="mb-4 text-xs text-text-tertiary">只變更這一期，不會扣除銀行餘額；未繳應付款會同步更新。</p>
      <div v-if="markingAsPaid" class="mb-6">
        <label for="payment-paid-date" class="block text-sm font-medium text-text-primary mb-1">實際繳款日</label>
        <input
          id="payment-paid-date"
          v-model="paidDate"
          type="date"
          class="w-full px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        />
      </div>
      <div class="flex justify-end gap-3">
        <Button variant="ghost" type="button" @click="paymentConfirmOpen = false">取消</Button>
        <Button type="button" :loading="saving" @click="doMarkPayment">確認</Button>
      </div>
    </Modal>
  </div>
</template>
