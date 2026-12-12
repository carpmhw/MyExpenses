<script setup lang="ts">
import { ref, computed, inject, watch } from 'vue'
import { useRouter } from 'vue-router'
import { api } from '../../api'
import type { MonthlyTrend, CategoryDistribution, NetWorth, MonthlyForecast, NetWorthTrendPoint } from '../../types'
import Card from '../../components/ui/Card.vue'
import QueryState from '../../components/ui/QueryState.vue'
import ChartFigure from '../../components/ui/ChartFigure.vue'
import { formatCurrency, formatMoney, formatShares } from '../../utils/format'
import { formatStockInstrumentType } from '../../utils/stock'
import { getCurrentYearRange } from '../../utils/timezone'
import { validateDateRange, type DateRange } from '../../utils/dateRange'
import DateRangeFilter from '../../components/ui/DateRangeFilter.vue'
import { queryFields, useRouteQueryState } from '../../composables/useRouteQueryState'
import { resolveDefaultPeriod } from '../../composables/useWorkspacePreferences'
import { getThemeColor } from '../../utils/themeColor'
import { useTimeZone } from '../../composables/useTimeZone'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import StockStructureReport from '../../components/reports/StockStructureReport.vue'
import StockMarketRiskReport from '../../components/reports/StockMarketRiskReport.vue'
import StockPerformanceReport from '../../components/reports/StockPerformanceReport.vue'
import StockPortfolioOverview from '../../components/reports/StockPortfolioOverview.vue'
import { Bar, Line, Doughnut } from 'vue-chartjs'
import {
  Chart as ChartJS,
  CategoryScale, LinearScale, BarElement, PointElement, LineElement,
  ArcElement, Title, Tooltip, Legend, Filler
} from 'chart.js'

ChartJS.register(CategoryScale, LinearScale, BarElement, PointElement, LineElement, ArcElement, Title, Tooltip, Legend, Filler)

const timeZone = useTimeZone()

// Converts an arbitrary query failure into a safe message for report cards.
function queryErrorMessage(error: unknown): string {
  return error instanceof Error ? error.message : '載入資料失敗，請重試。'
}

// 預設起日：使用者設定了預設查詢期間時依偏好計算，否則為今年區間。
function getDefaultStartDate(): string {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentYearRange(new Date(), timeZone.timeZoneId.value)).start
}

// 預設迄日：使用者設定了預設查詢期間時依偏好計算，否則為今年區間。
function getDefaultEndDate(): string {
  return resolveDefaultPeriod(timeZone.getToday(), () => getCurrentYearRange(new Date(), timeZone.timeZoneId.value)).end
}

const reportTabKeys = ['trend', 'category', 'stockOverview', 'stockPerformance', 'stockStructure', 'marketRisk', 'networth', 'forecast'] as const
type ReportTab = typeof reportTabKeys[number]

// 八個報表沿用原鍵，依收支、投資、資產與信用卡分組呈現；股票報表各自擁有期間，不受此頁日期影響。
const reportTabGroups: { label: string; tabs: { key: ReportTab; label: string }[] }[] = [
  { label: '收支', tabs: [{ key: 'trend', label: '收支趨勢' }, { key: 'category', label: '類別分布' }] },
  { label: '投資', tabs: [
    { key: 'stockOverview', label: '股票總覽' },
    { key: 'stockPerformance', label: '投資績效' },
    { key: 'stockStructure', label: '持股結構' },
    { key: 'marketRisk', label: '市場風險' },
  ] },
  { label: '資產', tabs: [{ key: 'networth', label: '資產負債' }] },
  { label: '信用卡', tabs: [{ key: 'forecast', label: '信用卡應繳預測' }] },
]

const router = useRouter()

