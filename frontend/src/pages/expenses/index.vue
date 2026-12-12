<script setup lang="ts">
import { ref, computed, onMounted, watch, onScopeDispose, inject } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ApiError, api } from '../../api'
import type { Category, Transaction, PaymentMethod } from '../../types'
import Card from '../../components/ui/Card.vue'
import Button from '../../components/ui/Button.vue'
import DataTable from '../../components/ui/DataTable.vue'
import Modal from '../../components/ui/Modal.vue'
import ConfirmDialog from '../../components/ui/ConfirmDialog.vue'
import Icon from '../../components/ui/Icon.vue'
import TransactionForm from '../../components/transactions/TransactionForm.vue'
import { usePagination } from '../../composables/usePagination'
import { formatMoney } from '../../utils/format'
import { addCalendarDays, getCurrentMonthRange } from '../../utils/timezone'
import { useTimeZone } from '../../composables/useTimeZone'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import { useSidebar } from '../../composables/useSidebar'
import { recordTransactionUsage } from '../../composables/useTransactionShortcuts'
import { useQuickEntryTarget } from '../../composables/useQuickEntry'
import QueryState from '../../components/ui/QueryState.vue'
import {
  createInitialTransactionForm,
  createTransactionCopy,
  createTransactionFormFromItem,
  type TransactionFormCommand,
  type TransactionFormValues,
  type TransactionSubmitIntent,
  type TransactionType,
} from '../../utils/transactionForm'

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const timeZone = useTimeZone()


const route = useRoute()
const router = useRouter()
const pagination = usePagination(1, 15)

const categories = ref<Category[]>([])
const paymentMethods = ref<PaymentMethod[]>([])
const categoriesLoading = ref(false)
const paymentMethodsLoading = ref(false)
const categoriesError = ref<string | null>(null)
const paymentMethodsError = ref<string | null>(null)

const activeTab = ref<'all' | 'Income' | 'Expense'>((route.query.type as 'all' | 'Income' | 'Expense') || 'all')
const search = ref((route.query.search as string) || '')
const selectedCategory = ref((route.query.categoryId as string) || '')
const startDate = ref((route.query.startDate as string) || getDefaultStartDate())
const endDate = ref((route.query.endDate as string) || getDefaultEndDate())
const debouncedSearch = ref(search.value)
let searchTimer: ReturnType<typeof setTimeout> | null = null
// 在日期範圍成為查詢身份前先驗證起訖日期。
function validateDateRange() {
  const s = startDate.value
  const e = endDate.value
  if (!s || !e) return

  const start = new Date(s)
  const end = new Date(e)

  if (end < start) {
    toast.error('迄日不能小於起日')
    endDate.value = startDate.value
    return
  }

  const diffDays = Math.ceil((end.getTime() - start.getTime()) / 86400000)
  if (diffDays > 365) {
    toast.error('日期區間不可超過 1 年')
    endDate.value = addCalendarDays(startDate.value, 365)
  }
}

const modalOpen = ref(false)
const editingItem = ref<Transaction | null>(null)
const form = ref<TransactionFormValues>(createInitialTransactionForm(timeZone.getToday(), categories.value))
const formKey = ref(0)
const submissionError = ref<string | null>(null)
const draftNotices = ref<string[]>([])
const successNotice = ref<string | null>(null)
const submissionNotice = ref<string | null>(null)
const uncertainSubmission = ref(false)

const confirmOpen = ref(false)
const deletingId = ref<number | null>(null)

const { isMobile, isTablet } = useSidebar()
const filtersOpen = ref(false)
const expandedIds = ref(new Set<number>())

const desktopColumns = [
  { key: 'seq', label: '序號' },
  { key: 'date', label: '日期' },
  { key: 'category', label: '類別' },
  { key: 'type', label: '類型' },
  { key: 'item', label: '項目' },
  { key: 'amount', label: '金額', align: 'right' as const },
  { key: 'paymentMethod', label: '支付方式' },
  { key: 'notes', label: '備註' },
]
// 平板保留辨識交易所需的主要欄位，支付方式與備註改由每列展開，避免九欄擠壓金額與操作。
const tabletColumns = desktopColumns.filter(column => !['seq', 'paymentMethod', 'notes'].includes(column.key))
const columns = computed(() => isTablet.value ? tabletColumns : desktopColumns)

