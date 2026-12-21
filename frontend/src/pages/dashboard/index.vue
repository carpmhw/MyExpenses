<script setup lang="ts">
import { ref, computed, nextTick } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, api } from '../../api'
import type { Withdrawal, Transaction, Installment, DashboardSummary, UnpaidPaymentGroupsResponse } from '../../types'
import Icon from '../../components/ui/Icon.vue'
import QueryState from '../../components/ui/QueryState.vue'
import UnreadSummaryCard from '../../components/summaries/UnreadSummaryCard.vue'
import RecurringPendingCard from '../../components/recurring/RecurringPendingCard.vue'
import { formatCurrency, formatMoney } from '../../utils/format'
import { formatDateOnly, getSystemDateParts } from '../../utils/timezone'
import { useTimeZone } from '../../composables/useTimeZone'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { requestQuickEntry } from '../../composables/useQuickEntry'
import { dashboardBlockKeys, useWorkspacePreferences, type DashboardBlock } from '../../composables/useWorkspacePreferences'
import { describeDueDate } from '../../utils/dateRange'

const router = useRouter()
const timeZone = useTimeZone()
const initialSystemDate = getSystemDateParts(new Date(), timeZone.timeZoneId.value)

const year = ref(initialSystemDate.year)
const month = ref(initialSystemDate.month)