// 分頁、收支日期與選取類別寫入網址，讓追查明細後返回或直接開啟網址都能還原；無效分頁回到收支趨勢。
const { tab: activeTab, startDate, endDate, categoryId: selectedCategoryId } = useRouteQueryState({
  scope: 'reports',
  fields: {
    tab: queryFields.oneOf(reportTabKeys, 'trend'),
    startDate: queryFields.date(getDefaultStartDate),
    endDate: queryFields.date(getDefaultEndDate),
    categoryId: queryFields.id(),
  },
  sanitize: values => validateDateRange({ start: values.startDate, end: values.endDate }, 1)
    ? { ...values, startDate: getDefaultStartDate(), endDate: getDefaultEndDate() }
    : values,
  isReady: (): boolean => {
    const query = activeTab.value === 'category' ? categoryQuery : activeTab.value === 'trend' ? trendQuery : null
    return query === null || query.status.value === 'success' || query.status.value === 'empty'
  },
})
const chartType = ref<'bar' | 'line'>('bar')

// 套用日期控制送出的完整區間，起迄一起更新只重新查詢一次。
function applyDateRange(range: DateRange) {
  startDate.value = range.start
  endDate.value = range.end
}

const trendQuery = useAsyncQuery<MonthlyTrend[]>({
  key: () => ({ report: 'trend', dateStart: startDate.value, dateEnd: endDate.value }),
  query: ({ signal }) => api.reports.incomeExpenseTrend(
    { dateStart: startDate.value, dateEnd: endDate.value },
    { signal },
  ),
  isEmpty: data => data.length === 0,
  immediate: false,
})

const categoryQuery = useAsyncQuery<CategoryDistribution[]>({
  key: () => ({ report: 'category', dateStart: startDate.value, dateEnd: endDate.value }),
  query: ({ signal }) => api.reports.categoryDistribution(
    { dateStart: startDate.value, dateEnd: endDate.value },
    { signal },
  ),
  isEmpty: data => data.length === 0,
  immediate: false,
})

const netWorthQuery = useAsyncQuery<NetWorth>({
  key: () => ({ report: 'networth' }),
  query: ({ signal }) => api.reports.netWorth({ signal }),
  immediate: false,
})

const netWorthTrendQuery = useAsyncQuery<NetWorthTrendPoint[]>({
  key: () => ({ report: 'networth-trend', months: 6 }),
  query: ({ signal }) => api.reports.netWorthTrend({ months: 6 }, { signal }),
  isEmpty: data => data.length === 0,
  immediate: false,
})

const forecastQuery = useAsyncQuery<MonthlyForecast[]>({
  key: () => ({ report: 'forecast', months: 6 }),
  query: ({ signal }) => api.reports.installmentForecast({ months: 6 }, { signal }),
  isEmpty: data => data.length === 0 || data.every(item => item.totalAmount === 0),
  immediate: false,
})

const trendData = computed(() => trendQuery.data.value ?? [])
const categoryData = computed(() => categoryQuery.data.value ?? [])
const netWorthData = computed(() => netWorthQuery.data.value ?? null)
const netWorthTrend = computed(() => netWorthTrendQuery.data.value ?? [])
const forecastData = computed(() => forecastQuery.data.value ?? [])
// 選取只以類別識別保存；目前期間資料中不存在的類別不視為選取，因此不會出現錯誤的追查連結。
const selectedCategory = computed(() => categoryData.value.find(item => item.categoryId === selectedCategoryId.value) ?? null)

// 以報表回傳的基準幣別格式化資產負債金額。
function formatNetWorthAmount(amount: number | null | undefined): string {
  return formatCurrency(amount, netWorthData.value?.baseCurrency ?? 'TWD')
}


const darkMode = inject<{ isDark: { value: boolean } }>('darkMode')!