const selectedCategoryName = computed(() =>
  categories.value.find(category => String(category.id) === String(selectedCategory.value))?.name ?? null)
const filterSummary = computed(() => `${startDate.value} ~ ${endDate.value} · ${selectedCategoryName.value ?? '全部類別'}`)

type TransactionMutationInput =
  | Extract<TransactionFormCommand, { kind: 'create' }>
  | Extract<TransactionFormCommand, { kind: 'update' }>

const transactionQuery = useAsyncQuery({
  key: () => [
    'transactions',
    pagination.page.value,
    pagination.pageSize.value,
    activeTab.value,
    selectedCategory.value,
    startDate.value,
    endDate.value,
    debouncedSearch.value,
  ],
  query: ({ signal }) => api.transactions.list({
    page: pagination.page.value,
    pageSize: pagination.pageSize.value,
    categoryId: selectedCategory.value ? Number(selectedCategory.value) : undefined,
    startDate: startDate.value || undefined,
    endDate: endDate.value || undefined,
    search: debouncedSearch.value || undefined,
    type: activeTab.value !== 'all' ? activeTab.value : undefined,
  }, { signal }),
  isEmpty: result => result.items.length === 0,
})

const transactions = computed(() => transactionQuery.data.value?.items ?? [])

/**
 * 手機版只把目前分頁中連續同日的交易分段，保留後端排序；
 * 同日跨頁時下一頁會再出現相同標題，也刻意不做當頁加總以免被誤認為整體總額。
 */
const transactionGroups = computed(() => {
  const groups: { date: string; items: Transaction[] }[] = []
  for (const item of transactions.value) {
    const date = item.date.slice(0, 10)
    const last = groups.at(-1)
    if (last?.date === date) last.items.push(item)
    else groups.push({ date, items: [item] })
  }
  return groups
})
const summary = computed(() => transactionQuery.data.value?.summary ?? null)
const loading = computed(() => transactionQuery.status.value === 'loading' || transactionQuery.status.value === 'refreshing')
const saving = computed(() => transactionMutation.status.value === 'submitting' || deleteMutation.status.value === 'submitting')
const transactionListError = computed(() => transactionQuery.status.value === 'stale'
  ? '資料可能已過期，請重新整理。'
  : transactionQuery.status.value === 'error'
    ? queryErrorMessage(transactionQuery.error.value)
    : null)

const transactionMutation = useAsyncMutation<TransactionMutationInput, unknown>({
  mutate: input => {
    if (input.kind === 'create') return api.transactions.create(input.data)
    return api.transactions.update(input.id, input.data)
  },
  classifyError: error => ({ uncertain: !(error instanceof ApiError && [400, 401, 403, 404, 409, 422].includes(error.status ?? 0)) }),
})

const deleteMutation = useAsyncMutation<number, void>({
  mutate: id => api.transactions.delete(id),
  classifyError: error => ({ uncertain: !(error instanceof ApiError && [400, 401, 403, 404, 409, 422].includes(error.status ?? 0)) }),
})

const referenceDataLoading = computed(() => categoriesLoading.value || paymentMethodsLoading.value)
const referenceDataReady = computed(() => !referenceDataLoading.value && !categoriesError.value && !paymentMethodsError.value)
const referenceDataError = computed(() => categoriesError.value || paymentMethodsError.value ? '分類或支付方式資料載入失敗，請重試。' : null)
const submissionUncertain = computed(() => uncertainSubmission.value)

watch(() => transactionQuery.data.value?.total, total => {
  if (total !== undefined) pagination.total.value = total
})

const stats = computed(() => {
  if (!summary.value) {
    return { total: null, income: null, expense: null, count: null, dailyAvg: null, max: null }
  }
  if (activeTab.value === 'all') {
    return {
      total: summary.value.totalAmount,
      income: summary.value.totalIncome,
      expense: summary.value.totalExpense,
      count: summary.value.count,
      dailyAvg: 0,
      max: 0,
    }
  }
  const total = activeTab.value === 'Income' ? summary.value.totalIncome : summary.value.totalExpense
  return {
    total,
    income: 0,
    expense: 0,
    count: summary.value.count,
    max: summary.value.maxAmount,
    dailyAvg: summary.value.dailyAverage,
  }
})

