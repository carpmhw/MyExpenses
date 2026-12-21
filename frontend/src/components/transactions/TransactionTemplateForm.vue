<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import type { Category, CreditCard, PaymentMethod, TransactionTemplate, TransactionTemplateKind, TransactionTemplateRequest } from '../../types'
import { isCreditCardPaymentMethod } from '../../utils/transactionForm'
import { templateKindLabels } from '../../utils/transactionTemplate'
import Button from '../ui/Button.vue'
import Input from '../ui/Input.vue'
import Select from '../ui/Select.vue'

const MAX_PERIODS = 60

const props = withDefaults(defineProps<{
  /** 要修改的範本；null 代表新增。 */
  template: TransactionTemplate | null
  categories: Category[]
  paymentMethods: PaymentMethod[]
  creditCards: CreditCard[]
  /** 參照清單已成功載入；未載入時無法判斷參照是否失效，因此不送出。 */
  referencesReady: boolean
  submitting?: boolean
  /** 伺服器回傳的欄位錯誤，鍵值與請求欄位同名。 */
  serverErrors?: Record<string, string[]>
}>(), {
  submitting: false,
  serverErrors: () => ({}),
})

const emit = defineEmits<{
  submit: [request: TransactionTemplateRequest]
  cancel: []
}>()

const form = reactive<TransactionTemplateRequest>(props.template
  ? {
      name: props.template.name,
      kind: props.template.kind,
      amount: props.template.amount,
      categoryId: props.template.categoryId,
      paymentMethodId: props.template.paymentMethodId,
      cardId: props.template.cardId,
      description: props.template.description,
      notes: props.template.notes,
      periods: props.template.periods,
    }
  : { name: '', kind: 'Expense', amount: null, categoryId: null, paymentMethodId: null, cardId: null, description: null, notes: null, periods: null })
const submitted = ref(false)

const isCard = computed(() => form.kind === 'CreditCard')
const categoryType = computed(() => form.kind === 'Income' ? 'Income' : 'Expense')
const categoryOptions = computed(() => props.categories
  .filter(category => category.type === categoryType.value)
  .map(category => ({ value: category.id, label: category.name })))
const paymentOptions = computed(() => props.paymentMethods
  .filter(method => !isCreditCardPaymentMethod(method))
  .map(method => ({ value: method.id, label: method.name })))
const cardOptions = computed(() => props.creditCards.map(card => ({ value: card.id, label: `${card.bankName} (${card.lastFourDigits})` })))
const kindOptions: TransactionTemplateKind[] = ['Expense', 'Income', 'CreditCard']

/**
 * 切換類型時清除不屬於新類型的欄位，維持類型互斥；這是使用者的明確操作，
 * 因此不相容的類別也一併清除。期數只在刷卡時存在，切入刷卡時給 1 期。
 */
watch(() => form.kind, kind => {
  if (kind === 'CreditCard') {
    form.paymentMethodId = null
    form.notes = null
    form.periods ??= 1
  } else {
    form.cardId = null
    form.periods = null
  }
  if (form.categoryId !== null && !categoryOptions.value.some(option => option.value === form.categoryId)) form.categoryId = null
})

/** 前端只擋明顯錯誤；參照是否存在仍以伺服器驗證為準。失效參照必須重選或清除，不默默保存。 */
const clientErrors = computed(() => {
  const errors: Record<string, string> = {}
  if (!form.name.trim()) errors.name = '請填寫範本名稱'
  if (form.amount !== null && !(form.amount > 0)) errors.amount = '金額必須大於零，或留空'
  if (isCard.value && !(Number.isInteger(form.periods) && form.periods! >= 1 && form.periods! <= MAX_PERIODS)) errors.periods = `期數必須為 1 至 ${MAX_PERIODS} 期`
  if (props.referencesReady) {
    if (form.categoryId !== null && !categoryOptions.value.some(option => option.value === form.categoryId)) errors.categoryId = '類別已失效，請重新選擇或清除'
    if (!isCard.value && form.paymentMethodId !== null && !paymentOptions.value.some(option => option.value === form.paymentMethodId)) errors.paymentMethodId = '支付方式已失效，請重新選擇或清除'
    if (isCard.value && form.cardId !== null && !cardOptions.value.some(option => option.value === form.cardId)) errors.cardId = '信用卡已失效，請重新選擇或清除'
  }
  return errors
})

/** 失效參照一開啟就顯示，其餘欄位錯誤送出後才顯示；伺服器錯誤優先呈現。 */
function fieldError(field: string): string | undefined {
  const server = props.serverErrors[field]
  if (server?.length) return server.join('；')
  if (submitted.value || ['categoryId', 'paymentMethodId', 'cardId'].includes(field)) return clientErrors.value[field]
  return undefined
}

/** 把選單值轉回 ID；空字串代表使用者明確清除。 */
function toId(value: string): number | null {
  return value ? Number(value) : null
}

