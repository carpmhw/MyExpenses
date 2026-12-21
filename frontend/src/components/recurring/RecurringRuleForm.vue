<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import type { Category, CreditCard, PaymentMethod, RecurringIntervalUnit, RecurringRuleKind, RecurringRuleRequest } from '../../types'
import { describeCadence, recurringKindLabels, recurringReferenceOptions } from '../../utils/recurring'
import Button from '../ui/Button.vue'
import Input from '../ui/Input.vue'
import Select from '../ui/Select.vue'

const MAX_INTERVAL = 120

const props = withDefaults(defineProps<{
  /** 系統業務今日，作為起始日預設值。 */
  today: string
  categories: Category[]
  paymentMethods: PaymentMethod[]
  creditCards: CreditCard[]
  /** 參照清單已成功載入；未載入時不送出。 */
  referencesReady: boolean
  submitting?: boolean
  serverErrors?: Record<string, string[]>
}>(), {
  submitting: false,
  serverErrors: () => ({}),
})

const emit = defineEmits<{
  submit: [request: RecurringRuleRequest]
  cancel: []
}>()

const form = reactive<RecurringRuleRequest>({
  kind: 'Expense',
  amount: 0,
  description: '',
  categoryId: null,
  paymentMethodId: null,
  cardId: null,
  notes: null,
  isSubscription: false,
  startDate: props.today,
  intervalUnit: 'Month',
  intervalCount: 1,
  endDate: null,
})
const amountText = ref('')
const submitted = ref(false)

const isCard = computed(() => form.kind === 'CreditCard')
const options = computed(() => recurringReferenceOptions(form.kind, props))
const kindOptions: RecurringRuleKind[] = ['Expense', 'Income', 'CreditCard']
const unitOptions = [{ value: 'Month', label: '月' }, { value: 'Week', label: '週' }]

/** 切換類型時清除不屬於新類型的欄位；收入不可標記訂閱。 */
watch(() => form.kind, kind => {
  if (kind === 'CreditCard') {
    form.paymentMethodId = null
    form.notes = null
  } else {
    form.cardId = null
  }
  if (kind === 'Income') form.isSubscription = false
  if (form.categoryId !== null && !options.value.categories.some(option => option.value === form.categoryId)) form.categoryId = null
})

/** 前端只擋明顯錯誤；參照與日期的最終判斷以伺服器為準。 */
const clientErrors = computed(() => {
  const errors: Record<string, string> = {}
  const amount = Number(amountText.value)
  if (!(amountText.value !== '' && amount > 0)) errors.amount = '金額必須大於零'
  if (!form.description.trim()) errors.description = '請填寫描述'
  if (!isCard.value && form.categoryId === null) errors.categoryId = '請選擇類別'
  if (isCard.value && form.cardId === null) errors.cardId = '請選擇信用卡'
  if (!form.startDate) errors.startDate = '請選擇起始日'
  if (!(Number.isInteger(form.intervalCount) && form.intervalCount >= 1 && form.intervalCount <= MAX_INTERVAL)) errors.intervalCount = `間隔必須為 1 至 ${MAX_INTERVAL} 的整數`
  if (form.endDate && form.startDate && form.endDate < form.startDate) errors.endDate = '截止日不可早於起始日'
  return errors
})

/** 送出後才顯示前端錯誤；伺服器錯誤優先呈現。 */
function fieldError(field: string): string | undefined {
  const server = props.serverErrors[field]
  if (server?.length) return server.join('；')
  return submitted.value ? clientErrors.value[field] : undefined
}

/** 把選單值轉回 ID；空字串代表不指定。 */
function toId(value: string): number | null {
  return value ? Number(value) : null
}

/** 通過前端檢查才送出；空白文字存為 null。 */
function handleSubmit(): void {
  submitted.value = true
  if (props.submitting || !props.referencesReady || Object.keys(clientErrors.value).length > 0) return
  emit('submit', {
    ...form,
    amount: Number(amountText.value),
    description: form.description.trim(),
    notes: isCard.value ? null : form.notes?.trim() || null,
    endDate: form.endDate || null,
  })
}
</script>

