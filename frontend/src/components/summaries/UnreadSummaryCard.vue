<script setup lang="ts">
import { computed, ref } from 'vue'
import Icon from '../ui/Icon.vue'
import { useUnreadPeriodSummaries } from '../../composables/useUnreadPeriodSummaries'
import { formatMoney } from '../../utils/format'
import { formatPeriodSummaryUnavailableReason } from '../../utils/periodSummary'

// 資料沿用側邊欄的共用未讀查詢，卡片自己不另外發請求。
const { status, latest, retry, markReadMutation } = useUnreadPeriodSummaries()

/** 已關閉的報告；標記成功但重新查詢失敗時，仍須維持隱藏。 */
const dismissedId = ref<number | null>(null)
const report = computed(() => latest.value?.id === dismissedId.value ? null : latest.value)

/** 只有標記成功才隱藏；失敗保留卡片讓使用者重試，原因由 mutation 狀態呈現。 */
async function dismiss(id: number): Promise<void> {
  await markReadMutation.submit(id).then(() => { dismissedId.value = id }, () => undefined)
}

/** 開啟完整報告時順手標記；失敗不阻擋導覽，單份報告頁會再標記並提示。 */
function markOpened(id: number): void {
  markReadMutation.submit(id).catch(() => undefined)
}
</script>

<template>
  <div
    v-if="status === 'error'"
    data-testid="unread-summary-error"
    role="alert"
    class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border-subtle bg-bg-card px-4 py-3 text-sm text-color-expense-text"
  >
    <span>未讀報告載入失敗</span>
    <button
      type="button"
      class="rounded-lg px-3 py-1.5 text-accent-primary hover:bg-bg-raised focus:outline-none focus:ring-2 focus:ring-focus-ring cursor-pointer"
      @click="retry()"
    >
      重試
    </button>
  </div>

  <section
    v-else-if="report"
    data-testid="unread-summary-card"
    aria-labelledby="unread-summary-title"
    class="rounded-2xl border border-border-default bg-bg-card p-4 sm:p-5"
  >
    <div class="flex items-start justify-between gap-3">
      <div class="flex min-w-0 flex-wrap items-center gap-2">
        <Icon name="FileText" :size="18" class="text-accent-primary" />
        <h2 id="unread-summary-title" class="text-base font-bold text-text-primary">
          {{ report.periodType === 'Year' ? `${report.year} 年度總結` : `${report.year} 年 ${report.month} 月總結` }}
        </h2>
        <span class="rounded-full bg-color-info-bg px-2 py-0.5 text-xs font-medium text-color-info-text">未讀</span>
        <span v-if="report.isBackfilled" class="rounded-full bg-color-warning-bg px-2 py-0.5 text-xs font-medium text-color-warning-text">補產生</span>
      </div>
      <button
        type="button"
        aria-label="關閉總結摘要"
        class="inline-flex min-h-11 min-w-11 shrink-0 items-center justify-center rounded-lg text-text-tertiary hover:text-text-primary focus:outline-none focus:ring-2 focus:ring-focus-ring cursor-pointer disabled:opacity-50"
        :disabled="markReadMutation.status.value === 'submitting'"
        @click="dismiss(report.id)"
      >
        <Icon name="X" :size="18" />
      </button>
    </div>

    <dl class="mt-3 grid grid-cols-2 gap-3 text-sm tabular-nums lg:grid-cols-4">
      <div class="min-w-0">
        <dt class="text-xs text-text-secondary">收入</dt>
        <dd class="mt-1 break-words font-bold text-color-income-text">{{ formatMoney(report.income) }}</dd>
      </div>
      <div class="min-w-0">
        <dt class="text-xs text-text-secondary">支出</dt>
        <dd class="mt-1 break-words font-bold text-color-expense-text">{{ formatMoney(report.expense) }}</dd>
      </div>
      <div class="min-w-0" data-testid="unread-summary-net-worth">
        <dt class="text-xs text-text-secondary">淨值差額</dt>
        <dd v-if="report.netWorthDifference !== null" class="mt-1 break-words font-bold text-text-primary">
          {{ report.netWorthDifference > 0 ? '+' : '' }}{{ formatMoney(report.netWorthDifference) }}
        </dd>
        <dd v-else class="mt-1 text-text-secondary">
          <span class="font-bold">不可用</span>
          <span v-if="report.netWorthDifferenceUnavailableReason" class="block text-xs">
            {{ formatPeriodSummaryUnavailableReason(report.netWorthDifferenceUnavailableReason) }}
          </span>
        </dd>
      </div>
      <div v-if="report.topExpenseCategory" class="min-w-0">
        <dt class="text-xs text-text-secondary">支出最多分類</dt>
        <dd class="mt-1 break-words text-text-primary">
          {{ report.topExpenseCategory.name }}
          <span class="font-bold">{{ formatMoney(report.topExpenseCategory.amount) }}</span>
        </dd>
      </div>
    </dl>

    <p v-if="markReadMutation.status.value === 'error'" role="alert" class="mt-3 text-xs text-color-expense-text">
      無法標記為已讀，請稍後再試。
    </p>

    <router-link
      :to="`/summaries/${report.id}`"
      class="mt-4 inline-flex items-center gap-1.5 rounded-lg bg-accent-primary px-3.5 py-2 text-xs font-semibold text-text-on-accent hover:bg-accent-primary-hover focus:outline-none focus:ring-2 focus:ring-focus-ring"
      @click="markOpened(report.id)"
    >
      查看完整報告
    </router-link>
  </section>
</template>