const formattedCount = computed(() => stats.value.count === null ? '—' : `${stats.value.count} 筆`)

// 摘要卡片內容依收支分頁切換；數值一律來自後端完整查詢 summary，而非目前分頁加總。
const summaryCards = computed(() => {
  const income = 'bg-color-income text-text-on-accent'
  const expense = 'bg-color-expense-action text-color-expense-action-text'
  const info = 'bg-color-info text-text-on-accent'
  const warning = 'bg-color-warning text-text-on-accent'
  if (activeTab.value === 'all') {
    return [
      { label: '總金額', value: formatSummaryValue(stats.value.total), icon: 'receipt', iconClass: info, valueClass: 'text-text-primary' },
      { label: '總收入', value: formatSummaryValue(stats.value.income), icon: 'arrow-up', iconClass: income, valueClass: 'text-color-income-text' },
      { label: '總支出', value: formatSummaryValue(stats.value.expense), icon: 'arrow-down', iconClass: expense, valueClass: 'text-color-expense-text' },
      { label: '筆數', value: formattedCount.value, icon: 'shopping-bag', iconClass: warning, valueClass: 'text-text-primary' },
    ]
  }
  const isIncome = activeTab.value === 'Income'
  return [
    { label: isIncome ? '總收入' : '總支出', value: formatSummaryValue(stats.value.total), icon: 'receipt', iconClass: info, valueClass: 'text-text-primary' },
    { label: isIncome ? '日均收入' : '日均支出', value: formatSummaryValue(stats.value.dailyAvg), icon: 'calendar', iconClass: warning, valueClass: 'text-text-primary' },
    { label: isIncome ? '收入筆數' : '支出筆數', value: formattedCount.value, icon: 'shopping-bag', iconClass: income, valueClass: 'text-text-primary' },
    { label: '單筆最高', value: formatSummaryValue(stats.value.max), icon: 'arrow-up', iconClass: expense, valueClass: 'text-text-primary' },
  ]
})

// 格式化可為空的交易摘要，避免失敗查詢被誤顯示為零。
function formatSummaryValue(value: number | null): string {
  return value === null ? '—' : formatMoney(value)
}

// 將查詢錯誤轉成交易表格可安全顯示的訊息。
function queryErrorMessage(error: unknown): string {
  return error instanceof ApiError ? error.userMessage : '交易資料載入失敗，請重試。'
}

// 取得設定時區中的預設交易起始日期。
function getDefaultStartDate() {
  return getCurrentMonthRange(new Date(), timeZone.timeZoneId.value).start
}

// 取得設定時區中的預設交易結束日期。
function getDefaultEndDate() {
  return getCurrentMonthRange(new Date(), timeZone.timeZoneId.value).end
}

// 載入交易表單使用的分類選項並保留失敗狀態。
async function fetchCategories() {
  categoriesLoading.value = true
  categoriesError.value = null
  try {
    const result = await api.categories.list({ pageSize: 999 })
    categories.value = result.items
  } catch (error) {
    categoriesError.value = error instanceof ApiError ? error.userMessage : '分類資料載入失敗，請重試。'
  } finally {
    categoriesLoading.value = false
  }
}

// 將交易篩選條件同步到路由而不改變查詢擁有者。
function syncQueryString() {
  router.replace({
    query: {
      ...(activeTab.value !== 'all' ? { type: activeTab.value } : {}),
      ...(search.value ? { search: search.value } : {}),
      ...(selectedCategory.value ? { categoryId: selectedCategory.value } : {}),
      ...(startDate.value ? { startDate: startDate.value } : {}),
      ...(endDate.value ? { endDate: endDate.value } : {}),
      ...(pagination.page.value > 1 ? { page: String(pagination.page.value) } : {}),
    },
  })
}

watch([selectedCategory, startDate, endDate, activeTab], () => {
  pagination.reset()
  syncQueryString()
})

watch(() => pagination.page.value, () => {
  syncQueryString()
})

watch(search, value => {
  if (searchTimer) clearTimeout(searchTimer)
  searchTimer = setTimeout(() => {
    debouncedSearch.value = value
    pagination.reset()
    syncQueryString()
  }, 300)
})

