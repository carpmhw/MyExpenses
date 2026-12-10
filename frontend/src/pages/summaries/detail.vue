<script setup lang="ts">
import { computed, watch } from 'vue'
import { useRoute } from 'vue-router'
import { api } from '../../api'
import type { PeriodSummaryDetail, PeriodSummaryNetWorthPoint, StockPerformanceMetric } from '../../types'
import Card from '../../components/ui/Card.vue'
import QueryState from '../../components/ui/QueryState.vue'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useTimeZone } from '../../composables/useTimeZone'
import { useUnreadPeriodSummaries } from '../../composables/useUnreadPeriodSummaries'
import { formatMoney } from '../../utils/format'
import { formatPeriodSummaryTitle, formatPeriodSummaryUnavailableReason } from '../../utils/periodSummary'
import { formatPerformanceUnavailableReason } from '../../utils/stock'
import { formatDateOnly } from '../../utils/timezone'

/** 本頁能正確呈現的報告內容版本。 */
const SUPPORTED_SCHEMA_VERSION = 1

const route = useRoute()
const timeZone = useTimeZone()
const { markReadMutation } = useUnreadPeriodSummaries()
const reportId = computed(() => Number(route.params.id))

const reportQuery = useAsyncQuery<PeriodSummaryDetail>({
  key: () => ({ resource: 'period-summary', id: reportId.value }),
  query: ({ signal }) => api.periodSummaries.get(reportId.value, { signal }),
})

const report = computed(() => reportQuery.data.value)
const content = computed(() =>
  report.value?.schemaVersion === SUPPORTED_SCHEMA_VERSION ? report.value.content : null)
const isYear = computed(() => report.value?.periodType === 'Year')

// 內容成功載入才算「開啟」；失敗由 mutation 狀態呈現，這裡只避免未處理的 rejection。
watch(report, value => {
  if (value && value.readAtUtc === null) markReadMutation.submit(value.id).catch(() => undefined)
})

/** 差額需讓增加一眼可辨，因此正值補上加號。 */
function formatDifference(value: number): string {
  return value > 0 ? `+${formatMoney(value)}` : formatMoney(value)
}

/** 報酬率沿用股票績效報表的兩位小數百分比，null 不可轉成零。 */
function formatReturn(metric: StockPerformanceMetric): string {
  return metric.value === null ? '不可用' : `${(metric.value * 100).toFixed(2)}%`
}

/** 引用快照的日期；與報告同年時省略年份，跨年（例如年初淨值）保留年份避免誤認。 */
function formatSnapshotSource(snapshotDate: string): string {
  const date = formatDateOnly(snapshotDate)
  const sameYear = snapshotDate.startsWith(`${report.value?.year}-`)
  return `淨值依 ${sameYear ? date.slice(5) : date} 快照`
}

const overview = computed(() => {
  const value = content.value
  if (!value) return []
  const difference = value.differenceFromPreviousMonth
  return [
    { label: '收入', amount: value.incomeExpense.income, difference: difference?.income },
    { label: '支出', amount: value.incomeExpense.expense, difference: difference?.expense },
    { label: '結餘', amount: value.incomeExpense.balance, difference: difference?.balance },
  ]
})

const installments = computed(() => {
  const value = content.value?.installments
  if (!value) return []
  const rows = [
    { label: isYear.value ? '全年應繳' : '當月應繳', amount: value.due },
    { label: '已繳', amount: value.paid },
    { label: '未繳', amount: value.unpaid },
  ]
  // 年報沒有下月預計應繳。
  if (value.nextMonthDue !== null) rows.push({ label: '下月預計應繳', amount: value.nextMonthDue })
  return rows
})

const netWorthPoints = computed<Array<{ label: string; point: PeriodSummaryNetWorthPoint }>>(() => {
  const value = content.value?.netWorth
  if (!value) return []
  return [
    { label: isYear.value ? '年初淨值' : '月初淨值', point: value.start },
    { label: isYear.value ? '年底淨值' : '月底淨值', point: value.end },
  ]
})

/** 差額不可用的原因，優先序與後端摘要一致：基準差異、期末、期初。 */
const differenceUnavailableReason = computed(() => {
  const value = content.value?.netWorth
  if (!value || value.difference) return null
  return value.differenceUnavailableReason ?? value.end.unavailableReason ?? value.start.unavailableReason
})

/** 只列出實際有落差的項目，避免出現「相差 NT$ 0」。 */
const monthlyReportDifferences = computed(() => {
  const value = content.value?.annual?.monthlyReportDifference
  if (!value) return []
  return [
    { label: '收入', amount: value.income },
    { label: '支出', amount: value.expense },
  ].filter(item => item.amount !== 0)
})
</script>