/** 通過前端檢查後才送出；文字欄位空白存為 null，交由伺服器做最終驗證。 */
function handleSubmit(): void {
  submitted.value = true
  if (props.submitting || !props.referencesReady || Object.keys(clientErrors.value).length > 0) return
  emit('submit', {
    ...form,
    name: form.name.trim(),
    description: form.description?.trim() || null,
    notes: isCard.value ? null : form.notes?.trim() || null,
  })
}
</script>

<template>
  <form class="space-y-4" novalidate @submit.prevent="handleSubmit">
    <div>
      <label for="template-name" class="block text-sm font-medium text-text-primary mb-1">範本名稱</label>
      <Input id="template-name" v-model="form.name" :error="fieldError('name')" :disabled="submitting" />
    </div>

    <fieldset class="min-w-0">
      <legend class="block text-sm font-medium text-text-primary mb-1">類型</legend>
      <div class="grid grid-cols-3 gap-1 rounded-lg bg-bg-raised px-1">
        <label
          v-for="kind in kindOptions"
          :key="kind"
          class="grid min-h-11 cursor-pointer py-1 rounded-md text-sm has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-focus-ring"
        >
          <input v-model="form.kind" type="radio" name="template-kind" class="sr-only" :value="kind" :disabled="submitting || !referencesReady" />
          <span
            class="grid place-items-center rounded-md transition-colors"
            :class="form.kind === kind ? 'bg-bg-active font-medium text-text-primary shadow-sm' : 'text-text-secondary'"
          >{{ templateKindLabels[kind] }}</span>
        </label>
      </div>
    </fieldset>

    <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <div>
        <label for="template-amount" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '總金額（選填）' : '金額（選填）' }}</label>
        <Input
          id="template-amount"
          :model-value="form.amount ?? ''"
          type="number"
          inputmode="decimal"
          step="0.01"
          :min="0"
          :disabled="submitting"
          :error="fieldError('amount')"
          @update:model-value="form.amount = $event === '' ? null : Number($event)"
        />
      </div>
      <div v-if="isCard">
        <label for="template-periods" class="block text-sm font-medium text-text-primary mb-1">期數</label>
        <Input
          id="template-periods"
          :model-value="form.periods ?? ''"
          type="number"
          step="1"
          :min="1"
          :max="MAX_PERIODS"
          :disabled="submitting"
          :error="fieldError('periods')"
          @update:model-value="form.periods = $event === '' ? null : Number($event)"
        />
      </div>
      <div v-if="isCard">
        <label for="template-card" class="block text-sm font-medium text-text-primary mb-1">信用卡</label>
        <Select
          id="template-card"
          :model-value="form.cardId ?? ''"
          :options="cardOptions"
          placeholder="不指定（套用時用預設卡）"
          :disabled="submitting || !referencesReady"
          :error="fieldError('cardId')"
          @update:model-value="form.cardId = toId($event)"
        />
      </div>
      <div>
        <label for="template-category" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '支出分類（選填）' : '類別' }}</label>
        <Select
          id="template-category"
          :model-value="form.categoryId ?? ''"
          :options="categoryOptions"
          :placeholder="isCard ? '未分類' : '不指定（套用時用預設類別）'"
          :disabled="submitting || !referencesReady"
          :error="fieldError('categoryId')"
          @update:model-value="form.categoryId = toId($event)"
        />
      </div>
      <div v-if="!isCard">
        <label for="template-payment-method" class="block text-sm font-medium text-text-primary mb-1">支付方式</label>
        <Select
          id="template-payment-method"
          :model-value="form.paymentMethodId ?? ''"
          :options="paymentOptions"
          placeholder="不指定"
          :disabled="submitting || !referencesReady"
          :error="fieldError('paymentMethodId')"
          @update:model-value="form.paymentMethodId = toId($event)"
        />
      </div>
      <div class="sm:col-span-2">
        <label for="template-description" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '交易描述' : '項目' }}</label>
        <Input
          id="template-description"
          :model-value="form.description ?? ''"
          :disabled="submitting"
          :error="fieldError('description')"
          @update:model-value="form.description = $event"
        />
      </div>
      <div v-if="!isCard" class="sm:col-span-2">
        <label for="template-notes" class="block text-sm font-medium text-text-primary mb-1">備註</label>
        <Input
          id="template-notes"
          :model-value="form.notes ?? ''"
          :disabled="submitting"
          :error="fieldError('notes')"
          @update:model-value="form.notes = $event"
        />
      </div>
    </div>

    <p class="text-xs text-text-secondary">範本不保存日期，每次套用都以當天建立新的草稿，確認後才會記帳。</p>

    <div class="flex justify-end gap-3 pt-2">
      <Button type="button" variant="ghost" :disabled="submitting" @click="emit('cancel')">取消</Button>
      <Button type="submit" :loading="submitting" :disabled="!referencesReady">儲存範本</Button>
    </div>
  </form>
</template>