onScopeDispose(() => {
  if (searchTimer) clearTimeout(searchTimer)
})

// 重置交易表單並開始一次新的建立操作；快速新增指定類型時不改動目前的收支分頁與列表篩選。
function openCreate(type?: TransactionType) {
  editingItem.value = null
  form.value = createInitialTransactionForm(
    timeZone.getToday(),
    categories.value,
    type ?? (activeTab.value !== 'all' ? activeTab.value : 'Expense'),
  )
  draftNotices.value = []
  submissionError.value = null
  submissionNotice.value = null
  successNotice.value = null
  uncertainSubmission.value = false
  transactionMutation.reset()
  formKey.value += 1
  modalOpen.value = true
}

// 將伺服器交易載入編輯表單並清除殘留的建立狀態。
function openEdit(item: Transaction) {
  editingItem.value = item
  form.value = createTransactionFormFromItem(item)
  draftNotices.value = []
  submissionError.value = null
  submissionNotice.value = null
  successNotice.value = null
  uncertainSubmission.value = false
  transactionMutation.reset()
  formKey.value += 1
  modalOpen.value = true
}

// 以既有一般交易建立新增草稿；editingItem 保持為空，因此只會送出 create 命令。
function openCopy(item: Transaction) {
  editingItem.value = null
  const copy = createTransactionCopy(item, timeZone.getToday(), categories.value, paymentMethods.value)
  form.value = copy.values
  draftNotices.value = copy.notices
  submissionError.value = null
  submissionNotice.value = null
  successNotice.value = null
  uncertainSubmission.value = false
  transactionMutation.reset()
  formKey.value += 1
  modalOpen.value = true
}

/**
 * 執行表單已驗證的交易命令並誠實區分各種結果。
 * 儲存與「儲存並繼續」共用同一把送出鎖；只有確認寫入成功才前進到下一份草稿，
 * 之後的列表重新整理失敗只標示過期並允許重試讀取，不會重送已成功的交易。
 */
async function save(command: TransactionFormCommand, intent: TransactionSubmitIntent = 'close') {
  if (saving.value) return
  const continuing = intent === 'continue' && command.kind === 'create'
  submissionError.value = null
  submissionNotice.value = null
  successNotice.value = null
  uncertainSubmission.value = false
  try {
    await transactionMutation.submit(command)
  } catch (e) {
    if (transactionMutation.uncertain.value) {
      uncertainSubmission.value = true
      submissionNotice.value = '無法確認交易是否已建立；請先重新整理交易列表，避免重複送出。'
    } else {
      submissionError.value = e instanceof ApiError ? e.userMessage : '儲存失敗'
      toast.error(submissionError.value)
    }
    return
  }

  recordTransactionUsage({ categoryId: command.data.categoryId ?? null, paymentMethodId: command.data.paymentMethodId ?? null })
  const savedLabel = command.data.description ?? ''
  if (continuing) {
    // 新草稿沿用剛儲存的收支類型，其餘欄位重新套用預設；以 formKey 重新掛載讓焦點回到金額。
    form.value = createInitialTransactionForm(timeZone.getToday(), categories.value, command.data.type)
    draftNotices.value = []
    transactionMutation.reset()
    formKey.value += 1
    successNotice.value = `已儲存「${savedLabel}」，可繼續新增下一筆。`
  } else {
    if (command.kind === 'update') toast.success('交易已更新')
    else toast.success('交易已建立')
    modalOpen.value = false
  }

  await transactionQuery.refresh()
  if (transactionQuery.status.value !== 'stale') return
  if (continuing) successNotice.value = `已儲存「${savedLabel}」，但交易列表重新整理失敗；可在列表重試讀取。`
  else toast.error('已儲存，但交易列表重新整理失敗')
}

// 開啟指定交易編號的刪除確認。
function confirmDelete(id: number) {
  deletingId.value = id
  confirmOpen.value = true
}

