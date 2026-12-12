<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import {
  dateRangePresetOptions,
  getPresetRange,
  matchDateRangePreset,
  validateDateRange,
  type DateRange,
  type DateRangePreset,
} from '../../utils/dateRange'

const props = withDefaults(defineProps<{
  /** 目前生效的起日（已送出查詢的條件）。 */
  start: string
  /** 目前生效的迄日。 */
  end: string
  /** 系統時區的今天，捷徑以此計算。 */
  today: string
  /** 頁面允許的最長期間（年）。 */
  maxYears?: number
  /** 欄位 id 前綴，讓同頁多個控制與既有測試可穩定定位。 */
  idPrefix: string
}>(), {
  maxYears: 1,
})

const emit = defineEmits<{
  /** 只有完整且有效的區間才會一次送出，避免起迄日各自觸發查詢。 */
  change: [range: DateRange]
}>()

// 草稿與生效條件分開：無效輸入只留在草稿並顯示說明，查詢仍保留前次有效結果與條件。
const draft = ref<DateRange>({ start: props.start, end: props.end })
const error = ref<string | null>(null)

watch(() => [props.start, props.end], ([start, end]) => {
  draft.value = { start: start!, end: end! }
  error.value = null
})

const preset = computed(() => matchDateRangePreset(draft.value, props.today))

// 驗證草稿；有效且與生效條件不同時才送出。
function commit(next: DateRange): void {
  draft.value = next
  error.value = validateDateRange(next, props.maxYears)
  if (error.value) return
  if (next.start === props.start && next.end === props.end) return
  emit('change', next)
}

// 選擇捷徑時直接套用完整區間；選「自訂」只保留目前日期讓使用者修改。
function choosePreset(value: DateRangePreset): void {
  if (value === 'custom') return
  commit(getPresetRange(value, props.today))
}
</script>

<template>
  <div class="grid grid-cols-2 gap-3 md:flex md:flex-wrap md:items-end">
    <div class="col-span-2 flex min-w-0 flex-col gap-1">
      <label :for="`${idPrefix}-preset`" class="text-xs font-medium text-text-secondary">期間</label>
      <select
        :id="`${idPrefix}-preset`"
        :value="preset"
        class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        @change="choosePreset(($event.target as HTMLSelectElement).value as DateRangePreset)"
      >
        <option v-for="option in dateRangePresetOptions" :key="option.value" :value="option.value">{{ option.label }}</option>
      </select>
    </div>
    <div class="flex min-w-0 flex-col gap-1">
      <label :for="`${idPrefix}-start-date`" class="text-xs font-medium text-text-secondary">起日</label>
      <input
        :id="`${idPrefix}-start-date`"
        :value="draft.start"
        type="date"
        :aria-invalid="error ? 'true' : undefined"
        :aria-describedby="`${idPrefix}-date-hint`"
        class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        @change="commit({ start: ($event.target as HTMLInputElement).value, end: draft.end })"
      />
    </div>
    <div class="flex min-w-0 flex-col gap-1">
      <label :for="`${idPrefix}-end-date`" class="text-xs font-medium text-text-secondary">迄日</label>
      <input
        :id="`${idPrefix}-end-date`"
        :value="draft.end"
        type="date"
        :aria-invalid="error ? 'true' : undefined"
        :aria-describedby="`${idPrefix}-date-hint`"
        class="w-full min-w-0 px-3 py-2 border border-border-strong rounded-lg text-sm text-text-primary bg-bg-card focus:outline-none focus:ring-2 focus:ring-focus-ring focus:border-accent-primary"
        @change="commit({ start: draft.start, end: ($event.target as HTMLInputElement).value })"
      />
    </div>
    <div :id="`${idPrefix}-date-hint`" class="col-span-2 text-xs md:self-center md:pb-0.5">
      <p v-if="error" role="alert" class="text-color-expense-text">{{ error }}目前仍顯示 {{ start }} ~ {{ end }} 的結果。</p>
      <p v-else class="text-text-tertiary">套用 {{ start }} ~ {{ end }}（最多 {{ maxYears }} 年）</p>
    </div>
  </div>
</template>
