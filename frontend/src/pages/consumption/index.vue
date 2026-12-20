<script setup lang="ts">
import { computed, inject, onMounted, ref, watch } from 'vue'
import { ApiError, api, isRequestCancelled } from '../../api'
import type { Category, ConsumptionItem, Installment, Transaction } from '../../types'
import Card from '../../components/ui/Card.vue'
import Button from '../../components/ui/Button.vue'
import DataTable from '../../components/ui/DataTable.vue'
import DateRangeFilter from '../../components/ui/DateRangeFilter.vue'
import Icon from '../../components/ui/Icon.vue'
import Modal from '../../components/ui/Modal.vue'
import QueryState from '../../components/ui/QueryState.vue'
import InstallmentCategoryDialog, { type InstallmentCategoryTarget } from '../../components/installments/InstallmentCategoryDialog.vue'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { usePagination } from '../../composables/usePagination'
import { queryFields, useRouteQueryState } from '../../composables/useRouteQueryState'
import { useSidebar } from '../../composables/useSidebar'
import { useTimeZone } from '../../composables/useTimeZone'
import { validateDateRange, type DateRange } from '../../utils/dateRange'
import { formatMoney } from '../../utils/format'
import { formatDateOnly, getCurrentMonthRange } from '../../utils/timezone'

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const timeZone = useTimeZone()
const { isMobile } = useSidebar()
const pagination = usePagination(1, 20)

/** 預設為系統時區的本月；不套用其他頁的預設期間偏好，讓消費總覽固定從本月開始。 */
function defaultRange(): { start: string; end: string } {
  return getCurrentMonthRange(new Date(), timeZone.timeZoneId.value)
}

// 條件與頁碼同步到網址，開啟原始紀錄後返回或重新整理都能回到相同條件與頁碼。
const {
  startDate,
  endDate,
  source,
  categoryId,
  search: debouncedSearch,
  reset: resetQueryState,
} = useRouteQueryState({
  scope: 'consumption',
  page: pagination.page,
  fields: {
    startDate: queryFields.date(() => defaultRange().start),
    endDate: queryFields.date(() => defaultRange().end),
    source: queryFields.oneOf(['all', 'ordinary', 'credit_card'] as const, 'all'),
    categoryId: queryFields.id(),
    search: queryFields.text(),
  },
  sanitize: values => validateDateRange({ start: values.startDate, end: values.endDate }, 1)
    ? { ...values, startDate: defaultRange().start, endDate: defaultRange().end }
    : values,
  isReady: (): boolean => consumptionQuery.status.value === 'success' || consumptionQuery.status.value === 'empty',
})

// 搜尋框即時顯示輸入，查詢只採用防抖後的值；網址帶入新條件時同步回輸入框。
const search = ref(debouncedSearch.value)
let searchTimer: ReturnType<typeof setTimeout> | null = null
watch(debouncedSearch, value => { search.value = value })
watch(search, value => {
  if (searchTimer) clearTimeout(searchTimer)
  if (value === debouncedSearch.value) return
  searchTimer = setTimeout(() => { debouncedSearch.value = value.trim() }, 300)
})

/** 套用日期控制送出的完整區間；起迄一起更新只觸發一次查詢。 */
function applyDateRange(range: DateRange): void {
  startDate.value = range.start
  endDate.value = range.end
}

/** 清除所有條件，回到本月、全部來源與第一頁。 */
function clearFilters(): void {
  if (searchTimer) clearTimeout(searchTimer)
  resetQueryState()
}

const consumptionQuery = useAsyncQuery({
  key: () => ['consumption', startDate.value, endDate.value, source.value, categoryId.value, debouncedSearch.value, pagination.page.value, pagination.pageSize.value],
  query: ({ signal }) => api.consumption.list({
    startDate: startDate.value,
    endDate: endDate.value,
    source: source.value,
    categoryId: categoryId.value || undefined,
    search: debouncedSearch.value || undefined,
    page: pagination.page.value,
    pageSize: pagination.pageSize.value,
  }, { signal }),
  isEmpty: result => result.items.length === 0,
})