// 確認刪除交易後重新整理目前查詢身份。
async function doDelete() {
  if (deletingId.value !== null) {
    const id = deletingId.value
    try {
      await deleteMutation.submit(id)
      confirmOpen.value = false
      deletingId.value = null
      toast.success('交易已刪除')
      await transactionQuery.refresh()
      if (transactionQuery.status.value === 'stale') {
        toast.error('已刪除，但交易列表重新整理失敗')
      }
    } catch (e) {
      toast.error(e instanceof ApiError ? e.userMessage : '刪除失敗')
    }
  }
}

// 以全域財務格式化規則顯示交易金額。
function formatAmount(amount: number) {
  return formatMoney(amount)
}

// 產生讀屏可辨識的交易名稱，讓同頁多個編輯／刪除按鈕不會只剩相同的圖示名稱。
function transactionLabel(item: Transaction): string {
  return `${item.date.slice(0, 10)} ${item.description || item.category?.name || '交易'}`
}

// 切換平板版單列的次要欄位；狀態只屬於畫面呈現，不影響查詢身份。
function toggleExpanded(id: number) {
  const next = new Set(expandedIds.value)
  if (next.has(id)) next.delete(id)
  else next.add(id)
  expandedIds.value = next
}

// 載入支付方式選項並保留可供表單重試的失敗狀態。
async function fetchPaymentMethods() {
  paymentMethodsLoading.value = true
  paymentMethodsError.value = null
  try {
    const result = await api.paymentMethods.list({ pageSize: 999 })
    paymentMethods.value = result.items
  } catch (error) {
    paymentMethodsError.value = error instanceof ApiError ? error.userMessage : '支付方式資料載入失敗，請重試。'
  } finally {
    paymentMethodsLoading.value = false
  }
}

// 重試普通交易表單所需的分類與支付方式資料查詢。
async function retryReferenceData() {
  await Promise.all([fetchCategories(), fetchPaymentMethods()])
}

// 送出期間拒絕外部關閉事件，避免遺失正在處理的交易狀態。
function handleModalOpenChange(value: boolean) {
  if (!value && saving.value) return
  modalOpen.value = value
}

// 讓使用者在結果不確定時主動重新整理交易列表以檢查伺服器狀態。
async function refreshTransactionList() {
  await transactionQuery.refresh()
}

onMounted(() => {
  void retryReferenceData()
})

useQuickEntryTarget(['Expense', 'Income'], kind => openCreate(kind as TransactionType))
</script>

