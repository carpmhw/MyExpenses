<script setup lang="ts">
import { computed } from 'vue'
import { RouterLink } from 'vue-router'
import { api } from '../../api'
import Icon from '../ui/Icon.vue'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { useBusinessDayRefresh } from '../../composables/useBusinessDayRefresh'
import { formatDateOnly } from '../../utils/timezone'

// 首頁只需要筆數與最早一期，取第一頁一筆即可；Total 是完整筆數。
const pending = useAsyncQuery({
  key: () => ['dashboard-recurring-pending'],
  query: ({ signal }) => api.recurringTransactions.pending(1, 1, { signal }),
})
useBusinessDayRefresh(() => pending.refresh())

const total = computed(() => pending.data.value?.total ?? 0)
const earliest = computed(() => pending.data.value?.items[0] ?? null)
</script>

<template>
  <div
    v-if="pending.status.value === 'error'"
    role="alert"
    class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border-subtle bg-bg-card px-4 py-3 text-sm text-color-expense-text"
  >
    <span>固定收支待確認項目載入失敗</span>
    <button
      type="button"
      class="min-h-11 rounded-lg px-3 py-1.5 text-accent-primary hover:bg-bg-raised focus:outline-none focus:ring-2 focus:ring-focus-ring cursor-pointer"
      @click="pending.retry()"
    >
      重試
    </button>
  </div>

  <section
    v-else-if="total > 0"
    data-testid="recurring-pending-card"
    aria-labelledby="recurring-pending-card-title"
    class="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-border-default bg-bg-card p-4 sm:p-5"
  >
    <div class="flex min-w-0 items-center gap-2">
      <Icon name="Calendar" :size="18" class="text-accent-primary" />
      <div class="min-w-0">
        <h2 id="recurring-pending-card-title" class="text-base font-bold text-text-primary">固定收支待確認 {{ total }} 筆</h2>
        <p v-if="earliest" class="text-sm text-text-secondary wrap-anywhere">最早：{{ formatDateOnly(earliest.dueDate) }} {{ earliest.description }}。確認後才會記帳。</p>
      </div>
    </div>
    <RouterLink
      to="/recurring"
      class="inline-flex min-h-11 items-center rounded-lg px-3 text-sm font-medium text-accent-primary hover:bg-bg-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
    >
      前往處理
    </RouterLink>
  </section>
</template>