<template>
  <form class="space-y-4" novalidate @submit.prevent="handleSubmit">
    <fieldset class="min-w-0">
      <legend class="block text-sm font-medium text-text-primary mb-1">類型</legend>
      <div class="grid grid-cols-3 gap-1 rounded-lg bg-bg-raised px-1">
        <label
          v-for="kind in kindOptions"
          :key="kind"
          class="grid min-h-11 cursor-pointer py-1 rounded-md text-sm has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-focus-ring"
        >
          <input v-model="form.kind" type="radio" name="recurring-kind" class="sr-only" :value="kind" :disabled="submitting" />
          <span
            class="grid place-items-center rounded-md transition-colors"
            :class="form.kind === kind ? 'bg-bg-active font-medium text-text-primary shadow-sm' : 'text-text-secondary'"
          >{{ recurringKindLabels[kind] }}</span>
        </label>
      </div>
    </fieldset>

    <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <div>
        <label for="recurring-amount" class="block text-sm font-medium text-text-primary mb-1">每期金額</label>
        <Input id="recurring-amount" v-model="amountText" type="number" inputmode="decimal" step="0.01" :min="0" :disabled="submitting" :error="fieldError('amount')" />
      </div>
      <div>
        <label for="recurring-description" class="block text-sm font-medium text-text-primary mb-1">描述</label>
        <Input id="recurring-description" v-model="form.description" :disabled="submitting" :error="fieldError('description')" />
      </div>
      <div v-if="isCard">
        <label for="recurring-card" class="block text-sm font-medium text-text-primary mb-1">信用卡</label>
        <Select
          id="recurring-card"
          :model-value="form.cardId ?? ''"
          :options="options.creditCards"
          placeholder="請選擇信用卡"
          :disabled="submitting || !referencesReady"
          :error="fieldError('cardId')"
          @update:model-value="form.cardId = toId($event)"
        />
      </div>
      <div>
        <label for="recurring-category" class="block text-sm font-medium text-text-primary mb-1">{{ isCard ? '支出分類（選填）' : '類別' }}</label>
        <Select
          id="recurring-category"
          :model-value="form.categoryId ?? ''"
          :options="options.categories"
          :placeholder="isCard ? '未分類' : '請選擇類別'"
          :disabled="submitting || !referencesReady"
          :error="fieldError('categoryId')"
          @update:model-value="form.categoryId = toId($event)"
        />
      </div>
      <div v-if="!isCard">
        <label for="recurring-payment-method" class="block text-sm font-medium text-text-primary mb-1">支付方式</label>
        <Select
          id="recurring-payment-method"
          :model-value="form.paymentMethodId ?? ''"
          :options="options.paymentMethods"
          placeholder="不指定"
          :disabled="submitting || !referencesReady"
          :error="fieldError('paymentMethodId')"
          @update:model-value="form.paymentMethodId = toId($event)"
        />
      </div>
      <div v-if="!isCard" class="sm:col-span-2">
        <label for="recurring-notes" class="block text-sm font-medium text-text-primary mb-1">備註</label>
        <Input id="recurring-notes" :model-value="form.notes ?? ''" :disabled="submitting" :error="fieldError('notes')" @update:model-value="form.notes = $event" />
      </div>
      <div>
        <label for="recurring-start-date" class="block text-sm font-medium text-text-primary mb-1">起始日</label>
        <Input id="recurring-start-date" v-model="form.startDate" type="date" :disabled="submitting" :error="fieldError('startDate')" />
      </div>
      <div>
        <label for="recurring-end-date" class="block text-sm font-medium text-text-primary mb-1">截止日（選填，含當日）</label>
        <Input id="recurring-end-date" :model-value="form.endDate ?? ''" type="date" :disabled="submitting" :error="fieldError('endDate')" @update:model-value="form.endDate = $event || null" />
      </div>
      <div>
        <label for="recurring-interval-count" class="block text-sm font-medium text-text-primary mb-1">每隔</label>
        <Input
          id="recurring-interval-count"
          :model-value="form.intervalCount"
          type="number"
          step="1"
          :min="1"
          :max="MAX_INTERVAL"
          :disabled="submitting"
          :error="fieldError('intervalCount')"
          @update:model-value="form.intervalCount = Number($event)"
        />
      </div>
      <div>
        <label for="recurring-interval-unit" class="block text-sm font-medium text-text-primary mb-1">單位</label>
        <Select
          id="recurring-interval-unit"
          :model-value="form.intervalUnit"
          :options="unitOptions"
          :disabled="submitting"
          @update:model-value="form.intervalUnit = $event as RecurringIntervalUnit"
        />
      </div>
    </div>

    <p class="text-sm text-text-secondary">{{ describeCadence(form.intervalUnit, form.intervalCount || 1) }}；起日為月底時，短月以月底計，之後回到原日期。</p>

    <label v-if="form.kind !== 'Income'" class="flex min-h-11 items-center gap-2 text-sm text-text-primary">
      <input v-model="form.isSubscription" type="checkbox" class="size-4" :disabled="submitting" />
      標記為訂閱（列入訂閱清單與年度費用估算）
    </label>

    <p class="text-xs text-text-secondary">建立後只能修改金額與描述（隔天生效）；類型、節奏與參照須終止後另建。每期都要確認後才會記帳。</p>

    <div class="flex justify-end gap-3 pt-2">
      <Button type="button" variant="ghost" :disabled="submitting" @click="emit('cancel')">取消</Button>
      <Button type="submit" :loading="submitting" :disabled="!referencesReady">下一步</Button>
    </div>
  </form>
</template>
