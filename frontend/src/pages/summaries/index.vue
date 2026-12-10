<script setup lang="ts">
import { computed } from 'vue'
import { api } from '../../api'
import type { PeriodSummaryListResponse } from '../../types'
import Card from '../../components/ui/Card.vue'
import Button from '../../components/ui/Button.vue'
import QueryState from '../../components/ui/QueryState.vue'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { usePagination } from '../../composables/usePagination'
import { useTimeZone } from '../../composables/useTimeZone'
import { useUnreadPeriodSummaries } from '../../composables/useUnreadPeriodSummaries'
import { formatMoney } from '../../utils/format'
import { formatPeriodSummaryTitle } from '../../utils/periodSummary'

const timeZone = useTimeZone()
const pagination = usePagination(1, 20)
const { refresh: refreshUnread } = useUnreadPeriodSummaries()

const listQuery = useAsyncQuery<PeriodSummaryListResponse>({
  key: () => ({ resource: 'period-summaries', page: pagination.page.value, pageSize: pagination.pageSize.value }),
  query: async ({ signal }) => {
    const result = await api.periodSummaries.list(
      { page: pagination.page.value, pageSize: pagination.pageSize.value }, { signal })
    pagination.total.value = result.total
    // 列表可能看到頁面長開期間新產生的報告，讓紅點與卡片跟上。
    void refreshUnread()
    return result
  },
  isEmpty: result => result.total === 0,
})

const items = computed(() => listQuery.data.value?.items ?? [])

/** 空狀態要告訴使用者何時會有資料；時間以後端排程為準，僅轉換時區。 */
const emptyMessage = computed(() => {
  const next = listQuery.data.value?.nextScheduledAtUtc
  return next ? `第一份月報預計於 ${timeZone.formatDateTime(next)}（系統時區）產生` : undefined
})
</script>

<template>
  <div class="min-h-full p-4 lg:p-6">
    <header class="mb-6">
      <h1 class="text-2xl font-bold text-text-primary">總結報告</h1>
      <p class="mt-1 text-sm text-text-secondary">每月與每年期末定格的財務結果。</p>
    </header>

    <Card>
      <QueryState
        :status="listQuery.status.value"
        :error-message="listQuery.error.value instanceof Error ? listQuery.error.value.message : '總結報告載入失敗，請重試。'"
        :empty-message="emptyMessage"
        :retry="listQuery.retry"
        :last-success-at="listQuery.lastSuccessAt.value"
      >
        <ul class="divide-y divide-border-default">
          <li v-for="item in items" :key="item.id">
            <router-link
              :to="`/summaries/${item.id}`"
              class="flex flex-col gap-2 rounded-lg px-2 py-4 hover:bg-bg-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring sm:flex-row sm:items-center sm:justify-between"
            >
              <div>
                <p class="flex flex-wrap items-center gap-2">
                  <span :class="['text-text-primary', item.isRead ? 'font-medium' : 'font-bold']">{{ formatPeriodSummaryTitle(item) }}</span>
                  <span v-if="!item.isRead" class="rounded-full bg-color-info-bg px-2 py-0.5 text-xs font-medium text-color-info-text">未讀</span>
                  <span v-if="item.isBackfilled" class="rounded-full bg-color-warning-bg px-2 py-0.5 text-xs font-medium text-color-warning-text">補產生</span>
                </p>
                <p class="mt-1 text-xs text-text-tertiary">產生時間 {{ timeZone.formatDateTime(item.generatedAtUtc) }}</p>
              </div>
              <dl class="flex flex-wrap gap-x-5 gap-y-1 text-sm tabular-nums">
                <div class="flex gap-2"><dt class="text-text-secondary">收入</dt><dd class="text-color-income-text">{{ formatMoney(item.income) }}</dd></div>
                <div class="flex gap-2"><dt class="text-text-secondary">支出</dt><dd class="text-color-expense-text">{{ formatMoney(item.expense) }}</dd></div>
              </dl>
            </router-link>
          </li>
        </ul>
        <div v-if="pagination.totalPages.value > 1" class="mt-4 flex items-center justify-end gap-2 border-t border-border-default pt-4">
          <Button variant="ghost" :disabled="!pagination.hasPrev.value" @click="pagination.prev()">上一頁</Button>
          <span class="text-sm text-text-secondary">{{ pagination.page.value }} / {{ pagination.totalPages.value }}</span>
          <Button variant="ghost" :disabled="!pagination.hasNext.value" @click="pagination.next()">下一頁</Button>
        </div>
      </QueryState>
    </Card>
  </div>
</template>