// 回傳 Dashboard 選定月份的第一個日曆日。
function getMonthStart(y: number, m: number): string {
  return `${y}-${String(m).padStart(2, '0')}-01`
}
// 回傳 Dashboard 選定月份的最後一個日曆日。
function getMonthEnd(y: number, m: number): string {
  const d = new Date(y, m, 0)
  return `${y}-${String(m).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}
// 計算 Dashboard 前一月份並正確處理跨年邊界。
function prevMonthKey(y: number, m: number): { year: number; month: number } {
  return m === 1 ? { year: y - 1, month: 12 } : { year: y, month: m - 1 }
}

const startDate = computed(() => getMonthStart(year.value, month.value))
const endDate = computed(() => getMonthEnd(year.value, month.value))

// 將 Dashboard 期間往前移動一個月。
function goPrev() {
  const k = prevMonthKey(year.value, month.value)
  year.value = k.year; month.value = k.month
}
// 將 Dashboard 期間往後移動一個月。
function goNext() {
  if (month.value === 12) { year.value++; month.value = 1 }
  else month.value++
}
// 將 Dashboard 期間還原為目前系統月份。
function goCurrent() {
  const current = getSystemDateParts(new Date(), timeZone.timeZoneId.value)
  year.value = current.year
  month.value = current.month
}
const isCurrentMonth = computed(() =>
  year.value === getSystemDateParts(new Date(), timeZone.timeZoneId.value).year
  && month.value === getSystemDateParts(new Date(), timeZone.timeZoneId.value).month
)

const summaryQuery = useAsyncQuery<DashboardSummary>({
  key: () => ['dashboard-summary', year.value, month.value],
  query: ({ signal }) => api.reports.dashboardSummary({ year: year.value, month: month.value }, { signal }),
})
const withdrawalsQuery = useAsyncQuery<{ items: Withdrawal[] }>({
  key: () => ['dashboard-withdrawals', year.value, month.value],
  // 近期提款只指 ATM（含歷史未同步紀錄），先排除網路匯款再由後端取最新五筆，與摘要口徑一致。
  query: ({ signal }) => api.withdrawals.list({ page: 1, startDate: startDate.value, endDate: endDate.value, kind: 'Atm', pageSize: 5 }, { signal }),
})
const expensesQuery = useAsyncQuery<{ items: Transaction[] }>({
  key: () => ['dashboard-expenses', year.value, month.value],
  query: ({ signal }) => api.transactions.list({ page: 1, startDate: startDate.value, endDate: endDate.value, type: 'Expense', pageSize: 50 }, { signal }),
})
const installmentsQuery = useAsyncQuery<{ items: Installment[] }>({
  key: () => ['dashboard-installments', year.value, month.value],
  query: ({ signal }) => api.installments.list({ page: 1, status: 'Active', pageSize: 50 }, { signal }),
})
// 近期應繳由付款時程的完整未繳群組產生，不從近期交易推估；與月份無關，因此不隨月份切換重查。
const unpaidGroupsQuery = useAsyncQuery<UnpaidPaymentGroupsResponse>({
  key: () => ['dashboard-unpaid-groups'],
  query: ({ signal }) => api.installments.unpaidGroups(undefined, { signal }),
  isEmpty: result => result.items.length === 0,
})
// 後端已依最早截止日排序；在完整彙總後只取有截止日的前三組（含逾期），只用於提醒，不加入本期信用卡應繳合計。
const upcomingGroups = computed(() => (unpaidGroupsQuery.data.value?.items ?? [])
  .filter(group => group.earliestDueDate !== null)
  .slice(0, 3))
const onlyUndatedUnpaid = computed(() => upcomingGroups.value.length === 0 && (unpaidGroupsQuery.data.value?.items.length ?? 0) > 0)

const { preferences, update: updatePreferences } = useWorkspacePreferences()
const blockLabels: Record<DashboardBlock, string> = { upcomingBills: '近期應繳', activity: '近期活動', summary: '摘要列' }
const visibleBlocks = computed(() => preferences.dashboardOrder.filter(block => !preferences.hiddenDashboardBlocks.includes(block)))
const customizeOpen = ref(false)

/**
 * 以上移／下移調整區塊順序並保存；只改變呈現順序，統計仍來自完整查詢。
 * 移動後把焦點留在同一區塊的同一個按鈕（若已到邊界則換到另一方向），讓鍵盤可連續調整。
 */
async function moveBlock(block: DashboardBlock, offset: -1 | 1): Promise<void> {
  const order = [...preferences.dashboardOrder]
  const index = order.indexOf(block)
  const target = index + offset
  if (target < 0 || target >= order.length) return
  ;[order[index], order[target]] = [order[target], order[index]]
  updatePreferences({ dashboardOrder: order })
  await nextTick()
  const direction = offset < 0 ? 'up' : 'down'
  const fallback = offset < 0 ? 'down' : 'up'
  const button = document.getElementById(`dashboard-move-${direction}-${block}`) as HTMLButtonElement | null
  const focusTarget = button && !button.disabled ? button : document.getElementById(`dashboard-move-${fallback}-${block}`)
  focusTarget?.focus()
}

/** 顯示或隱藏區塊並保存。 */
function setBlockVisible(block: DashboardBlock, visible: boolean): void {
  const hidden = preferences.hiddenDashboardBlocks.filter(item => item !== block)
  updatePreferences({ hiddenDashboardBlocks: visible ? hidden : [...hidden, block] })
}

/** 還原預設順序並重新顯示全部區塊。 */
function restoreBlocks(): void {
  updatePreferences({ dashboardOrder: [...dashboardBlockKeys], hiddenDashboardBlocks: [] })
}

const dashboardSummary = computed(() => summaryQuery.data.value ?? null)
const withdrawals = computed(() => withdrawalsQuery.data.value?.items ?? [])
const expenses = computed(() => expensesQuery.data.value?.items ?? [])
const activeInstallments = computed(() => installmentsQuery.data.value?.items ?? [])
const loading = computed(() => [
  summaryQuery.status.value,
  withdrawalsQuery.status.value,
  expensesQuery.status.value,
  installmentsQuery.status.value,
].some(status => status === 'loading'))
const hasAnyData = computed(() => Boolean(
  dashboardSummary.value
  || withdrawalsQuery.data.value
  || expensesQuery.data.value
  || installmentsQuery.data.value,
))

// 將 typed query error 轉成不暴露原始 response 的安全行內訊息。
function queryErrorMessage(error: unknown): string {
  return error instanceof ApiError ? error.userMessage : '載入失敗，請重試。'
}

// 依 Dashboard response 的基準幣別格式化 nullable summary 金額。
function formatSummaryAmount(amount: number | null): string {
  return amount === null
    ? '不可用'
    : formatCurrency(amount, dashboardSummary.value?.baseCurrency ?? 'TWD')
}

const totalWithdrawals = computed(() =>
  dashboardSummary.value?.totalWithdrawals ?? null
)
const totalExpenses = computed(() =>
  dashboardSummary.value?.totalExpenses ?? null
)
const disposableBalance = computed(() => dashboardSummary.value?.disposableBalance ?? null)

const prevDisposable = computed(() =>
  dashboardSummary.value?.previousDisposableBalance ?? null
)
const comparisonPct = computed(() => {
  if (prevDisposable.value === null || disposableBalance.value === null || prevDisposable.value === 0) return null
  return ((disposableBalance.value - prevDisposable.value) / Math.abs(prevDisposable.value) * 100)
})

const installmentMonthlyDue = computed(() =>
  dashboardSummary.value?.installmentDueAmount ?? null
)

const recentWithdrawals = computed(() =>
  [...withdrawals.value]
    .sort((a, b) => new Date(b.date).getTime() - new Date(a.date).getTime())
    .slice(0, 5)
)
const recentExpenses = computed(() =>
  [...expenses.value]
    .sort((a, b) => new Date(b.date).getTime() - new Date(a.date).getTime())
    .slice(0, 5)
)
const recentInstallments = computed(() =>
  [...activeInstallments.value]
    .sort((a, b) => {
      const da = a.transaction?.date ?? a.purchaseDate
      const db = b.transaction?.date ?? b.purchaseDate
      return new Date(db).getTime() - new Date(da).getTime()
    })
    .slice(0, 4)
)

// 格式化信用卡交易資料列顯示的已繳期數進度。
function progressLabel(i: Installment): string {
  const paid = i.periods - i.remainingPeriods
  return `${paid}/${i.periods}`
}

// 將一期信用卡交易顯示為一次付清，其餘期數保留一般文字。
function formatPeriodLabel(periods: number): string {
  return periods === 1 ? '1 期（一次付清）' : `${periods} 期`
}

// 將 date-only 值格式化為 Dashboard 月日標籤。
function formatDateMMDD(d: string): string {
  const formatted = formatDateOnly(d)
  return formatted.includes('/') ? formatted.slice(5) : d
}

</script>

<template>
  <div class="p-4 sm:p-6 space-y-6">
    <!-- Header -->
    <div class="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
      <div class="space-y-1">
        <h1 class="text-xl font-bold text-text-primary">財務總覽</h1>
        <p class="text-sm text-text-secondary">追蹤您的提款、支出與信用卡交易，隨時掌握財務狀態。</p>
      </div>
      <div class="flex flex-wrap items-center gap-2">
        <!-- 月份按鈕維持至少 44 × 44 的觸控區，外框改由按鈕本身撐高而非額外內距。 -->
        <div class="flex items-center bg-bg-card border border-border-subtle rounded-lg">
          <button
            type="button"
            aria-label="上一個月"
            class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring text-text-secondary hover:text-text-primary cursor-pointer disabled:opacity-30 disabled:cursor-not-allowed"
            :disabled="loading"
            @click="goPrev"
          >
            <Icon name="ChevronLeft" :size="16" />
          </button>
          <button
            type="button"
            aria-label="回到當月"
            class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring text-xs font-medium text-text-primary px-2 cursor-pointer disabled:opacity-50"
            :disabled="isCurrentMonth"
            @click="goCurrent"
          >
            {{ year }}/{{ String(month).padStart(2, '0') }}
          </button>
          <button
            type="button"
            aria-label="下一個月"
            class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring text-text-secondary hover:text-text-primary cursor-pointer disabled:opacity-30 disabled:cursor-not-allowed"
            :disabled="isCurrentMonth || loading"
            @click="goNext"
          >
            <Icon name="ChevronRight" :size="16" />
          </button>
        </div>
        <button
          type="button"
          class="flex min-h-11 items-center gap-1.5 bg-bg-card border border-border-subtle rounded-lg px-3.5 py-2 text-xs font-medium text-text-primary hover:bg-bg-raised cursor-pointer"
          @click="router.push('/reports')"
        >
          <Icon name="ChartColumn" :size="15" class="text-text-secondary" />
          查看報表
        </button>
        <button
          type="button"
          aria-controls="dashboard-customize"
          :aria-expanded="customizeOpen"
          class="flex min-h-11 items-center gap-1.5 bg-bg-card border border-border-subtle rounded-lg px-3.5 py-2 text-xs font-medium text-text-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
          @click="customizeOpen = !customizeOpen"
        >
          <Icon name="Settings" :size="15" class="text-text-secondary" />
          自訂總覽
        </button>
      </div>
    </div>

    <!-- 自訂區塊：月份、可支配餘額與未讀報告固定顯示；其餘區塊可用按鈕上下移動與顯示開關，全程可用鍵盤操作。 -->
    <section v-if="customizeOpen" id="dashboard-customize" aria-labelledby="dashboard-customize-heading" class="rounded-xl border border-border-default bg-bg-card p-4">
      <h2 id="dashboard-customize-heading" class="text-sm font-semibold text-text-primary">自訂總覽區塊</h2>
      <p class="mt-1 text-xs text-text-secondary">只影響這個瀏覽器的顯示，統計數字不會依可見區塊重新計算。</p>
      <ol class="mt-3 space-y-2">
        <li v-for="(block, index) in preferences.dashboardOrder" :key="block" class="flex flex-wrap items-center gap-2">
          <label class="flex min-h-11 flex-1 cursor-pointer items-center gap-2 text-sm text-text-primary">
            <input
              type="checkbox"
              class="h-4 w-4 accent-accent-primary"
              :checked="!preferences.hiddenDashboardBlocks.includes(block)"
              @change="setBlockVisible(block, ($event.target as HTMLInputElement).checked)"
            />
            顯示{{ blockLabels[block] }}
          </label>
          <button
            :id="`dashboard-move-up-${block}`"
            type="button"
            :aria-label="`上移 ${blockLabels[block]}`"
            :disabled="index === 0"
            class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg text-text-secondary hover:bg-bg-raised disabled:cursor-not-allowed disabled:opacity-40 cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
            @click="moveBlock(block, -1)"
          >
            <Icon name="ArrowUp" :size="16" />
          </button>
          <button
            :id="`dashboard-move-down-${block}`"
            type="button"
            :aria-label="`下移 ${blockLabels[block]}`"
            :disabled="index === preferences.dashboardOrder.length - 1"
            class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg text-text-secondary hover:bg-bg-raised disabled:cursor-not-allowed disabled:opacity-40 cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
            @click="moveBlock(block, 1)"
          >
            <Icon name="ArrowDown" :size="16" />
          </button>
        </li>
      </ol>
      <div class="mt-3 flex justify-end">
        <button type="button" class="min-h-11 rounded-lg px-3 text-sm font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring" @click="restoreBlocks">還原預設</button>
      </div>
    </section>

    <!-- 置於載入狀態之外：未讀報告與固定收支待辦查詢與下方各區塊互不影響。 -->
    <UnreadSummaryCard />
    <RecurringPendingCard />

    <div v-if="loading && !hasAnyData" class="flex items-center justify-center py-32" role="status" aria-live="polite">
      <Icon name="Loader2" :size="32" class="animate-spin text-text-secondary" />
    </div>

    <template v-else>
      <!-- Hero Card -->
      <QueryState
        :status="summaryQuery.status.value"
        :error-message="queryErrorMessage(summaryQuery.error.value)"
        :last-success-at="summaryQuery.lastSuccessAt.value"
        :retry="summaryQuery.retry"
      >
        <div
          class="flex flex-col rounded-2xl overflow-hidden md:flex-row"
          style="background: linear-gradient(135deg, var(--color-bg-hero-start), var(--color-bg-hero-mid) 50%, var(--color-bg-hero-end))"
        >
        <div data-testid="dashboard-hero-summary" class="flex-1 flex flex-col justify-between p-7 gap-3">
          <div class="space-y-3">
            <div class="inline-flex items-center gap-1.5 bg-color-income-hero-bg rounded-full px-3 py-1">
              <span class="w-1.5 h-1.5 rounded-full bg-color-income-hero-dot" />
              <span class="text-xs font-medium text-color-income-hero-text">本月可支配餘額</span>
            </div>
            <p class="text-4xl font-bold text-text-on-dark tracking-tight">
              {{ formatSummaryAmount(disposableBalance) }}
            </p>
            <p v-if="dashboardSummary?.exchangeRateIsStale" class="text-xs text-color-warning-text">
              此摘要使用過期匯率{{ dashboardSummary.exchangeRateUpdatedAt ? `，更新於 ${timeZone.formatDateTime(dashboardSummary.exchangeRateUpdatedAt)}` : '' }}
            </p>
            <div class="flex items-center gap-4">
              <div v-if="comparisonPct !== null" class="flex items-center gap-1.5">
                <Icon
                  :name="comparisonPct >= 0 ? 'TrendingUp' : 'TrendingDown'"
                  :size="15"
                  :class="comparisonPct >= 0 ? 'text-color-income-hero-fg' : 'text-color-expense-hero-fg'"
                />
                <span :class="comparisonPct >= 0 ? 'text-color-income-hero-fg' : 'text-color-expense-hero-fg'" class="text-xs">
                  較上月 {{ comparisonPct >= 0 ? '+' : '' }}{{ comparisonPct.toFixed(1) }}%
                </span>
              </div>
              <span class="w-px h-3 bg-bg-hero-divider" />
              <div class="flex items-center gap-1.5">
                <Icon name="CircleDot" :size="14" class="text-text-on-hero-muted" />
                <span class="text-xs text-text-on-hero-muted">
                  {{ summaryQuery.lastSuccessAt.value ? timeZone.formatDateTime(new Date(summaryQuery.lastSuccessAt.value)) : '尚未成功更新' }}
                </span>
              </div>
            </div>
          </div>
        </div>
        <div data-testid="dashboard-hero-details" class="flex w-full flex-col justify-center gap-2.5 px-7 pb-7 md:w-[280px] md:px-0 md:pb-0 md:pr-6">
          <div class="flex items-center gap-3">
            <div class="w-9 h-9 rounded-lg bg-color-income-hero-icon-bg flex items-center justify-center">
              <Icon name="TrendingDown" :size="18" class="text-color-income-hero-fg" />
            </div>
            <div>
               <p class="text-xs text-text-on-hero-muted">本期提款</p>
               <p class="text-base font-bold text-text-on-dark">{{ formatSummaryAmount(totalWithdrawals) }}</p>
            </div>
          </div>
          <div class="flex items-center gap-3">
            <div class="w-9 h-9 rounded-lg bg-color-expense-hero-icon-bg flex items-center justify-center">
              <Icon name="Receipt" :size="18" class="text-color-expense-hero-fg" />
            </div>
            <div>
              <p class="text-xs text-text-on-hero-muted">本期支出</p>
               <p class="text-base font-bold text-text-on-dark">{{ formatSummaryAmount(totalExpenses) }}</p>
            </div>
          </div>
          <div class="flex items-center gap-3">
            <div class="w-9 h-9 rounded-lg bg-color-credit-hero-icon-bg flex items-center justify-center">
              <Icon name="CreditCard" :size="18" class="text-color-credit-hero-fg" />
            </div>
            <div>
              <p class="text-xs text-text-on-hero-muted">本期信用卡應繳</p>
               <p class="text-base font-bold text-text-on-dark">{{ formatSummaryAmount(installmentMonthlyDue) }}</p>
            </div>
          </div>
        </div>
        </div>
      </QueryState>

      <!-- 可配置區塊依本機偏好排序與隱藏；初始全部顯示。 -->
      <template v-for="block in visibleBlocks" :key="block">
        <!-- 近期應繳：獨立查詢未繳期款群組，失敗時顯示錯誤與重試，不會誤報為沒有欠款。 -->
        <section v-if="block === 'upcomingBills'" data-testid="dashboard-block-upcomingBills" aria-labelledby="dashboard-upcoming-heading" class="rounded-2xl border border-border-subtle bg-bg-card p-5">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <h2 id="dashboard-upcoming-heading" class="text-base font-semibold text-text-primary">近期應繳</h2>
            <router-link to="/installments" class="inline-flex min-h-11 items-center text-xs font-medium text-accent-primary underline-offset-2 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring rounded">前往信用卡交易</router-link>
          </div>
          <p class="text-xs text-text-tertiary">依最早截止日列出前三組未繳應付款（卡片＋截止月份，系統估算）；截止日可能落在其他月份，未計入本期信用卡應繳。</p>
          <div class="mt-3">
            <QueryState
              :status="unpaidGroupsQuery.status.value"
              :error-message="queryErrorMessage(unpaidGroupsQuery.error.value)"
              empty-message="目前沒有未繳應付款"
              :last-success-at="unpaidGroupsQuery.lastSuccessAt.value"
              :retry="unpaidGroupsQuery.retry"
            >
              <p v-if="onlyUndatedUnpaid" class="py-2 text-sm text-text-secondary">
                目前只有未定期限的未繳期款，請
                <router-link to="/installments" class="font-medium text-accent-primary hover:underline">查看明細</router-link>。
              </p>
              <ul v-else class="divide-y divide-border-subtle">
                <li v-for="group in upcomingGroups" :key="`${group.cardId}-${group.dueMonth}`" data-testid="dashboard-upcoming-bill" class="flex flex-wrap items-center gap-x-4 gap-y-1 py-2.5">
                  <span class="min-w-0 flex-1 text-sm text-text-primary">
                    {{ group.cardId === null ? '未指定信用卡' : `${group.cardBankName} (${group.cardLastFourDigits})` }}
                    <span class="text-text-tertiary">· {{ group.dueMonth }}</span>
                  </span>
                  <span class="text-sm tabular-nums text-text-secondary">{{ formatDateOnly(group.earliestDueDate!) }}</span>
                  <span
                    class="text-xs font-medium"
                    :class="{
                      'text-color-expense-text': describeDueDate(group.earliestDueDate!, timeZone.getToday()).tone === 'overdue',
                      'text-color-warning-text': describeDueDate(group.earliestDueDate!, timeZone.getToday()).tone === 'soon',
                      'text-text-secondary': describeDueDate(group.earliestDueDate!, timeZone.getToday()).tone === 'normal',
                    }"
                  >{{ describeDueDate(group.earliestDueDate!, timeZone.getToday()).text }}</span>
                  <span class="text-right text-sm font-semibold tabular-nums text-text-primary">{{ formatMoney(group.amount) }}</span>
                  <router-link
                    :to="group.cardId === null ? '/installments' : { path: '/installments', query: { cardId: String(group.cardId) } }"
                    class="inline-flex min-h-11 items-center text-xs font-medium text-accent-primary hover:underline"
                    :aria-label="`查看 ${group.cardBankName ?? '未指定信用卡'} ${group.dueMonth} 應繳明細`"
                  >明細</router-link>
                </li>
              </ul>
            </QueryState>
          </div>
        </section>
        <!-- 三張活動卡視為整組，維持既有欄寬與列數。 -->
        <div v-else-if="block === 'activity'" data-testid="dashboard-block-activity" class="dashboard-activity-grid grid grid-cols-1 gap-5 xl:grid-cols-[340px_minmax(0,0.8fr)_minmax(0,1.2fr)]">
        <!-- Withdraw Card -->
        <div data-testid="dashboard-activity-card" class="dashboard-activity-card min-w-0 bg-bg-card rounded-2xl border border-border-subtle overflow-hidden flex flex-col">
          <QueryState
            :status="withdrawalsQuery.status.value"
            :error-message="queryErrorMessage(withdrawalsQuery.error.value)"
            :last-success-at="withdrawalsQuery.lastSuccessAt.value"
            :retry="withdrawalsQuery.retry"
          >
          <div data-testid="dashboard-activity-header" class="dashboard-activity-header flex min-h-[104px] items-center gap-4 max-sm:flex-col max-sm:items-stretch max-sm:min-h-[148px] px-5 py-4 bg-gradient-to-br from-color-income-panel-start to-color-income-panel-end xl:max-2xl:gap-1 xl:max-2xl:px-3">
            <div class="dashboard-activity-header-main flex items-center gap-3.5 flex-1 min-w-0">
              <div class="w-11 h-11 rounded-xl bg-color-income flex items-center justify-center shrink-0">
                <Icon name="TrendingDown" :size="22" class="text-text-on-accent" />
              </div>
              <div class="min-w-0">
                <div class="flex items-center gap-2">
                  <p class="text-base font-bold text-color-income-text">提款</p>
                   <span class="bg-bg-card text-color-income-text text-amount-meta font-amount-meta rounded-full px-2 py-0.5">{{ dashboardSummary ? dashboardSummary.withdrawalCount : '—' }} 筆</span>
                </div>
                <p class="text-xs text-color-income-text">Withdrawals</p>
              </div>
            </div>
            <div class="dashboard-activity-header-summary shrink-0 text-right max-sm:self-end">
              <p class="text-amount-meta font-amount-meta text-color-income-text">本期提款合計</p>
              <p data-testid="dashboard-header-amount" class="whitespace-nowrap text-amount-total font-amount-total tabular-nums text-color-income-hero-fg dark:text-text-on-dark" :title="formatSummaryAmount(totalWithdrawals)">{{ formatSummaryAmount(totalWithdrawals) }}</p>
            </div>
          </div>
          <div
            v-for="w in recentWithdrawals"
            :key="w.id"
            class="flex items-center gap-2 px-5 py-3 border-t border-border-subtle cursor-pointer hover:bg-bg-raised transition-colors"
            @click="router.push('/withdrawals')"
          >
            <span class="text-[11px] font-medium text-color-income-text bg-color-income-bg rounded px-2 py-0.5 truncate max-w-24">
              {{ w.bankAccount.bankName }}
            </span>
             <span class="whitespace-nowrap tabular-nums text-sm text-text-secondary flex-1 text-right">
              {{ formatDateMMDD(w.date) }}
            </span>
             <span data-testid="dashboard-withdrawal-amount" class="whitespace-nowrap tabular-nums text-amount-primary font-amount-primary text-text-primary">{{ formatCurrency(w.amount, w.bankAccount.currencyCode ?? 'TWD') }}</span>
          </div>
          <div
            v-if="recentWithdrawals.length === 0"
            class="px-5 py-6 text-center text-xs text-text-tertiary border-t border-border-subtle"
          >
            <p>尚無提款記錄</p>
            <button type="button" class="mt-2 inline-flex min-h-11 items-center rounded-lg px-3 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring" @click.stop="requestQuickEntry(router, 'withdrawal')">新增提款</button>
          </div>
          </QueryState>
        </div>

        <!-- Expense Card -->
        <div data-testid="dashboard-activity-card" class="dashboard-activity-card min-w-0 bg-bg-card rounded-2xl border border-border-subtle overflow-hidden flex flex-col">
          <QueryState
            :status="expensesQuery.status.value"
            :error-message="queryErrorMessage(expensesQuery.error.value)"
            :last-success-at="expensesQuery.lastSuccessAt.value"
            :retry="expensesQuery.retry"
          >
          <div data-testid="dashboard-activity-header" class="dashboard-activity-header flex min-h-[104px] items-center gap-4 max-sm:flex-col max-sm:items-stretch max-sm:min-h-[148px] px-5 py-4 bg-gradient-to-br from-color-expense-panel-start to-color-expense-panel-end xl:max-2xl:gap-1 xl:max-2xl:px-3">
            <div class="dashboard-activity-header-main flex items-center gap-3.5 flex-1 min-w-0">
              <div class="w-11 h-11 rounded-xl bg-color-expense-action flex items-center justify-center shrink-0">
                <Icon name="Receipt" :size="22" class="text-color-expense-action-text" />
              </div>
              <div class="min-w-0">
                <div class="flex items-center gap-2">
                  <p class="text-base font-bold text-color-expense-text">支出</p>
                   <span class="bg-bg-card text-color-expense-text text-amount-meta font-amount-meta rounded-full px-2 py-0.5">{{ dashboardSummary ? dashboardSummary.expenseCount : '—' }} 筆</span>
                </div>
                <p class="text-xs text-color-expense-text">Expenses</p>
              </div>
            </div>
            <div class="dashboard-activity-header-summary shrink-0 text-right max-sm:self-end">
              <p class="text-amount-meta font-amount-meta text-color-expense-text">本期支出合計</p>
              <p data-testid="dashboard-header-amount" class="whitespace-nowrap text-amount-total font-amount-total tabular-nums text-color-expense-text dark:text-text-on-dark" :title="formatSummaryAmount(totalExpenses)">{{ formatSummaryAmount(totalExpenses) }}</p>
            </div>
          </div>
           <div class="flex items-center gap-3 px-5 py-2.5 bg-bg-raised border-t border-border-subtle text-amount-meta text-text-tertiary uppercase tracking-wider">
             <span class="w-10">日期</span>
             <span class="flex-1">類別</span>
             <span class="text-right min-w-max">金額</span>
          </div>
          <div
            v-for="e in recentExpenses"
            :key="e.id"
            class="flex items-center gap-3 px-5 py-3 border-t border-border-subtle cursor-pointer hover:bg-bg-raised transition-colors"
            @click="router.push('/transactions')"
          >
             <span class="whitespace-nowrap tabular-nums text-sm text-text-secondary w-10">{{ formatDateMMDD(e.date) }}</span>
             <div class="flex-1 min-w-0">
               <p class="text-sm text-text-secondary">{{ e.category.name }}</p>
               <p class="text-base font-semibold text-text-primary truncate">{{ e.description || '—' }}</p>
             </div>
              <span data-testid="dashboard-expense-amount" class="shrink-0 min-w-max whitespace-nowrap tabular-nums text-amount-primary font-amount-primary text-color-expense-text text-right">{{ formatMoney(e.amount) }}</span>
          </div>
          <div
            v-if="recentExpenses.length === 0"
            class="px-5 py-6 text-center text-xs text-text-tertiary border-t border-border-subtle"
          >
            <p>尚無支出記錄</p>
            <button type="button" class="mt-2 inline-flex min-h-11 items-center rounded-lg px-3 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring" @click.stop="requestQuickEntry(router, 'Expense')">新增支出</button>
          </div>
          </QueryState>
        </div>

        <!-- Credit card transaction card -->
        <div data-testid="dashboard-activity-card" class="dashboard-activity-card min-w-0 bg-bg-card rounded-2xl border border-border-subtle overflow-hidden flex flex-col">
          <QueryState
            :status="installmentsQuery.status.value"
            :error-message="queryErrorMessage(installmentsQuery.error.value)"
            :last-success-at="installmentsQuery.lastSuccessAt.value"
            :retry="installmentsQuery.retry"
          >
          <div data-testid="dashboard-activity-header" class="dashboard-activity-header flex min-h-[104px] items-center gap-4 max-sm:flex-col max-sm:items-stretch max-sm:min-h-[148px] px-5 py-4 bg-gradient-to-br from-color-credit-panel-start to-color-credit-panel-end xl:max-2xl:gap-1 xl:max-2xl:px-3">
            <div class="dashboard-activity-header-main flex items-center gap-3.5 flex-1 min-w-0">
              <div class="w-11 h-11 rounded-xl bg-color-credit flex items-center justify-center shrink-0">
                <Icon name="CreditCard" :size="22" class="text-text-on-accent" />
              </div>
              <div class="min-w-0">
                <div class="flex items-center gap-2">
                  <p class="whitespace-nowrap text-base font-bold text-color-credit-text">信用卡交易</p>
                  <span class="bg-bg-card text-color-credit-text text-amount-meta font-amount-meta rounded-full px-2 py-0.5">
                    {{ dashboardSummary ? dashboardSummary.activeInstallmentCount : '—' }} 筆
                  </span>
                </div>
                <p class="whitespace-nowrap text-xs text-color-credit-text">Credit Card Transactions</p>
              </div>
            </div>
            <div class="dashboard-activity-header-summary shrink-0 text-right max-sm:self-end">
              <button
                class="min-w-max shrink-0 whitespace-nowrap text-amount-meta font-amount-meta text-color-credit-text hover:text-text-primary underline underline-offset-2 cursor-pointer"
                @click="router.push('/installments')"
              >
                檢視全部
              </button>
              <p class="mt-1 text-amount-meta font-amount-meta text-color-credit-text">本期應繳</p>
              <p data-testid="dashboard-header-amount" class="whitespace-nowrap text-amount-total font-amount-total tabular-nums text-color-credit-text dark:text-text-on-dark" :title="formatSummaryAmount(installmentMonthlyDue)">{{ formatSummaryAmount(installmentMonthlyDue) }}</p>
            </div>
          </div>
          <div data-testid="dashboard-credit-table" class="dashboard-credit-table">
            <div data-testid="dashboard-credit-header" class="dashboard-credit-header dashboard-credit-grid grid items-center py-2.5 bg-bg-raised border-t border-border-subtle text-amount-meta font-amount-meta text-text-tertiary uppercase tracking-wider">
              <span data-credit-header="date">日期</span>
              <span data-credit-header="description" class="min-w-0 whitespace-nowrap">項目 / 摘要</span>
              <span data-credit-header="total" class="text-right">總額</span>
              <span data-credit-header="period" class="text-center whitespace-nowrap">期數</span>
              <span data-credit-header="paid" class="text-center">已繳</span>
              <span data-credit-header="current" class="text-right">本期</span>
            </div>
            <div
              v-for="i in recentInstallments"
              :key="i.id"
              data-testid="dashboard-credit-row"
              class="dashboard-credit-row dashboard-credit-grid grid items-center py-3 border-t border-border-subtle cursor-pointer hover:bg-bg-raised transition-colors"
              @click="router.push('/installments')"
            >
              <span data-credit-cell="date" class="dashboard-credit-cell dashboard-credit-cell-date">
                <span class="dashboard-credit-cell-label">日期</span>
                <span data-credit-role="date" data-credit-value="date" class="dashboard-credit-cell-value whitespace-nowrap tabular-nums text-sm font-normal text-text-secondary">{{ formatDateMMDD(i.purchaseDate) }}</span>
              </span>
              <div data-credit-cell="description" class="dashboard-credit-cell dashboard-credit-cell-description">
                <span class="dashboard-credit-cell-label">項目 / 摘要</span>
                <p data-credit-role="description" class="dashboard-credit-cell-value text-base font-semibold text-text-primary truncate" :title="i.description || '—'">{{ i.description || '—' }}</p>
              </div>
              <span data-credit-cell="total" class="dashboard-credit-cell dashboard-credit-cell-total">
                <span class="dashboard-credit-cell-label">總額</span>
                <span data-credit-role="total" data-credit-value="total" class="dashboard-credit-cell-value whitespace-nowrap tabular-nums text-amount-secondary font-amount-secondary text-text-secondary" :title="formatMoney(i.totalAmount)">{{ formatMoney(i.totalAmount) }}</span>
              </span>
              <span data-credit-cell="period" class="dashboard-credit-cell dashboard-credit-cell-period">
                <span class="dashboard-credit-cell-label">期數</span>
                <span data-credit-role="period" data-credit-value="period" class="dashboard-credit-cell-value whitespace-nowrap text-amount-meta font-amount-meta text-color-credit-text bg-color-credit-bg rounded px-1 py-0.5">{{ formatPeriodLabel(i.periods) }}</span>
              </span>
              <span data-credit-cell="paid" class="dashboard-credit-cell dashboard-credit-cell-paid">
                <span class="dashboard-credit-cell-label">已繳</span>
                <span data-credit-role="paid" data-credit-value="paid" class="dashboard-credit-cell-value text-amount-meta font-amount-meta tabular-nums text-text-primary whitespace-nowrap">{{ progressLabel(i) }}</span>
              </span>
              <span data-credit-cell="current" class="dashboard-credit-cell dashboard-credit-cell-current">
                <span class="dashboard-credit-cell-label">本期</span>
                <span data-credit-role="current" data-credit-value="current" class="dashboard-credit-cell-value whitespace-nowrap text-amount-secondary font-amount-secondary tabular-nums text-color-credit-text" :title="formatMoney(i.perPeriod)">{{ formatMoney(i.perPeriod) }}</span>
              </span>
            </div>
          </div>
          <div
            v-if="recentInstallments.length === 0"
            class="px-5 py-6 text-center text-xs text-text-tertiary border-t border-border-subtle"
          >
            <p>尚無信用卡交易記錄</p>
            <button type="button" class="mt-2 inline-flex min-h-11 items-center rounded-lg px-3 text-xs font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring" @click.stop="requestQuickEntry(router, 'creditCard')">新增信用卡消費</button>
          </div>
          </QueryState>
        </div>
      </div>

        <!-- Complete-period summary footer -->
        <div v-else-if="block === 'summary'" data-testid="dashboard-block-summary" class="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <div class="bg-bg-card rounded-xl border border-border-subtle px-4 py-3">
          <div class="flex items-center gap-2">
            <Icon name="TrendingDown" :size="15" class="text-color-income-text" />
            <p class="text-xs text-text-secondary">提款合計</p>
          </div>
          <p class="mt-1 text-lg font-bold text-color-income-text">{{ formatSummaryAmount(totalWithdrawals) }}</p>
          <p class="text-[11px] text-text-tertiary">{{ dashboardSummary ? dashboardSummary.withdrawalCount : '—' }} 筆</p>
        </div>
        <div class="bg-bg-card rounded-xl border border-border-subtle px-4 py-3">
          <div class="flex items-center gap-2">
            <Icon name="Receipt" :size="15" class="text-color-expense-text" />
            <p class="text-xs text-text-secondary">支出合計</p>
          </div>
          <p class="mt-1 text-lg font-bold text-color-expense-text">{{ formatSummaryAmount(totalExpenses) }}</p>
          <p class="text-[11px] text-text-tertiary">{{ dashboardSummary ? dashboardSummary.expenseCount : '—' }} 筆</p>
        </div>
        <div class="bg-bg-card rounded-xl border border-border-subtle px-4 py-3">
          <div class="flex items-center gap-2">
            <Icon name="Wallet" :size="15" class="text-text-secondary" />
            <p class="text-xs text-text-secondary">剩餘合計</p>
          </div>
          <p class="mt-1 text-lg font-bold" :class="disposableBalance !== null && disposableBalance >= 0 ? 'text-color-income-text' : 'text-color-expense-text'">
            {{ formatSummaryAmount(disposableBalance) }}
          </p>
          <p class="text-[11px] text-text-tertiary">提款減支出</p>
        </div>
        <div class="bg-bg-card rounded-xl border border-border-subtle px-4 py-3">
          <div class="flex items-center gap-2">
            <Icon name="CreditCard" :size="15" class="text-color-credit-text" />
            <p class="text-xs text-text-secondary">信用卡應繳</p>
          </div>
          <p class="mt-1 text-lg font-bold text-color-credit-text">{{ formatSummaryAmount(installmentMonthlyDue) }}</p>
          <p class="text-[11px] text-text-tertiary">{{ dashboardSummary ? dashboardSummary.installmentDuePaymentCount : '—' }} 筆未繳應付款</p>
        </div>
      </div>
      </template>

    </template>
  </div>
</template>