const result = computed(() => consumptionQuery.data.value)
const items = computed(() => result.value?.items ?? [])
watch(() => result.value?.total, total => { if (total !== undefined) pagination.total.value = total })

/**
 * 摘要只來自後端完整篩選集合；查詢中或失敗時顯示「—」，不以當頁加總或零代替。
 * 未分類欄位缺少代表舊版 API 尚無此能力，顯示不可用而不是 0 筆。
 */
const summaryCards = computed(() => {
  const summary = result.value?.summary
  const coverage = result.value?.coverage
  const uncategorizedAvailable = coverage?.creditCardCategoriesAvailable === true
    && coverage.uncategorizedCount !== undefined && coverage.uncategorizedAmount !== undefined
  const money = (value: number | undefined) => value === undefined ? '—' : formatMoney(value)
  return [
    { label: '消費總額', value: money(summary?.totalAmount), detail: summary ? `${summary.count} 筆` : '' },
    { label: '一般支出', value: money(summary?.ordinaryAmount), detail: '' },
    { label: '刷卡消費', value: money(summary?.creditCardAmount), detail: '' },
    {
      label: '未分類刷卡',
      value: !coverage ? '—' : uncategorizedAvailable ? money(coverage.uncategorizedAmount) : '暫不可用',
      detail: !coverage
        ? ''
        : !uncategorizedAvailable
          ? '後端未提供刷卡分類'
          : `${coverage.uncategorizedCount} 筆${categoryId.value ? '，不在此分類結果內' : '，已含在總額'}`,
    },
  ]
})

const categories = ref<Category[]>([])
const categoriesLoading = ref(false)
const categoriesError = ref<string | null>(null)
const expenseCategories = computed(() => categories.value.filter(category => category.type === 'Expense'))

/** 載入篩選與補分類使用的類別；失敗時篩選仍可用網址帶入的分類，只停用選單並提供重試。 */
async function fetchCategories(): Promise<void> {
  categoriesLoading.value = true
  categoriesError.value = null
  try {
    categories.value = (await api.categories.list({ pageSize: 999 })).items
  } catch (error) {
    if (!isRequestCancelled(error)) categoriesError.value = error instanceof ApiError ? error.userMessage : '分類選項載入失敗，請重試。'
  } finally {
    categoriesLoading.value = false
  }
}

const filterSummary = computed(() => {
  const sourceLabel = { all: '全部來源', ordinary: '一般支出', credit_card: '刷卡消費' }[source.value]
  const category = expenseCategories.value.find(item => item.id === categoryId.value)?.name ?? (categoryId.value ? `分類 #${categoryId.value}` : '全部分類')
  return `${startDate.value} ~ ${endDate.value} · ${sourceLabel} · ${category}`
})
const filtersOpen = ref(false)

const columns = [
  { key: 'date', label: '認列日' },
  { key: 'source', label: '來源' },
  { key: 'description', label: '項目' },
  { key: 'category', label: '分類' },
  { key: 'amount', label: '金額', align: 'right' as const },
]

/** 同一數字 ID 可能同時存在於兩個來源，畫面鍵值與操作一律帶上來源。 */
function itemKey(item: ConsumptionItem): string {
  return `${item.sourceType}:${item.sourceId}`
}

/** 列表與按鈕可存取名稱使用的項目說明。 */
function itemLabel(item: ConsumptionItem): string {
  return `${formatDateOnly(item.date)} ${item.description || '（未填項目）'}`
}

/** 來源標籤；刷卡另附卡片末四碼，方便與信用卡交易頁對照。 */
function sourceLabel(item: ConsumptionItem): string {
  if (item.sourceType === 'ordinary') return item.paymentMethodName ? `一般 · ${item.paymentMethodName}` : '一般'
  return item.card ? `刷卡 · ${item.card.bankName} (${item.card.lastFourDigits})` : '刷卡'
}