<template>
  <div class="p-4 lg:p-6">
    <div class="flex items-center justify-between gap-3 mb-4 md:mb-6">
      <div class="min-w-0">
        <h1 class="text-2xl font-bold text-text-primary">交易明細</h1>
        <p class="hidden text-xs text-text-secondary mt-1 md:block">所有交易記錄 · Transactions</p>
      </div>
      <Button class="shrink-0" @click="openCreate()">+ {{ activeTab === 'all' ? '新增' : activeTab === 'Income' ? '新增收入' : '新增支出' }}</Button>
    </div>

    <div class="flex gap-1 mb-4 md:mb-6 bg-bg-raised rounded-lg p-1 w-fit">
      <button
        v-for="tab in ([{ key: 'all', label: '全部' }, { key: 'Income', label: '收入' }, { key: 'Expense', label: '支出' }] as const)"
        :key="tab.key"
        type="button"
        :aria-pressed="activeTab === tab.key"
        class="px-4 py-1.5 text-sm rounded-md transition-colors cursor-pointer"
        :class="activeTab === tab.key ? 'bg-bg-active text-text-primary shadow-sm' : 'text-text-secondary hover:text-text-primary'"
        @click="activeTab = tab.key"
      >
        {{ tab.label }}
      </button>
    </div>

    <!-- 交易明細是手機統計卡的例外：兩欄緊湊顯示完整查詢摘要，讓首筆交易留在首屏。 -->
    <div data-testid="transaction-summary" class="grid grid-cols-2 gap-3 mb-4 md:gap-4 md:mb-6 lg:grid-cols-4">
      <Card v-for="card in summaryCards" :key="card.label" class="max-md:p-3">
        <div class="flex items-center gap-4">
          <div :class="['hidden w-11 h-11 shrink-0 rounded-xl items-center justify-center md:flex', card.iconClass]">
            <Icon :name="card.icon" :size="22" />
          </div>
          <div class="min-w-0">
            <p class="text-xs text-text-secondary">{{ card.label }}</p>
            <p :class="['text-base font-bold tabular-nums wrap-anywhere md:text-xl', card.valueClass]">{{ card.value }}</p>
          </div>
        </div>
      </Card>
    </div>

    <Card class="max-md:p-3">
      <div class="mb-4 flex flex-col gap-3 md:flex-row md:flex-wrap md:items-end">
        <!-- 篩選欄位只渲染一組：手機以收合隱藏（同時對讀屏隱藏），桌面常駐，條件值不因收合而清除。 -->
        <button
          v-if="isMobile"
          type="button"
          aria-controls="transaction-filters"
          :aria-expanded="filtersOpen"
          class="flex min-h-11 w-full items-center gap-2 rounded-lg border border-border-strong px-3 py-2 text-left text-sm text-text-primary cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
          @click="filtersOpen = !filtersOpen"
        >
          <span class="shrink-0 font-medium">篩選條件</span>
          <span class="min-w-0 flex-1 text-xs text-text-secondary wrap-anywhere">{{ filterSummary }}</span>
          <Icon name="ChevronDown" :size="16" :class="['shrink-0 text-text-secondary transition-transform', filtersOpen ? 'rotate-180' : '']" />
        </button>
        <div
          v-show="!isMobile || filtersOpen"
          id="transaction-filters"
          class="grid grid-cols-2 gap-3 md:flex md:flex-wrap md:items-end"
        >
          <div class="flex min-w-0 flex-col gap-1">
            <label for="transaction-start-date" class="text-xs font-medium text-text-secondary">起日</label>
            <input
              id="transaction-start-date"
              v-model="startDate"
              type="date"
              class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
              @change="validateDateRange"
            />
          </div>
          <div class="flex min-w-0 flex-col gap-1">
            <label for="transaction-end-date" class="text-xs font-medium text-text-secondary">迄日</label>
            <input
              id="transaction-end-date"
              v-model="endDate"
              type="date"
              aria-describedby="transaction-date-hint"
              class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
              @change="validateDateRange"
            />
          </div>
          <p id="transaction-date-hint" class="col-span-2 text-xs text-text-tertiary md:self-center md:pb-0.5">最多 1 年</p>
          <div class="col-span-2 flex min-w-0 flex-col gap-1">
            <label for="transaction-category" class="text-xs font-medium text-text-secondary">類別</label>
            <select
              id="transaction-category"
              v-model="selectedCategory"
              class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
            >
              <option value="">全部</option>
              <option v-for="c in categories.filter(c => activeTab === 'all' || c.type === activeTab)" :key="c.id" :value="c.id">{{ c.name }}</option>
            </select>
          </div>
        </div>
        <div class="flex min-w-0 flex-col gap-1 md:min-w-[200px]">
          <label for="transaction-search" class="text-xs font-medium text-text-secondary">搜尋</label>
          <input
            id="transaction-search"
            v-model="search"
            type="search"
            placeholder="搜尋項目或備註..."
            class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card placeholder:text-text-tertiary focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
          />
        </div>
      </div>

      <!-- 手機改用依日期分段的語意清單；狀態沿用 QueryState，與桌面表格共用同一個查詢。 -->
      <section v-if="isMobile" aria-label="交易明細" :aria-busy="loading ? 'true' : undefined">
        <QueryState
          :status="transactionQuery.status.value"
          :error-message="queryErrorMessage(transactionQuery.error.value)"
          empty-message="尚無交易資料"
          :last-success-at="transactionQuery.lastSuccessAt.value"
          :retry="transactionQuery.retry"
        >
          <div v-for="(group, groupIndex) in transactionGroups" :key="`${groupIndex}-${group.date}`">
            <h2 :id="`transaction-day-${groupIndex}`" class="border-b border-border-default bg-bg-raised px-2 py-1.5 text-xs font-medium text-text-secondary">
              {{ group.date }}
            </h2>
            <ul :aria-labelledby="`transaction-day-${groupIndex}`" class="divide-y divide-border-default">
              <li v-for="item in group.items" :key="item.id" class="py-2.5">
                <div class="flex items-start justify-between gap-3">
                  <p class="min-w-0 flex-1 text-sm font-medium text-text-primary wrap-anywhere">{{ item.description || '（未填項目）' }}</p>
                  <p
                    class="max-w-[55%] text-right text-sm font-semibold tabular-nums wrap-anywhere"
                    :class="item.type === 'Income' ? 'text-color-income-text' : 'text-color-expense-text'"
                  >
                    {{ formatAmount(item.amount) }}
                  </p>
                </div>
                <div class="flex items-center justify-between gap-2">
                  <div class="flex min-w-0 flex-wrap items-center gap-1.5">
                    <span
                      class="inline-flex items-center px-2 py-0.5 rounded-md text-xs font-medium"
                      :class="item.type === 'Income' ? 'bg-color-income-bg text-color-income-text' : 'bg-color-expense-bg text-color-expense-text'"
                    >{{ item.type === 'Income' ? '收入' : '支出' }}</span>
                    <span
                      class="inline-flex items-center px-2 py-0.5 rounded-full text-xs font-medium"
                      :style="{
                        backgroundColor: item.category?.color ? `${item.category.color}20` : 'var(--color-color-info-bg)',
                        color: item.category?.color || 'var(--color-color-info-text)',
                      }"
                    >{{ item.category?.name }}</span>
                    <span v-if="item.paymentMethod" class="text-xs text-text-secondary">{{ item.paymentMethod.name }}</span>
                  </div>
                  <div class="-mr-2 flex shrink-0 items-center">
                    <button
                      type="button"
                      :aria-label="`複製 ${transactionLabel(item)}`"
                      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                      @click="openCopy(item)"
                    >
                      <Icon name="Copy" :size="16" />
                    </button>
                    <button
                      type="button"
                      :aria-label="`編輯 ${transactionLabel(item)}`"
                      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                      @click="openEdit(item)"
                    >
                      <Icon name="pencil" :size="16" />
                    </button>
                    <button
                      type="button"
                      :aria-label="`刪除 ${transactionLabel(item)}`"
                      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-color-expense-text cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                      @click="confirmDelete(item.id)"
                    >
                      <Icon name="trash-2" :size="16" />
                    </button>
                  </div>
                </div>
                <p v-if="item.notes" class="text-xs text-text-tertiary wrap-anywhere">{{ item.notes }}</p>
              </li>
            </ul>
          </div>
        </QueryState>
      </section>

      <DataTable v-else caption="交易明細"
        :columns="columns"
        :loading="loading"
        :items="transactions"
        :error="transactionListError"
        :refreshing="transactionQuery.status.value === 'refreshing'"
        :retry="transactionQuery.retry"
      >
        <template #empty>
          <div class="text-center text-text-tertiary py-4">尚無交易資料</div>
        </template>
        <template v-for="(item, idx) in transactions" :key="item.id">
          <tr class="border-b border-border-default hover:bg-bg-raised">
            <td v-if="!isTablet" class="py-3 px-4 text-text-secondary text-sm w-[60px]">{{ (pagination.page.value - 1) * pagination.pageSize.value + idx + 1 }}</td>
            <td class="py-3 px-4 text-text-primary text-sm whitespace-nowrap w-[100px]">{{ item.date.slice(0, 10) }}</td>
            <td class="py-3 px-4 w-[120px]">
              <span
                class="inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-medium"
                :style="{
                  backgroundColor: item.category?.color ? `${item.category.color}20` : 'var(--color-color-info-bg)',
                  color: item.category?.color || 'var(--color-color-info-text)',
                }"
              >
                {{ item.category?.name }}
              </span>
            </td>
            <td class="py-3 px-4 w-[80px]">
              <span
                class="inline-flex items-center px-2 py-0.5 rounded-md text-xs font-medium"
                :class="item.type === 'Income' ? 'bg-color-income-bg text-color-income-text' : 'bg-color-expense-bg text-color-expense-text'"
              >
                {{ item.type === 'Income' ? '收入' : '支出' }}
              </span>
            </td>
            <td class="py-3 px-4 text-text-primary text-sm wrap-anywhere">{{ item.description }}</td>
            <td class="py-3 px-4 text-right w-[130px]">
              <span :class="item.type === 'Income' ? 'text-color-income-text' : 'text-color-expense-text'" class="font-semibold text-sm">
                {{ formatAmount(item.amount) }}
              </span>
            </td>
            <template v-if="!isTablet">
              <td class="py-3 px-4 w-[110px]">
                <span
                  v-if="item.paymentMethod"
                  class="inline-flex items-center px-2 py-0.5 rounded-md text-xs border"
                  :style="{
                    backgroundColor: item.paymentMethod.color ? `${item.paymentMethod.color}20` : 'var(--color-bg-raised)',
                    color: item.paymentMethod.color || 'var(--color-text-tertiary)',
                    borderColor: item.paymentMethod.color || 'var(--color-border-strong)',
                  }"
                >
                  {{ item.paymentMethod.name }}
                </span>
              </td>
              <td class="py-3 px-4 text-text-tertiary text-sm">{{ item.notes }}</td>
            </template>
            <td class="py-1 px-2">
              <div class="flex items-center">
                <button
                  v-if="isTablet"
                  type="button"
                  :aria-label="`${expandedIds.has(item.id) ? '收合' : '展開'} ${transactionLabel(item)} 的支付方式與備註`"
                  :aria-expanded="expandedIds.has(item.id)"
                  :aria-controls="`transaction-detail-${item.id}`"
                  class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                  @click="toggleExpanded(item.id)"
                >
                  <Icon name="ChevronDown" :size="16" :class="['transition-transform', expandedIds.has(item.id) ? 'rotate-180' : '']" />
                </button>
                <button
                  type="button"
                  :aria-label="`複製 ${transactionLabel(item)}`"
                  class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                  @click="openCopy(item)"
                >
                  <Icon name="Copy" :size="16" />
                </button>
                <button
                  type="button"
                  :aria-label="`編輯 ${transactionLabel(item)}`"
                  class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                  @click="openEdit(item)"
                >
                  <Icon name="pencil" :size="16" />
                </button>
                <button
                  type="button"
                  :aria-label="`刪除 ${transactionLabel(item)}`"
                  class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-color-expense-text cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                  @click="confirmDelete(item.id)"
                >
                  <Icon name="trash-2" :size="16" />
                </button>
              </div>
            </td>
          </tr>
          <tr v-if="isTablet && expandedIds.has(item.id)" :id="`transaction-detail-${item.id}`" class="border-b border-border-default bg-bg-raised">
            <td :colspan="columns.length + 1" class="py-2 px-4 text-sm">
              <dl class="flex flex-wrap gap-x-6 gap-y-1">
                <div class="flex gap-2"><dt class="text-text-secondary">支付方式</dt><dd class="text-text-primary">{{ item.paymentMethod?.name ?? '—' }}</dd></div>
                <div class="flex min-w-0 gap-2"><dt class="text-text-secondary">備註</dt><dd class="text-text-primary wrap-anywhere">{{ item.notes || '—' }}</dd></div>
              </dl>
            </td>
          </tr>
        </template>
      </DataTable>

      <div class="flex flex-wrap items-center justify-between gap-2 py-3 md:px-4 border-t border-border-default">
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
      :title="editingItem ? '編輯交易' : '新增交易'"
      description="填寫交易日期、內容與付款方式"
      size="lg"
      mobile-full-screen
      scroll-body
      :close-disabled="saving"
      @update:open="handleModalOpenChange"
    >
      <TransactionForm
        v-if="modalOpen"
        :key="formKey"
        :initial-value="form"
        :categories="categories"
        :payment-methods="paymentMethods"
        :editing="editingItem"
        :submitting="saving"
        :reference-data-ready="referenceDataReady"
        :reference-data-error="referenceDataError"
        :submission-error="submissionError"
        :submission-notice="submissionNotice"
        :submission-uncertain="submissionUncertain"
        :draft-notices="draftNotices"
        :success-notice="successNotice"
        @submit="save"
        @cancel="modalOpen = false"
        @retry-reference-data="retryReferenceData"
        @refresh-transactions="refreshTransactionList"
      />
    </Modal>

    <ConfirmDialog
      :open="confirmOpen"
      title="刪除交易"
      description="確定要刪除此交易記錄嗎？此操作無法復原。"
      variant="danger"
      @update:open="confirmOpen = $event"
      @confirm="doDelete"
    />
  </div>
</template>