<template>
  <div class="min-h-full p-4 lg:p-6">
    <router-link to="/summaries" class="text-sm text-accent-primary hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring">
      ← 返回總結報告
    </router-link>

    <QueryState
      :status="reportQuery.status.value"
      :error-message="reportQuery.error.value instanceof Error ? reportQuery.error.value.message : '總結報告載入失敗，請重試。'"
      :retry="reportQuery.retry"
      :last-success-at="reportQuery.lastSuccessAt.value"
    >
      <template v-if="report">
        <header class="mb-6 mt-3">
          <h1 class="flex flex-wrap items-center gap-2 text-2xl font-bold text-text-primary">
            {{ formatPeriodSummaryTitle(report) }}
            <span v-if="report.isBackfilled" class="rounded-full bg-color-warning-bg px-2 py-0.5 text-xs font-medium text-color-warning-text">補產生</span>
          </h1>
          <p class="mt-1 text-sm text-text-secondary">產生時間 {{ timeZone.formatDateTime(report.generatedAtUtc) }}（系統時區）</p>
          <p v-if="markReadMutation.status.value === 'error'" role="alert" class="mt-2 text-sm text-color-expense-text">
            無法標記為已讀，重新開啟此報告可再試一次。
          </p>
        </header>

        <Card v-if="!content">
          <p role="status" class="text-center text-text-secondary">此報告格式需要較新版本</p>
        </Card>

        <div v-else class="grid grid-cols-1 gap-4 xl:grid-cols-2">
          <Card class="xl:col-span-2">
            <h2 class="text-lg font-semibold text-text-primary">收支總覽</h2>
            <dl class="mt-4 grid grid-cols-1 gap-4 sm:grid-cols-3">
              <div v-for="item in overview" :key="item.label">
                <dt class="text-xs text-text-secondary">{{ item.label }}</dt>
                <dd class="mt-1 text-xl font-semibold tabular-nums text-text-primary">{{ formatMoney(item.amount) }}</dd>
                <dd v-if="item.difference !== undefined" class="mt-1 text-xs tabular-nums text-text-tertiary">較上月 {{ formatDifference(item.difference) }}</dd>
              </div>
            </dl>
            <p v-if="monthlyReportDifferences.length" class="mt-4 rounded-lg bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
              年度總額與 12 份月報加總不一致：
              <span v-for="item in monthlyReportDifferences" :key="item.label" class="mr-2">{{ item.label }}相差 {{ formatDifference(item.amount) }}</span>
              原因為月報產生後的帳目異動。
            </p>
          </Card>

          <Card v-if="content.annual" class="xl:col-span-2" data-testid="summary-annual-months">
            <h2 class="text-lg font-semibold text-text-primary">12 個月拆解</h2>
            <div class="mt-3 overflow-x-auto">
              <table class="w-full whitespace-nowrap text-xs tabular-nums sm:text-sm">
                <caption class="sr-only">逐月收入與支出</caption>
                <thead>
                  <tr class="border-b border-border-default text-text-secondary">
                    <th scope="col" class="py-2 pr-3 text-left font-medium">月份</th>
                    <th scope="col" class="px-3 py-2 text-right font-medium">收入</th>
                    <th scope="col" class="py-2 pl-3 text-right font-medium">支出</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="month in content.annual.months" :key="month.month" class="border-b border-border-default text-text-primary">
                    <th scope="row" class="py-2 pr-3 text-left font-normal">{{ month.month }} 月</th>
                    <td class="px-3 py-2 text-right">{{ formatMoney(month.income) }}</td>
                    <td class="py-2 pl-3 text-right">{{ formatMoney(month.expense) }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
          </Card>

          <Card>
            <h2 class="text-lg font-semibold text-text-primary">支出分類 Top 5</h2>
            <p v-if="content.topCategories.length === 0" class="mt-3 text-sm text-text-tertiary">本期沒有支出</p>
            <ol v-else class="mt-3 divide-y divide-border-default">
              <li v-for="category in content.topCategories" :key="category.categoryId" class="flex flex-wrap items-baseline justify-between gap-x-3 py-2 text-sm">
                <span class="text-text-primary">{{ category.name }} <span class="text-xs text-text-tertiary">{{ category.percentage.toFixed(1) }}%</span></span>
                <span class="text-right tabular-nums text-text-primary">
                  {{ formatMoney(category.amount) }}
                  <span v-if="category.previousMonthAmount !== null" class="block text-xs text-text-tertiary">上月 {{ formatMoney(category.previousMonthAmount) }}</span>
                </span>
              </li>
            </ol>
          </Card>

          <Card>
            <h2 class="text-lg font-semibold text-text-primary">信用卡消費</h2>
            <p class="mt-3 text-xl font-semibold tabular-nums text-text-primary">{{ formatMoney(content.creditCard.total) }}</p>
            <p class="text-xs text-text-tertiary">依購買日計入，不含卡費繳款。</p>
            <p v-if="content.creditCard.cards.length === 0" class="mt-3 text-sm text-text-tertiary">本期沒有刷卡消費</p>
            <ul v-else class="mt-3 divide-y divide-border-default">
              <li v-for="(card, index) in content.creditCard.cards" :key="card.cardId ?? `deleted-${index}`" class="flex flex-wrap justify-between gap-x-3 py-2 text-sm text-text-primary">
                <span>{{ card.cardId === null ? '已刪除的卡片' : `${card.bankName} •••• ${card.lastFourDigits}` }}</span>
                <span class="tabular-nums">{{ formatMoney(card.amount) }}</span>
              </li>
            </ul>
          </Card>

          <Card>
            <h2 class="text-lg font-semibold text-text-primary">分期與帳單</h2>
            <dl class="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div v-for="item in installments" :key="item.label">
                <dt class="text-xs text-text-secondary">{{ item.label }}</dt>
                <dd class="mt-1 font-semibold tabular-nums text-text-primary">{{ formatMoney(item.amount) }}</dd>
              </div>
            </dl>
          </Card>

          <Card>
            <h2 class="text-lg font-semibold text-text-primary">投資</h2>
            <dl class="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div>
                <dt class="text-xs text-text-secondary">已實現損益</dt>
                <dd class="mt-1 font-semibold tabular-nums text-text-primary">{{ formatMoney(content.investment.realizedGainLoss) }}</dd>
              </div>
              <div>
                <dt class="text-xs text-text-secondary">股息</dt>
                <dd class="mt-1 font-semibold tabular-nums text-text-primary">{{ formatMoney(content.investment.dividendIncome) }}</dd>
              </div>
              <div v-if="content.annual" data-testid="summary-twr">
                <dt class="text-xs text-text-secondary">TWR</dt>
                <dd class="mt-1 font-semibold tabular-nums text-text-primary">{{ formatReturn(content.annual.twr) }}</dd>
                <dd v-if="content.annual.twr.value === null" class="mt-1 text-xs text-color-warning-text">{{ formatPerformanceUnavailableReason(content.annual.twr.unavailableReason) }}</dd>
              </div>
              <div v-if="content.annual" data-testid="summary-xirr">
                <dt class="text-xs text-text-secondary">XIRR</dt>
                <dd class="mt-1 font-semibold tabular-nums text-text-primary">{{ formatReturn(content.annual.xirr) }}</dd>
                <dd v-if="content.annual.xirr.value === null" class="mt-1 text-xs text-color-warning-text">{{ formatPerformanceUnavailableReason(content.annual.xirr.unavailableReason) }}</dd>
              </div>
            </dl>
          </Card>

          <Card class="xl:col-span-2" data-testid="summary-net-worth">
            <h2 class="text-lg font-semibold text-text-primary">淨值變化</h2>
            <div class="mt-3 grid grid-cols-1 gap-4 md:grid-cols-3">
              <div v-for="item in netWorthPoints" :key="item.label">
                <h3 class="text-xs text-text-secondary">{{ item.label }}</h3>
                <template v-if="item.point.snapshot">
                  <p class="mt-1 text-xl font-semibold tabular-nums text-text-primary">{{ formatMoney(item.point.snapshot.netWorth) }}</p>
                  <p class="mt-1 text-xs tabular-nums text-text-secondary">銀行 {{ formatMoney(item.point.snapshot.bankBalance) }}</p>
                  <p class="text-xs tabular-nums text-text-secondary">股票 {{ formatMoney(item.point.snapshot.stockValue) }}</p>
                  <p class="mt-1 text-xs text-text-tertiary">{{ formatSnapshotSource(item.point.snapshot.snapshotDate) }}</p>
                  <p class="text-xs text-text-tertiary">基準：{{ item.point.snapshot.netWorthBasis === 'AssetsOnly' ? '僅資產' : '資產減負債' }}</p>
                </template>
                <template v-else>
                  <p class="mt-1 text-xl font-semibold text-text-primary">不可用</p>
                  <p v-if="item.point.unavailableReason" class="mt-1 text-xs text-color-warning-text">{{ formatPeriodSummaryUnavailableReason(item.point.unavailableReason) }}</p>
                </template>
              </div>
              <div>
                <h3 class="text-xs text-text-secondary">差額</h3>
                <template v-if="content.netWorth.difference">
                  <p class="mt-1 text-xl font-semibold tabular-nums text-text-primary">{{ formatDifference(content.netWorth.difference.netWorth) }}</p>
                  <p class="mt-1 text-xs tabular-nums text-text-secondary">銀行 {{ formatDifference(content.netWorth.difference.bankBalance) }}</p>
                  <p class="text-xs tabular-nums text-text-secondary">股票 {{ formatDifference(content.netWorth.difference.stockValue) }}</p>
                </template>
                <template v-else>
                  <p class="mt-1 text-xl font-semibold text-text-primary">不可用</p>
                  <p v-if="differenceUnavailableReason" class="mt-1 text-xs text-color-warning-text">{{ formatPeriodSummaryUnavailableReason(differenceUnavailableReason) }}</p>
                </template>
              </div>
            </div>
          </Card>
        </div>
      </template>
    </QueryState>
  </div>
</template>