/** 將查詢錯誤轉成安全訊息，不顯示後端原始內容。 */
function queryErrorMessage(error: unknown): string {
  return error instanceof ApiError ? error.userMessage : '消費資料載入失敗，請重試。'
}

// 原始紀錄依來源與 ID 讀取對應 API，避免一般交易與刷卡的相同數字 ID 互相混用。
const detailTarget = ref<{ sourceType: ConsumptionItem['sourceType']; sourceId: number } | null>(null)
const detailQuery = useAsyncQuery<{ kind: 'ordinary'; record: Transaction } | { kind: 'credit_card'; record: Installment } | null>({
  key: () => ['consumption-source', detailTarget.value?.sourceType ?? null, detailTarget.value?.sourceId ?? null],
  query: async ({ signal }) => {
    const target = detailTarget.value
    if (!target) return null
    return target.sourceType === 'ordinary'
      ? { kind: 'ordinary', record: await api.transactions.get(target.sourceId, { signal }) }
      : { kind: 'credit_card', record: await api.installments.get(target.sourceId, { signal }) }
  },
  isEmpty: value => value === null,
})

/** 開啟原始紀錄；關閉時清空目標，因此每次開啟都會重新讀取最新的分類與付款狀態。 */
function openDetail(item: ConsumptionItem): void {
  detailTarget.value = { sourceType: item.sourceType, sourceId: item.sourceId }
}

/** 前往來源頁面的連結；以 push 導覽，返回時由網址還原本頁條件與頁碼。 */
const detailLink = computed(() => {
  const detail = detailQuery.data.value
  if (!detail) return null
  if (detail.kind === 'ordinary') {
    const date = detail.record.date.slice(0, 10)
    return { label: '前往交易明細', to: { path: '/transactions', query: { startDate: date, endDate: date, ...(detail.record.description ? { search: detail.record.description } : {}) } } }
  }
  const date = detail.record.purchaseDate.slice(0, 10)
  return { label: '前往信用卡交易', to: { path: '/installments', query: { startDate: date, endDate: date, ...(detail.record.cardId ? { cardId: String(detail.record.cardId) } : {}) } } }
})

const categoryTarget = ref<InstallmentCategoryTarget | null>(null)
const categoryDialogOpen = ref(false)

/** 只有刷卡可在此補分類；一般支出的分類由交易明細維護。 */
function openCategory(item: ConsumptionItem): void {
  if (item.sourceType !== 'credit_card') return
  categoryTarget.value = { id: item.sourceId, description: item.description, categoryId: item.categoryId }
  categoryDialogOpen.value = true
}

/**
 * 補分類後重新查詢；在分類篩選下該筆可能離開結果，若目前頁已超過末頁則改到最後一個有效頁，
 * 不讓使用者停在空白頁。
 */
async function handleCategorySaved(): Promise<void> {
  toast.success('分類已更新')
  await consumptionQuery.refresh()
  const data = consumptionQuery.data.value
  if (consumptionQuery.status.value === 'stale') {
    toast.error('分類已更新，但消費明細重新整理失敗')
    return
  }
  if (!data) return
  const lastPage = Math.max(1, Math.ceil(data.total / data.pageSize))
  if (pagination.page.value > lastPage) pagination.page.value = lastPage
}

onMounted(() => { void fetchCategories() })
</script>

