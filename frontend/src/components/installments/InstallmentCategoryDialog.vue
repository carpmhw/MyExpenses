<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ApiError, api } from '../../api'
import type { Category, InstallmentCommandResponse } from '../../types'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import Modal from '../ui/Modal.vue'
import Button from '../ui/Button.vue'
import Select from '../ui/Select.vue'

/** 補分類的目標刷卡；只需識別、顯示名稱與目前分類，不帶金額或時程欄位。 */
export interface InstallmentCategoryTarget {
  id: number
  description: string | null
  categoryId: number | null
}

const props = defineProps<{
  open: boolean
  target: InstallmentCategoryTarget | null
  categories: Category[]
  categoriesLoading?: boolean
  categoriesError?: string | null
}>()

const emit = defineEmits<{
  'update:open': [value: boolean]
  saved: [result: InstallmentCommandResponse]
  retryCategories: []
}>()

const selected = ref<number | null>(null)

const mutation = useAsyncMutation<{ id: number; categoryId: number | null }, InstallmentCommandResponse>({
  mutate: input => api.installments.setCategory(input.id, input.categoryId),
})
const saving = computed(() => mutation.status.value === 'submitting')
const errorMessage = computed(() => {
  const error = mutation.error.value
  if (!error) return null
  return error instanceof ApiError ? error.userMessage : '分類儲存失敗，請重試。'
})

// 只列支出類別；目前分類若不在清單（例如清單只載入前 100 筆）仍保留為選項，避免看似被清除。
const options = computed(() => {
  const expense = props.categories.filter(category => category.type === 'Expense')
  const list = expense.map(category => ({ value: category.id, label: category.name }))
  const current = props.target?.categoryId
  if (current != null && !list.some(option => option.value === current)) list.push({ value: current, label: `目前分類 #${current}` })
  return list
})

/**
 * 每次開啟或換目標時重設為該刷卡目前的分類與乾淨的送出狀態；
 * 開啟期間不因父層刷新覆蓋使用者已選的值。
 */
watch(() => [props.open, props.target?.id] as const, ([open]) => {
  if (!open) return
  selected.value = props.target?.categoryId ?? null
  mutation.reset()
}, { immediate: true })

/**
 * 以分類專用路由設定或清除分類。設定目標值本身可安全重送，因此失敗時保留選擇讓使用者直接重試；
 * 成功才關閉並交由父層重新查詢。
 */
async function save(): Promise<void> {
  if (!props.target || saving.value) return
  try {
    const result = await mutation.submit({ id: props.target.id, categoryId: selected.value })
    emit('saved', result)
    emit('update:open', false)
  } catch {
    // 錯誤已由 mutation.error 呈現；保留目前選擇。
  }
}
</script>

<template>
  <Modal
    :open="open"
    title="設定刷卡分類"
    :close-disabled="saving"
    @update:open="emit('update:open', $event)"
  >
    <form class="space-y-4" @submit.prevent="save">
      <p class="text-sm text-text-secondary">
        {{ target?.description || '未命名刷卡' }}：只變更分類，不影響金額、付款時程與繳款紀錄。
      </p>
      <div>
        <label for="installment-category-select" class="block text-sm font-medium text-text-primary mb-1">支出分類</label>
        <Select
          id="installment-category-select"
          :model-value="selected ?? ''"
          :options="options"
          placeholder="未分類"
          :disabled="saving || categoriesLoading || Boolean(categoriesError)"
          @update:model-value="selected = Number($event) || null"
        />
        <div v-if="categoriesError" role="alert" class="mt-1 flex items-center gap-2 text-xs text-color-warning-text">
          <span>{{ categoriesError }}</span>
          <Button type="button" variant="ghost" @click="emit('retryCategories')">重試分類選項</Button>
        </div>
      </div>
      <p v-if="errorMessage" role="alert" class="text-sm text-color-expense-text">{{ errorMessage }}</p>
      <div class="flex justify-end gap-3 pt-2">
        <Button variant="ghost" type="button" :disabled="saving" @click="emit('update:open', false)">取消</Button>
        <Button type="submit" :loading="saving" :disabled="!target || Boolean(categoriesError) || categoriesLoading">儲存分類</Button>
      </div>
    </form>
  </Modal>
</template>