const chartColors = computed(() => {
  const theme = darkMode.isDark.value ? 'dark' : 'light'
  return {
    text: getThemeColor('--color-text-secondary', theme === 'dark' ? '#B8C0CC' : '#4C566A'),
    primary: getThemeColor('--color-text-primary', theme === 'dark' ? '#ECEFF4' : '#2E3440'),
    grid: getThemeColor('--color-chart-grid', theme === 'dark' ? '#4B5563' : '#D2DAE4'),
    axis: getThemeColor('--color-chart-axis', theme === 'dark' ? '#8794A8' : '#758399'),
    surface: getThemeColor('--color-bg-card', theme === 'dark' ? '#3B4252' : '#F8FAFC'),
    income: getThemeColor('--color-color-income-chart', theme === 'dark' ? '#A3BE8C' : '#6F8F5E'),
    incomeChartBg: getThemeColor('--color-color-income-chart-bg', theme === 'dark' ? 'rgb(163 190 140 / 14%)' : 'rgb(111 143 94 / 12%)'),
    expense: getThemeColor('--color-color-expense', theme === 'dark' ? '#BF616A' : '#AA4F5A'),
    expenseChart: getThemeColor('--color-color-expense-chart', theme === 'dark' ? '#E6A5AB' : '#AA4F5A'),
    credit: getThemeColor('--color-color-credit', theme === 'dark' ? '#B48EAD' : '#8D6A88'),
    creditChart: getThemeColor('--color-color-credit-chart', theme === 'dark' ? '#B48EAD' : '#8D6A88'),
    info: getThemeColor('--color-color-info', theme === 'dark' ? '#81A1C1' : '#4F759D'),
  }
})

// Starts only the queries required by the visible report tab.
function loadActiveTab() {
  if (activeTab.value === 'trend') void trendQuery.refresh()
  if (activeTab.value === 'category') void categoryQuery.refresh()
  if (activeTab.value === 'networth') {
    void netWorthQuery.refresh()
    void netWorthTrendQuery.refresh()
  }
  if (activeTab.value === 'forecast') void forecastQuery.refresh()
}

// 接收總覽元件的導覽意圖並切換到對應詳細報表分頁。
function handleOverviewNavigate(target: 'stockPerformance' | 'stockStructure' | 'marketRisk'): void {
  activeTab.value = target
}

watch([startDate, endDate], () => {
  if (activeTab.value === 'trend') void trendQuery.refresh()
  if (activeTab.value === 'category') void categoryQuery.refresh()
})

watch(activeTab, loadActiveTab, { immediate: true })

const trendChartData = computed(() => ({
  labels: trendData.value.map(d => d.month),
  datasets: [
    {
      label: '收入',
      backgroundColor: chartColors.value.income,
      borderColor: chartColors.value.income,
      borderWidth: 2,
      data: trendData.value.map(d => d.income),
      borderRadius: 4,
    },
    {
      label: '支出',
      backgroundColor: chartColors.value.expenseChart,
      borderColor: chartColors.value.expenseChart,
      borderWidth: 2,
      data: trendData.value.map(d => d.expense),
      borderRadius: 4,
    },
  ],
}))

const trendChartOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  plugins: {
    legend: { labels: { color: chartColors.value.text } },
    tooltip: {
      backgroundColor: chartColors.value.surface,
      titleColor: chartColors.value.primary,
      bodyColor: chartColors.value.primary,
      borderColor: chartColors.value.grid,
      borderWidth: 1,
      callbacks: {
        label: (ctx: { dataset: { label?: string }; parsed: { y?: number | null } }) =>
          `${ctx.dataset.label ?? ''}: ${formatMoney(ctx.parsed.y ?? 0)}`,
      },
    },
  },
  scales: {
    x: {
      ticks: { color: chartColors.value.text },
      grid: { color: 'transparent' },
      border: { color: chartColors.value.axis },
    },
    y: {
      ticks: { color: chartColors.value.text, callback: (v: string | number) => formatMoney(Number(v)) },
      grid: { color: chartColors.value.grid },
      border: { color: chartColors.value.axis },
    },
  },
}))

const categoryChartData = computed(() => ({
  labels: categoryData.value.map(d => d.categoryName),
  datasets: [{
    data: categoryData.value.map(d => d.total),
    backgroundColor: categoryData.value.map(d => d.color || chartColors.value.info),
    borderWidth: 1,
    borderColor: chartColors.value.surface,
  }],
}))

const categoryChartOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  // 點擊扇形與清單按鈕共用同一個選取；鍵盤使用者改由清單操作。
  onClick: (_event: unknown, elements: { index: number }[]) => {
    const item = elements[0] ? categoryData.value[elements[0].index] : undefined
    if (item) selectCategory(item)
  },
  plugins: {
    legend: {
      position: 'bottom' as const,
      labels: { color: chartColors.value.text, padding: 12 },
    },
    tooltip: {
      backgroundColor: chartColors.value.surface,
      titleColor: chartColors.value.primary,
      bodyColor: chartColors.value.primary,
      borderColor: chartColors.value.grid,
      borderWidth: 1,
      callbacks: {
        label: (ctx: { label: string; parsed: number }) => {
          const item = categoryData.value.find(d => d.categoryName === ctx.label)
          return `${ctx.label}: ${formatMoney(ctx.parsed)} (${item?.percentage.toFixed(1)}%)`
        },
      },
    },
  },
}))

const forecastChartData = computed(() => ({
  labels: forecastData.value.map(d => d.month),
  datasets: [{
    label: '預計應繳',
    backgroundColor: chartColors.value.creditChart,
    borderColor: chartColors.value.creditChart,
    borderWidth: 2,
    data: forecastData.value.map(d => d.totalAmount),
    borderRadius: 4,
  }],
}))

const forecastChartOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  plugins: {
    legend: { labels: { color: chartColors.value.text } },
    tooltip: {
      backgroundColor: chartColors.value.surface,
      titleColor: chartColors.value.primary,
      bodyColor: chartColors.value.primary,
      borderColor: chartColors.value.grid,
      borderWidth: 1,
      callbacks: {
        label: (ctx: { parsed: { y?: number | null } }) => `預計應繳: ${formatMoney(ctx.parsed.y ?? 0)}`,
      },
    },
  },
  scales: {
    x: {
      ticks: { color: chartColors.value.text },
      grid: { color: 'transparent' },
      border: { color: chartColors.value.axis },
    },
    y: {
      ticks: { color: chartColors.value.text, callback: (v: string | number) => formatMoney(Number(v)) },
      grid: { color: chartColors.value.grid },
      border: { color: chartColors.value.axis },
    },
  },
}))

const netWorthTrendData = computed(() => {
  return {
    labels: netWorthTrend.value.map(point => point.month),
    datasets: [{
      label: '淨值',
      data: netWorthTrend.value.map(point => point.netWorth),
      borderColor: chartColors.value.income,
      backgroundColor: chartColors.value.incomeChartBg,
      fill: true,
      tension: 0.4,
      pointRadius: 4,
    }],
  }
})

const netWorthTrendOptions = computed(() => ({
  responsive: true,
  maintainAspectRatio: false,
  plugins: {
    legend: { labels: { color: chartColors.value.text } },
    tooltip: {
      backgroundColor: chartColors.value.surface,
      titleColor: chartColors.value.primary,
      bodyColor: chartColors.value.primary,
      borderColor: chartColors.value.grid,
      borderWidth: 1,
    },
  },
  scales: {
    x: {
      ticks: { color: chartColors.value.text },
      grid: { color: 'transparent' },
      border: { color: chartColors.value.axis },
    },
    y: {
      ticks: { color: chartColors.value.text, callback: (v: string | number) => formatMoney(Number(v)) },
      grid: { color: chartColors.value.grid },
      border: { color: chartColors.value.axis },
    },
  },
}))

// 切換選取類別；圖表點擊與清單按鈕共用，選取寫入網址但不影響類別查詢本身。
function selectCategory(item: CategoryDistribution) {
  selectedCategoryId.value = selectedCategoryId.value === item.categoryId ? '' : item.categoryId
}

// 追查明細：以新的瀏覽紀錄進入一般交易第一頁，只帶支出、類別與本報表起迄日，不混入其他舊條件。
function openRelatedTransactions() {
  if (!selectedCategory.value) return
  void router.push({
    path: '/transactions',
    query: { type: 'Expense', categoryId: String(selectedCategory.value.categoryId), startDate: startDate.value, endDate: endDate.value },
  })
}
</script>