<template>
  <div class="p-4 lg:p-6">
    <div class="mb-4 md:mb-6">
      <h1 class="text-2xl font-bold text-text-primary">消費明細</h1>
      <p class="text-xs text-text-secondary mt-1">一般支出與刷卡消費合併檢視 · Consumption</p>
    </div>

    <section aria-label="消費摘要" data-testid="consumption-summary" class="grid grid-cols-2 gap-3 mb-4 md:gap-4 md:mb-6 lg:grid-cols-4">
      <Card v-for="card in summaryCards" :key="card.label" class="max-md:p-3">
        <p class="text-xs text-text-secondary">{{ card.label }}</p>
        <p class="text-base font-bold tabular-nums wrap-anywhere text-text-primary md:text-xl">{{ card.value }}</p>
        <p v-if="card.detail" class="text-xs text-text-tertiary">{{ card.detail }}</p>
      </Card>
    </section>

    <p class="mb-4 text-xs text-text-tertiary">
      刷卡依購買日全額認列，不按期數拆分；卡費繳款已排除，不會重複計入。未分類刷卡不依描述推測分類，指定分類時不在結果內。
    </p>

    <Card class="max-md:p-3">
      <div class="mb-4 flex flex-col gap-3 md:flex-row md:flex-wrap md:items-end">
        <button
          v-if="isMobile"
          type="button"
          aria-controls="consumption-filters"
          :aria-expanded="filtersOpen"
          class="flex min-h-11 w-full items-center gap-2 rounded-lg border border-border-strong px-3 py-2 text-left text-sm text-text-primary cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
          @click="filtersOpen = !filtersOpen"
        >
          <span class="shrink-0 font-medium">篩選條件</span>
          <span class="min-w-0 flex-1 text-xs text-text-secondary wrap-anywhere">{{ filterSummary }}</span>
          <Icon name="ChevronDown" :size="16" :class="['shrink-0 text-text-secondary transition-transform', filtersOpen ? 'rotate-180' : '']" />
        </button>
        <div v-show="!isMobile || filtersOpen" id="consumption-filters" class="grid grid-cols-2 gap-3 md:flex md:flex-wrap md:items-end">
          <DateRangeFilter
            class="col-span-2"
            id-prefix="consumption"
            :start="startDate"
            :end="endDate"
            :today="timeZone.getToday()"
            @change="applyDateRange"
          />
          <div class="flex min-w-0 flex-col gap-1">
            <label for="consumption-source" class="text-xs font-medium text-text-secondary">來源</label>
            <select
              id="consumption-source"
              v-model="source"
              class="w-full min-w-0 min-h-11 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
            >
              <option value="all">全部</option>
              <option value="ordinary">一般支出</option>
              <option value="credit_card">刷卡消費</option>
            </select>
          </div>
          <div class="flex min-w-0 flex-col gap-1">
            <label for="consumption-category" class="text-xs font-medium text-text-secondary">分類</label>
            <select
              id="consumption-category"
              v-model="categoryId"
              :disabled="categoriesLoading"
              class="w-full min-w-0 min-h-11 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
            >
              <option value="">全部</option>
              <option v-for="category in expenseCategories" :key="category.id" :value="category.id">{{ category.name }}</option>
              <option v-if="categoryId && !expenseCategories.some(category => category.id === categoryId)" :value="categoryId">分類 #{{ categoryId }}</option>
            </select>
          </div>
          <button
            type="button"
            class="col-span-2 min-h-11 self-end rounded-lg px-3 text-sm font-medium text-accent-primary cursor-pointer hover:bg-bg-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring md:col-span-1"
            @click="clearFilters"
          >清除條件</button>
        </div>
        <div class="flex min-w-0 flex-col gap-1 md:min-w-[200px]">
          <label for="consumption-search" class="text-xs font-medium text-text-secondary">搜尋</label>
          <input
            id="consumption-search"
            v-model="search"
            type="search"
            placeholder="搜尋項目或備註..."
            class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card placeholder:text-text-tertiary focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
          />
        </div>
      </div>
      <div v-if="categoriesError" role="status" class="mb-3 flex items-center gap-2 text-xs text-color-warning-text">
        <span>{{ categoriesError }}</span>
        <Button type="button" variant="ghost" :disabled="categoriesLoading" @click="fetchCategories">重試分類選項</Button>
      </div>
      <ul v-if="result?.warnings.length" class="mb-3 space-y-1 text-xs text-color-warning-text">
        <li v-for="warning in result.warnings" :key="warning">{{ warning }}</li>
      </ul>

      <section v-if="isMobile" aria-label="消費明細" :aria-busy="consumptionQuery.status.value === 'loading' ? 'true' : undefined">
        <QueryState
          :status="consumptionQuery.status.value"
          :error-message="queryErrorMessage(consumptionQuery.error.value)"
          empty-message="此條件沒有消費紀錄"
          :last-success-at="consumptionQuery.lastSuccessAt.value"
          :retry="consumptionQuery.retry"
        >
          <ul class="divide-y divide-border-default">
            <li v-for="item in items" :key="itemKey(item)" class="py-2.5">
              <div class="flex items-start justify-between gap-3">
                <p class="min-w-0 flex-1 text-sm font-medium text-text-primary wrap-anywhere">{{ item.description || '（未填項目）' }}</p>
                <p class="max-w-[55%] text-right text-sm font-semibold tabular-nums wrap-anywhere text-color-expense-text">{{ formatMoney(item.amount) }}</p>
              </div>
              <div class="flex items-center justify-between gap-2">
                <p class="min-w-0 text-xs text-text-secondary wrap-anywhere">
                  {{ formatDateOnly(item.date) }} · {{ sourceLabel(item) }} · <span :class="item.categoryName ? '' : 'text-text-tertiary'">{{ item.categoryName ?? '未分類' }}</span>
                </p>
                <div class="-mr-2 flex shrink-0 items-center">
                  <button
                    v-if="item.sourceType === 'credit_card'"
                    type="button"
                    :aria-label="`設定 ${itemLabel(item)} 的分類`"
                    class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                    @click="openCategory(item)"
                  ><Icon name="hash" :size="16" /></button>
                  <button
                    type="button"
                    :aria-label="`查看 ${itemLabel(item)} 的原始紀錄`"
                    class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                    @click="openDetail(item)"
                  ><Icon name="external-link" :size="16" /></button>
                </div>
              </div>
            </li>
          </ul>
        </QueryState>
      </section>

      <DataTable
        v-else
        caption="消費明細"
        :columns="columns"
        :loading="consumptionQuery.status.value === 'loading'"
        :items="items"
        :error="consumptionQuery.status.value === 'error' || consumptionQuery.status.value === 'stale' ? queryErrorMessage(consumptionQuery.error.value) : null"
        :refreshing="consumptionQuery.status.value === 'refreshing'"
        :retry="consumptionQuery.retry"
      >
        <template #empty>
          <div class="text-center text-text-tertiary py-4">此條件沒有消費紀錄</div>
        </template>
        <tr v-for="item in items" :key="itemKey(item)" class="border-b border-border-default hover:bg-bg-raised">
          <td class="py-3 px-4 text-sm text-text-primary whitespace-nowrap">{{ formatDateOnly(item.date) }}</td>
          <td class="py-3 px-4 text-sm text-text-secondary">{{ sourceLabel(item) }}</td>
          <td class="py-3 px-4 text-sm text-text-primary">{{ item.description || '（未填項目）' }}</td>
          <td class="py-3 px-4 text-sm" :class="item.categoryName ? 'text-text-primary' : 'text-text-tertiary'">{{ item.categoryName ?? '未分類' }}</td>
          <td class="py-3 px-4 text-sm font-bold text-right tabular-nums text-text-primary">{{ formatMoney(item.amount) }}</td>
          <td class="py-3 px-4">
            <div class="flex items-center gap-1">
              <button
                type="button"
                :aria-label="`查看 ${itemLabel(item)} 的原始紀錄`"
                title="原始紀錄"
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer"
                @click="openDetail(item)"
              ><Icon name="external-link" :size="16" /></button>
              <button
                v-if="item.sourceType === 'credit_card'"
                type="button"
                :aria-label="`設定 ${itemLabel(item)} 的分類`"
                title="設定分類"
                class="p-1.5 rounded-lg hover:bg-bg-raised text-text-secondary cursor-pointer"
                @click="openCategory(item)"
              ><Icon name="hash" :size="16" /></button>
            </div>
          </td>
        </tr>
      </DataTable>

      <div class="flex items-center justify-between px-4 py-3 border-t border-border-default">
        <span class="text-sm text-text-secondary">共 {{ result ? result.total : '—' }} 筆</span>
        <div class="flex items-center gap-2">
          <Button variant="ghost" :disabled="!pagination.hasPrev.value" @click="pagination.prev()">上一頁</Button>
          <span class="text-sm text-text-secondary">{{ pagination.page.value }} / {{ pagination.totalPages.value }}</span>
          <Button variant="ghost" :disabled="!pagination.hasNext.value" @click="pagination.next()">下一頁</Button>
        </div>
      </div>
    </Card>

    <Modal :open="detailTarget !== null" title="原始紀錄" @update:open="!$event && (detailTarget = null)">
      <QueryState
        :status="detailQuery.status.value"
        :error-message="queryErrorMessage(detailQuery.error.value)"
        empty-message="找不到原始紀錄"
        :retry="detailQuery.retry"
      >
        <div v-if="detailQuery.data.value" class="space-y-3 text-sm">
          <dl v-if="detailQuery.data.value.kind === 'ordinary'" class="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2">
            <dt class="text-text-secondary">來源</dt><dd class="text-text-primary">一般交易 #{{ detailQuery.data.value.record.id }}</dd>
            <dt class="text-text-secondary">日期</dt><dd class="text-text-primary">{{ formatDateOnly(detailQuery.data.value.record.date) }}</dd>
            <dt class="text-text-secondary">項目</dt><dd class="text-text-primary wrap-anywhere">{{ detailQuery.data.value.record.description || '（未填項目）' }}</dd>
            <dt class="text-text-secondary">金額</dt><dd class="text-text-primary">{{ formatMoney(detailQuery.data.value.record.amount) }}</dd>
            <dt class="text-text-secondary">分類</dt><dd class="text-text-primary">{{ detailQuery.data.value.record.category?.name ?? '—' }}</dd>
            <dt class="text-text-secondary">付款方式</dt><dd class="text-text-primary">{{ detailQuery.data.value.record.paymentMethod?.name ?? '—' }}</dd>
            <template v-if="detailQuery.data.value.record.notes">
              <dt class="text-text-secondary">備註</dt><dd class="text-text-primary wrap-anywhere">{{ detailQuery.data.value.record.notes }}</dd>
            </template>
          </dl>
          <dl v-else class="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2">
            <dt class="text-text-secondary">來源</dt><dd class="text-text-primary">刷卡 #{{ detailQuery.data.value.record.id }}</dd>
            <dt class="text-text-secondary">購買日</dt><dd class="text-text-primary">{{ formatDateOnly(detailQuery.data.value.record.purchaseDate) }}</dd>
            <dt class="text-text-secondary">項目</dt><dd class="text-text-primary wrap-anywhere">{{ detailQuery.data.value.record.description || '（未填項目）' }}</dd>
            <dt class="text-text-secondary">總額</dt><dd class="text-text-primary">{{ formatMoney(detailQuery.data.value.record.totalAmount) }}</dd>
            <dt class="text-text-secondary">信用卡</dt><dd class="text-text-primary">{{ detailQuery.data.value.record.card ? `${detailQuery.data.value.record.card.bankName} (${detailQuery.data.value.record.card.lastFourDigits})` : '—' }}</dd>
            <dt class="text-text-secondary">期數</dt><dd class="text-text-primary">{{ detailQuery.data.value.record.periods }} 期，剩餘 {{ detailQuery.data.value.record.remainingPeriods }} 期</dd>
            <dt class="text-text-secondary">分類</dt><dd class="text-text-primary">{{ detailQuery.data.value.record.categoryName ?? '未分類' }}</dd>
          </dl>
          <div v-if="detailLink" class="flex justify-end">
            <RouterLink
              :to="detailLink.to"
              class="inline-flex min-h-11 items-center px-2 text-sm font-medium text-accent-primary hover:underline"
            >{{ detailLink.label }}</RouterLink>
          </div>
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
  </div>
</template>
