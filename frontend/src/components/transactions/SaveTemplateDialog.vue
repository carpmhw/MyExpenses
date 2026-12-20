<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ApiError, api } from '../../api'
import type { TransactionTemplate, TransactionTemplateRequest } from '../../types'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import { formatMoney } from '../../utils/format'
import { templateKindLabels, type TemplateDraft } from '../../utils/transactionTemplate'
import Button from '../ui/Button.vue'
import Input from '../ui/Input.vue'
import Modal from '../ui/Modal.vue'

const props = defineProps<{
  open: boolean
  /** 表單目前的內容；開啟時取一次快照，之後表單再變動不影響這次另存。 */
  draft: TemplateDraft | null
}>()

const emit = defineEmits<{
  'update:open': [value: boolean]
  saved: [template: TransactionTemplate]
}>()

const name = ref('')
const includeAmount = ref(true)
const snapshot = ref<TemplateDraft | null>(null)
const nameError = ref<string | null>(null)

// 範本不是財務命令，失敗或結果不明都只影響範本本身；不明時提示先確認，避免產生重複範本。
const mutation = useAsyncMutation<TransactionTemplateRequest, TransactionTemplate>({
  mutate: data => api.transactionTemplates.create(data),
  classifyError: error => ({ uncertain: !(error instanceof ApiError && error.status !== null && error.status < 500) }),
})
const saving = computed(() => mutation.status.value === 'submitting')
const errorMessage = computed(() => {
  const error = mutation.error.value
  if (!error) return null
  if (mutation.uncertain.value) return '無法確認範本是否已儲存，請先到「常用範本」確認，再決定是否重試。'
  if (!(error instanceof ApiError)) return '範本儲存失敗，請重試。'
  const fields = Object.entries(error.fieldErrors).filter(([field]) => field !== 'name').flatMap(([, messages]) => messages)
  return fields.length > 0 ? fields.join('；') : error.fieldErrors.name ? null : error.userMessage
})

/** 每次開啟都重新取快照並清除上次的名稱與錯誤，讓連續另存彼此獨立。 */
watch(() => props.open, open => {
  if (!open) return
  snapshot.value = props.draft ? { ...props.draft } : null
  name.value = props.draft?.description ?? ''
  includeAmount.value = true
  nameError.value = null
  mutation.reset()
}, { immediate: true })

/** 驗證名稱後保存；只建立範本，絕不建立交易。成功回饋與記帳回饋分開。 */
async function save(): Promise<void> {
  if (!snapshot.value || saving.value) return
  nameError.value = name.value.trim() ? null : '請填寫範本名稱'
  if (nameError.value) return
  const request: TransactionTemplateRequest = {
    ...snapshot.value,
    name: name.value.trim(),
    amount: includeAmount.value ? snapshot.value.amount : null,
  }
  try {
    const saved = await mutation.submit(request)
    emit('saved', saved)
    emit('update:open', false)
  } catch (error) {
    if (error instanceof ApiError && error.fieldErrors.name) nameError.value = error.fieldErrors.name.join('；')
  }
}

/** 儲存期間不允許關閉，避免在結果未知時遺失回饋。 */
function handleOpenChange(value: boolean): void {
  if (!value && saving.value) return
  emit('update:open', value)
}
</script>

<template>
  <Modal
    :open="open"
    title="另存為範本"
    description="保存目前的內容供下次快速新增，不會建立交易"
    size="sm"
    :close-disabled="saving"
    @update:open="handleOpenChange"
  >
    <form v-if="snapshot" class="space-y-4" novalidate @submit.prevent="save">
      <p class="text-sm text-text-secondary">只保存範本，不會建立交易。日期會在每次套用時改為當天。</p>
      <dl class="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 rounded-lg bg-bg-raised px-3 py-2 text-sm">
        <dt class="text-text-secondary">類型</dt>
        <dd class="text-text-primary">{{ templateKindLabels[snapshot.kind] }}</dd>
        <dt class="text-text-secondary">金額</dt>
        <dd class="text-text-primary tabular-nums">{{ snapshot.amount !== null && includeAmount ? formatMoney(snapshot.amount) : '不保存' }}</dd>
      </dl>
      <div>
        <label for="save-template-name" class="block text-sm font-medium text-text-primary mb-1">範本名稱</label>
        <Input id="save-template-name" v-model="name" :error="nameError ?? undefined" :disabled="saving" />
      </div>
      <label v-if="snapshot.amount !== null" class="flex min-h-11 items-center gap-2 text-sm text-text-primary">
        <input v-model="includeAmount" type="checkbox" class="h-4 w-4" :disabled="saving" />
        保存金額
      </label>
      <p v-if="errorMessage" role="alert" class="rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text">
        {{ errorMessage }}
      </p>
      <div class="flex justify-end gap-3 pt-2">
        <Button type="button" variant="ghost" :disabled="saving" @click="handleOpenChange(false)">取消</Button>
        <Button type="submit" :loading="saving">儲存範本</Button>
      </div>
    </form>
  </Modal>
</template>