<template>
  <div class="space-y-6 p-4 sm:p-6">
    <div class="flex flex-wrap items-end justify-between gap-3">
      <div class="min-w-0">
        <h1 class="text-xl font-bold text-text-primary">報表分析</h1>
        <p class="text-sm text-text-secondary mt-0.5">財務數據視覺化 · Reports</p>
      </div>
      <!-- 收支趨勢與類別分布共用的日期區間；窄版換行而非把整列推出畫面。 -->
      <DateRangeFilter
        v-if="activeTab === 'trend' || activeTab === 'category'"
        class="w-full sm:w-auto"
        id-prefix="report"
        :start="startDate"
        :end="endDate"
        :today="timeZone.getToday()"
        @change="applyDateRange"
      />
    </div>

    <!-- 八個報表依收支、投資、資產、信用卡分組；群組名稱只作視覺分隔，分頁本身維持單一 tablist 的鍵盤行為。 -->
    <div data-testid="report-tabs" role="tablist" aria-label="報表類型" class="flex max-w-full items-end gap-1 overflow-x-auto whitespace-nowrap border-b border-border-default">
      <template v-for="(group, groupIndex) in reportTabGroups" :key="group.label">
        <span
          aria-hidden="true"
          :class="['shrink-0 self-center px-2 text-xs font-medium text-text-tertiary', groupIndex > 0 ? 'ml-2 border-l border-border-default pl-3' : '']"
        >{{ group.label }}</span>
        <button
          v-for="tab in group.tabs"
          :key="tab.key"
          :id="`report-tab-${tab.key}`"
          :data-testid="`report-tab-${tab.key}`"
          type="button"
          role="tab"
          :aria-selected="activeTab === tab.key"
          :aria-controls="`report-panel-${tab.key}`"
          class="shrink-0 px-4 py-2.5 text-sm font-medium transition-colors border-b-2 -mb-px cursor-pointer"
          :class="activeTab === tab.key
            ? 'border-accent-primary text-accent-primary'
            : 'border-transparent text-text-secondary hover:text-text-primary'"
          @click="activeTab = tab.key"
        >
          {{ tab.label }}
        </button>
      </template>
    </div>

    <!-- 收支趨勢 -->
    <div v-if="activeTab === 'trend'" id="report-panel-trend" role="tabpanel" aria-labelledby="report-tab-trend">
      <Card>
        <QueryState
          :status="trendQuery.status.value"
          :error-message="queryErrorMessage(trendQuery.error.value)"
          :empty-message="'暫無收支數據'"
          :last-success-at="trendQuery.lastSuccessAt.value"
          :retry="trendQuery.retry"
        >
          <div class="flex items-center justify-between mb-4">
            <h2 class="text-base font-semibold text-text-primary">每月收支趨勢</h2>
            <div class="flex gap-1 bg-bg-raised rounded-lg p-0.5">
              <button
                type="button"
                class="px-3 py-1 text-xs rounded-md transition-colors cursor-pointer"
                :class="chartType === 'bar' ? 'bg-bg-active text-text-primary shadow-sm' : 'text-text-secondary hover:text-text-primary'"
                :aria-pressed="chartType === 'bar'"
                @click="chartType = 'bar'"
              >長條圖</button>
              <button
                type="button"
                class="px-3 py-1 text-xs rounded-md transition-colors cursor-pointer"
                :class="chartType === 'line' ? 'bg-bg-active text-text-primary shadow-sm' : 'text-text-secondary hover:text-text-primary'"
                :aria-pressed="chartType === 'line'"
                @click="chartType = 'line'"
              >折線圖</button>
            </div>
          </div>
          <ChartFigure v-slot="{ chartA11y }" label="每月收支趨勢" :data="trendChartData">
            <div class="h-[360px]">
              <Bar v-if="chartType === 'bar'" v-bind="chartA11y" :data="trendChartData" :options="trendChartOptions" />
              <Line v-else v-bind="chartA11y" :data="trendChartData" :options="trendChartOptions" />
            </div>
          </ChartFigure>
        </QueryState>
      </Card>
    </div>

    <!-- 類別分布 -->
    <div v-else-if="activeTab === 'category'" id="report-panel-category" role="tabpanel" aria-labelledby="report-tab-category">
      <Card>
        <QueryState
          :status="categoryQuery.status.value"
          :error-message="queryErrorMessage(categoryQuery.error.value)"
          :empty-message="'暫無支出數據'"
          :last-success-at="categoryQuery.lastSuccessAt.value"
          :retry="categoryQuery.retry"
        >
          <h2 class="text-base font-semibold text-text-primary mb-4">支出類別分布</h2>
          <!-- 容器放不下「圖表 + 清單最小寬度」時自然換行為上下排列，不以裁切隱藏溢位。 -->
          <div class="flex flex-wrap gap-x-8 gap-y-4">
            <ChartFigure v-slot="{ chartA11y }" class="min-w-0 w-full max-w-[400px] grow basis-[400px]" label="支出類別分布" category-label="類別" :data="categoryChartData">
              <div class="h-[280px] sm:h-[360px]">
                <Doughnut v-bind="chartA11y" :data="categoryChartData" :options="categoryChartOptions" />
              </div>
            </ChartFigure>
            <div class="min-w-0 grow-[999] basis-64 space-y-1.5 sm:max-h-[360px] sm:overflow-y-auto">
              <button
                v-for="item in categoryData"
                :key="item.categoryId"
                type="button"
                :aria-pressed="selectedCategory?.categoryId === item.categoryId"
                class="w-full flex items-center gap-3 px-3 py-2 rounded-lg hover:bg-bg-raised transition-colors text-left cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
                :class="selectedCategory?.categoryId === item.categoryId ? 'bg-bg-raised' : ''"
                @click="selectCategory(item)"
              >
                <span
                  class="w-3 h-3 rounded-full flex-shrink-0"
                  :style="{ backgroundColor: item.color || chartColors.info }"
                />
                <div class="flex-1 min-w-0">
                  <div class="text-sm font-medium text-text-primary wrap-anywhere">{{ item.categoryName }}</div>
                  <div class="text-xs text-text-secondary">{{ item.percentage.toFixed(1) }}%</div>
                </div>
                <div class="max-w-[55%] text-right text-sm font-medium tabular-nums text-text-primary wrap-anywhere">{{ formatMoney(item.total) }}</div>
              </button>
            </div>
          </div>
          <div v-if="selectedCategory" class="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-border-default pt-4">
            <div>
              <p class="text-sm font-medium text-text-primary mb-1">選取類別：{{ selectedCategory.categoryName }}</p>
              <p class="text-xs text-text-secondary">點擊其他類別切換，或再次點擊取消選取</p>
            </div>
            <button
              type="button"
              class="inline-flex min-h-11 items-center rounded-lg bg-accent-primary px-4 text-sm font-medium text-text-on-accent hover:bg-accent-primary-hover cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
              @click="openRelatedTransactions"
            >查看相關交易</button>
          </div>
        </QueryState>
      </Card>
    </div>

    <!-- 持股結構 -->
    <div v-else-if="activeTab === 'stockOverview'" id="report-panel-stockOverview" role="tabpanel" aria-labelledby="report-tab-stockOverview">
      <StockPortfolioOverview @navigate="handleOverviewNavigate" />
    </div>

    <!-- 投資績效 -->
    <div v-else-if="activeTab === 'stockPerformance'" id="report-panel-stockPerformance" role="tabpanel" aria-labelledby="report-tab-stockPerformance">
      <StockPerformanceReport />
    </div>

    <!-- 持股結構 -->
    <div v-else-if="activeTab === 'stockStructure'" id="report-panel-stockStructure" role="tabpanel" aria-labelledby="report-tab-stockStructure">
      <StockStructureReport />
    </div>

    <!-- 市場風險 -->
    <div v-else-if="activeTab === 'marketRisk'" id="report-panel-marketRisk" role="tabpanel" aria-labelledby="report-tab-marketRisk">
      <StockMarketRiskReport />
    </div>

    <!-- 資產負債 -->
    <div v-else-if="activeTab === 'networth'" id="report-panel-networth" role="tabpanel" aria-labelledby="report-tab-networth">
      <QueryState
        :status="netWorthQuery.status.value"
        :error-message="queryErrorMessage(netWorthQuery.error.value)"
        :retry="netWorthQuery.retry"
      >
        <div class="grid grid-cols-1 gap-4 mb-6 sm:grid-cols-2 lg:grid-cols-4">
          <Card>
            <p class="text-xs text-text-secondary mb-1">總資產</p>
            <p class="text-xl font-bold text-color-income-text">{{ formatNetWorthAmount(netWorthData?.totalAssets) }}</p>
          </Card>
          <Card>
            <p class="text-xs text-text-secondary mb-1">總負債</p>
            <p class="text-xl font-bold text-color-expense-text">{{ formatNetWorthAmount(netWorthData?.totalLiabilities) }}</p>
          </Card>
          <Card>
            <p class="text-xs text-text-secondary mb-1">淨值</p>
            <p class="text-xl font-bold" :class="(netWorthData?.netWorth ?? 0) >= 0 ? 'text-color-income-text' : 'text-color-expense-text'">
              {{ formatNetWorthAmount(netWorthData?.netWorth) }}
            </p>
          </Card>
          <Card>
            <p class="text-xs text-text-secondary mb-1">銀行總額 · {{ netWorthData?.baseCurrency ?? 'TWD' }}</p>
            <p class="text-xl font-bold text-text-primary">{{ formatNetWorthAmount(netWorthData?.totalBankBalance) }}</p>
            <p v-if="netWorthData?.exchangeRateIsStale" class="mt-1 text-xs text-color-warning-text">使用過期匯率</p>
            <p v-else-if="netWorthData?.exchangeRateUpdatedAt" class="mt-1 text-xs text-text-tertiary">
              匯率已更新
            </p>
          </Card>
        </div>
        <div class="grid grid-cols-1 gap-6 xl:grid-cols-2">
          <Card>
            <h3 class="text-sm font-semibold text-text-primary mb-3">銀行帳戶</h3>
            <table v-if="netWorthData?.bankAccounts.length" class="w-full text-sm">
            <thead>
              <tr class="border-b border-border-default">
                <th class="text-left py-2 text-text-secondary font-medium">銀行</th>
                <th class="text-left py-2 text-text-secondary font-medium">帳號</th>
                <th class="text-right py-2 text-text-secondary font-medium">原幣餘額</th>
                <th class="text-right py-2 text-text-secondary font-medium">折合 TWD</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="acc in netWorthData.bankAccounts" :key="acc.accountNumber" class="border-b border-border-default">
                <td class="py-2 text-text-primary">{{ acc.bankName }}</td>
                <td class="py-2 text-text-secondary">{{ acc.accountNumber }}</td>
                <td class="py-2 text-right text-text-primary font-medium whitespace-nowrap">{{ formatCurrency(acc.balance, acc.currencyCode) }}</td>
                <td class="py-2 text-right text-text-secondary font-medium whitespace-nowrap">{{ formatCurrency(acc.convertedBalance, netWorthData.baseCurrency) }}</td>
              </tr>
            </tbody>
          </table>
            <p v-else class="text-sm text-text-tertiary py-4 text-center">無銀行帳戶資料</p>
          </Card>
          <Card>
            <h3 class="text-sm font-semibold text-text-primary mb-3">股票持倉（預估賣出淨值）</h3>
            <table v-if="netWorthData?.stocks.length" class="w-full text-sm">
            <thead>
              <tr class="border-b border-border-default">
                <th class="text-left py-2 text-text-secondary font-medium">名稱</th>
                <th class="text-left py-2 text-text-secondary font-medium">類型</th>
                <th class="text-right py-2 text-text-secondary font-medium">股數</th>
                <th class="text-right py-2 text-text-secondary font-medium">現價</th>
                <th class="text-right py-2 text-text-secondary font-medium">預估賣出淨值</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="s in netWorthData.stocks" :key="s.symbol" class="border-b border-border-default">
                <td class="py-2 text-text-primary">{{ s.name }} ({{ s.symbol }})</td>
                <td class="py-2 text-text-secondary whitespace-nowrap">{{ formatStockInstrumentType(s.instrumentType) }}</td>
                <td class="py-2 text-right text-text-primary">{{ formatShares(s.shares) }}</td>
                <td class="py-2 text-right text-text-primary">{{ formatMoney(s.currentPrice) }}</td>
                <td class="py-2 text-right text-text-primary font-medium">{{ formatMoney(s.estimatedNetSellValue) }}</td>
              </tr>
            </tbody>
          </table>
            <p v-else class="text-sm text-text-tertiary py-4 text-center">無股票資料</p>
          </Card>
        </div>
      </QueryState>
      <Card class="mt-6">
        <QueryState
          :status="netWorthTrendQuery.status.value"
          :error-message="queryErrorMessage(netWorthTrendQuery.error.value)"
          :empty-message="'尚無完整淨值歷史'"
          :last-success-at="netWorthTrendQuery.lastSuccessAt.value"
          :retry="netWorthTrendQuery.retry"
        >
          <h3 class="text-sm font-semibold text-text-primary mb-4">近 6 個月淨值趨勢</h3>
          <div v-if="netWorthTrend.length === 1" class="h-[300px] flex flex-col items-center justify-center gap-2 text-text-tertiary text-sm">
            <span>目前只有 1 筆完整快照</span>
            <span>尚不足以形成趨勢</span>
          </div>
          <ChartFigure v-else v-slot="{ chartA11y }" label="近 6 個月淨值趨勢" :data="netWorthTrendData">
            <div class="h-[300px]">
              <Line v-bind="chartA11y" :data="netWorthTrendData" :options="netWorthTrendOptions" />
            </div>
          </ChartFigure>
        </QueryState>
      </Card>
    </div>

    <!-- 信用卡應繳預測 -->
    <div v-else-if="activeTab === 'forecast'" id="report-panel-forecast" role="tabpanel" aria-labelledby="report-tab-forecast">
      <Card>
        <QueryState
          :status="forecastQuery.status.value"
          :error-message="queryErrorMessage(forecastQuery.error.value)"
          :empty-message="'暫無信用卡應繳預測資料'"
          :last-success-at="forecastQuery.lastSuccessAt.value"
          :retry="forecastQuery.retry"
        >
          <h2 class="text-base font-semibold text-text-primary mb-4">未來 6 個月信用卡應繳預測</h2>
          <template>
            <ChartFigure v-slot="{ chartA11y }" label="未來 6 個月信用卡應繳預測" :data="forecastChartData">
              <div class="h-[360px]">
                <Bar v-bind="chartA11y" :data="forecastChartData" :options="forecastChartOptions" />
              </div>
            </ChartFigure>
            <div v-for="month in forecastData.filter(f => f.totalAmount > 0)" :key="month.month" class="mt-6 pt-4 border-t border-border-default">
              <h3 class="text-sm font-semibold text-text-primary mb-2">{{ month.month }} - 共 {{ formatMoney(month.totalAmount) }}</h3>
              <table class="w-full text-sm">
              <thead>
                <tr class="border-b border-border-default">
                  <th class="text-left py-2 text-text-secondary font-medium">信用卡</th>
                  <th class="text-left py-2 text-text-secondary font-medium">描述</th>
                  <th class="text-center py-2 text-text-secondary font-medium">期數</th>
                  <th class="text-right py-2 text-text-secondary font-medium">金額</th>
                  <th class="text-right py-2 text-text-secondary font-medium">到期日</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="p in month.payments" :key="`${p.cardBankName}-${p.period}`" class="border-b border-border-default">
                  <td class="py-2 text-text-primary">{{ p.cardBankName }}</td>
                  <td class="py-2 text-text-secondary">{{ p.description }}</td>
                  <td class="py-2 text-center text-text-primary">第 {{ p.period }} 期</td>
                  <td class="py-2 text-right text-text-primary font-medium">{{ formatMoney(p.amount) }}</td>
                  <td class="py-2 text-right text-text-primary">{{ p.dueDate }}</td>
                </tr>
              </tbody>
              </table>
            </div>
          </template>
        </QueryState>
      </Card>
    </div>
  </div>
</template>
