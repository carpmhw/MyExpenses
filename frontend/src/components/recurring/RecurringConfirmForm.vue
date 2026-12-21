<script setup lang="ts">
import { computed, reactive, ref } from 'vue'
import type { Category, CreditCard, PaymentMethod, RecurringConfirmRequest, RecurringPendingItem } from '../../types'
import { formatDateOnly } from '../../utils/timezone'
import { createConfirmDraft, recurringReferenceOptions } from '../../utils/recurring'
import Button from '../ui/Button.vue'
import Input from '../ui/Input.vue'
import Select from '../ui/Select.vue'

const props = withDefaults(defineProps<{
  item: RecurringPendingItem
  categories: Category[]
  paymentMethods: PaymentMethod[]
  creditCards: CreditCard[]
  referencesReady: boolean
  submitting?: boolean
  serverErrors?: Record<string, string[]>
  /** 結果不明時改為「以相同內容重試」，並鎖住欄位避免改動後被當成新命令。 */
  retryDraft?: RecurringConfirmRequest
}>(), {
  submitting: false,
  serverErrors: () => ({}),
})

const emit = defineEmits<{
  submit: [draft: RecurringConfirmRequest]
  cancel: []
}>()

const form = reactive(props.retryDraft ? { ...props.retryDraft } : createConfirmDraft(props.item))
const amountText = ref(String(form.amount))
const submitted = ref(false)
const isCard = computed(() => props.item.kind === 'CreditCard')
const options = computed(() => recurringReferenceOptions(props.item.kind, props))
const locked = computed(() => props.submitting || Boolean(props.retryDraft))

/** 失效參照已在草稿中清空：一般收支須重選類別、刷卡須重選卡片才可送出。 */
const clientErrors = computed(() => {
  const errors: Record<string, string> = {}
  const amount = Number(amountText.value)
  if (!(amountText.value !== '' && amount > 0)) errors.amount = '金額必須大於零'
  if (!form.date) errors.date = '請選擇入帳日期'
  if (!form.description.trim()) errors.description = '請填寫描述'
  if (props.referencesReady) {
    if (!isCard.value && !options.value.categories.some(option => option.value === form.categoryId)) errors.categoryId = '類別已失效或未選擇，請重新選擇'
    if (isCard.value && form.categoryId !== null && !options.value.categories.some(option => option.value === form.categoryId)) errors.categoryId = '分類已失效，請重新選擇或清除'
    if (!isCard.value && form.paymentMethodId !== null && !options.value.paymentMethods.some(option => option.value === form.paymentMethodId)) errors.paymentMethodId = '支付方式已失效，請重新選擇或清除'
    if (isCard.value && !options.value.creditCards.some(option => option.value === form.cardId)) errors.cardId = '信用卡已失效或未選擇，請重新選擇'
  }
  return errors
})

/** 參照錯誤一開啟就顯示，讓使用者先處理失效項目；其他錯誤送出後才顯示。 */
function fieldError(field: string): string | undefined {
  const server = props.serverErrors[field]
  if (server?.length) return server.join('；')
  if (submitted.value || ['categoryId', 'paymentMethodId', 'cardId'].includes(field)) return clientErrors.value[field]
  return undefined
}

/** 把選單值轉回 ID；空字串代表不指定。 */
function toId(value: string): number | null {
  return value ? Number(value) : null
}

/** 重試交由伺服器先核對收據，不以最新選項重建已送出的命令。 */
function handleSubmit(): void {
  if (props.submitting) return
  if (props.retryDraft) {
    emit('submit', props.retryDraft)
    return
  }
  submitted.value = true
  if (!props.referencesReady || Object.keys(clientErrors.value).length > 0) return
  emit('submit', {
    ...form,
    amount: Number(amountText.value),
    description: form.description.trim(),
    paymentMethodId: isCard.value ? null : form.paymentMethodId,
    cardId: isCard.value ? form.cardId : null,
    notes: isCard.value ? null : form.notes?.trim() || null,
  })
}
</script>

<template>
  <form class="space-y-4" novalidate @submit.prevent="handleSubmit">
    <p class="text-sm text-text-secondary">
      {{ formatDateOnly(item.dueDate) }} 到期。{{ retryDraft ? '以下是原送出內容，重試時無法修改。' : '修改金額或日期只套用這一次，不會改變之後的規則。' }}
    </p>
    <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <div>
        <label for="confirm-amount" class="block text-sm font-medium text-text-primary mb-1">金額</label>
        <Input id="confirm-amount" v-model="amountText" type="number" inputmode="decimal" step="0.01" :min="0" :disabled="locked" :error="fieldError('amount')" />
      </div>
      <div>
        <label for="confirm-date" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '刷卡日期' : '入帳日期' }}</label>
        <Input id="confirm-date" v-model="form.date" type="date" :disabled="locked" :error="fieldError('date')" />
      </div>
      <div class="sm:col-span-2">
        <label for="confirm-description" class="block text-sm font-medium text-text-primary mb-1">描述</label>
        <Input id="confirm-description" v-model="form.description" :disabled="locked" :error="fieldError('description')" />
      </div>
      <div v-if="isCard">
        <label for="confirm-card" class="block text-sm font-medium text-text-primary mb-1">信用卡</label>
        <Select
          id="confirm-card"
          :model-value="form.cardId ?? ''"
          :options="options.creditCards"
          placeholder="請選擇信用卡"
          :disabled="locked || !referencesReady"
          :error="fieldError('cardId')"
          @update:model-value="form.cardId = toId($event)"
        />
      </div>
      <div>
        <label for="confirm-category" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '支出分類（選填）' : '類別' }}</label>
        <Select
          id="confirm-category"
          :model-value="form.categoryId ?? ''"
          :options="options.categories"
          :placeholder="isCard ? '未分類' : '請選擇類別'"
          :disabled="locked || !referencesReady"
          :error="fieldError('categoryId')"
          @update:model-value="form.categoryId = toId($event)"
        />
      </div>
      <div v-if="!isCard">
        <label for="confirm-payment-method" class="block text-sm font-medium text-text-primary mb-1">支付方式</label>
        <Select
          id="confirm-payment-method"
          :model-value="form.paymentMethodId ?? ''"
          :options="options.paymentMethods"
          placeholder="不指定"
          :disabled="locked || !referencesReady"
          :error="fieldError('paymentMethodId')"
          @update:model-value="form.paymentMethodId = toId($event)"
        />
      </div>
      <div v-if="!isCard" class="sm:col-span-2">
        <label for="confirm-notes" class="block text-sm font-medium text-text-primary mb-1">備註</label>
        <Input id="confirm-notes" :model-value="form.notes ?? ''" :disabled="locked" @update:model-value="form.notes = $event" />
      </div>
    </div>

    <div class="flex justify-end gap-3 pt-2">
      <Button type="button" variant="ghost" :disabled="submitting" @click="emit('cancel')">{{ retryDraft ? '暫時關閉' : '取消' }}</Button>
      <Button type="submit" :loading="submitting" :disabled="!retryDraft && !referencesReady">{{ retryDraft ? '以相同內容重試' : '確認入帳' }}</Button>
    </div>
  </form>
</template>
