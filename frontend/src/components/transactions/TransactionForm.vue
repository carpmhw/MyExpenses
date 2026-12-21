<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref, watch } from 'vue'
import type { Category, PaymentMethod, Transaction } from '../../types'
import Button from '../ui/Button.vue'
import Input from '../ui/Input.vue'
import Select from '../ui/Select.vue'
import {
  buildTransactionCommand,
  cloneTransactionForm,
  getTransactionActionLabel,
  isCreditCardPaymentMethod,
  normalizeTransactionForm,
  type TransactionFormCommand,
  type TransactionFormErrors,
  type TransactionFormOptions,
  type TransactionFormValues,
  type TransactionSubmitIntent,
  type TransactionType,
} from '../../utils/transactionForm'
import { formatMoney } from '../../utils/format'
import { pickShortcuts, recentTransactionSelections } from '../../composables/useTransactionShortcuts'

const props = withDefaults(defineProps<{
  initialValue: TransactionFormValues
  categories: Category[]
  paymentMethods: PaymentMethod[]
  editing?: Transaction | null
  submitting?: boolean
  disabled?: boolean
  referenceDataReady?: boolean
  referenceDataError?: string | null
  submissionError?: string | null
  submissionNotice?: string | null
  submissionUncertain?: boolean
  /** 草稿建立時需要使用者注意的事項，例如複製時失效而被清空的選項。 */
  draftNotices?: string[]
  /** 上一筆已確認寫入的提示；連續新增時顯示在新草稿上方。 */
  successNotice?: string | null
  /** 結果不明的新增已帶冪等鍵，可用原內容與原鍵安全重送。 */
  canRetrySubmission?: boolean
}>(), {
  editing: null,
  submitting: false,
  disabled: false,
  referenceDataReady: true,
  referenceDataError: null,
  submissionError: null,
  submissionNotice: null,
  submissionUncertain: false,
  draftNotices: () => [],
  successNotice: null,
  canRetrySubmission: false,
})

const emit = defineEmits<{
  submit: [command: TransactionFormCommand, intent: TransactionSubmitIntent]
  cancel: []
  retryReferenceData: []
  refreshTransactions: []
  retrySubmission: []
  saveTemplate: [values: TransactionFormValues]
}>()

const form = reactive<TransactionFormValues>(cloneTransactionForm(props.initialValue))
const touched = reactive<Record<string, boolean>>({})
const submitted = ref(false)
// 使用者明確選過（含清空）的欄位；延遲到達的預設值不得覆蓋這些決定。
const manualSelections = reactive({ category: false, payment: false })
// 使用者是否實際改過草稿；程式套用的預設或範本不算，供父層決定取代草稿前是否需確認。
const dirty = ref(false)
// 新增時空白備註收合以縮短表單；複製或編輯帶有備註時必須展開，避免隱藏會被送出的內容。
const notesExpanded = ref(Boolean(props.initialValue.notes) || Boolean(props.editing))
const formElement = ref<HTMLFormElement | null>(null)
const errorSummary = ref<HTMLElement | null>(null)
const submissionErrorElement = ref<HTMLElement | null>(null)
const submissionNoticeElement = ref<HTMLElement | null>(null)

const context = computed<TransactionFormOptions>(() => ({
  categories: props.categories,
  paymentMethods: props.paymentMethods,
  editing: props.editing,
}))

const allErrors = computed<TransactionFormErrors>(() => buildTransactionCommand(form, context.value).errors)
const displayedErrors = computed<TransactionFormErrors>(() => {
  if (submitted.value) return allErrors.value
  return Object.fromEntries(Object.entries(allErrors.value).filter(([field]) => touched[field]))
})
const categoryOptions = computed(() => props.categories
  .filter(category => category.type === form.type)
  .map(category => ({ value: category.id, label: category.name })))
const paymentMethodOptions = computed(() => props.paymentMethods
  .filter(paymentMethod => !isCreditCardPaymentMethod(paymentMethod))
  .map(paymentMethod => ({ value: paymentMethod.id, label: paymentMethod.name })))
const categoryShortcuts = computed(() => pickShortcuts(categoryOptions.value, recentTransactionSelections.categoryIds))
const paymentShortcuts = computed(() => pickShortcuts(paymentMethodOptions.value, recentTransactionSelections.paymentMethodIds))
const selectedPaymentMethod = computed(() => props.paymentMethods.find(item => item.id === form.paymentMethodId))
const isHistoricalCreditCard = computed(() => Boolean(
  props.editing && isCreditCardPaymentMethod(props.editing.paymentMethod ?? selectedPaymentMethod.value),
))
const historicalPaymentMethodLabel = computed(() => isHistoricalCreditCard.value ? '信用卡' : (props.editing?.paymentMethod?.name ?? selectedPaymentMethod.value?.name ?? '信用卡'))
const referenceDataReady = computed(() => props.referenceDataReady)
const referenceError = computed(() => props.referenceDataError)
const fieldsDisabled = computed(() => props.submitting || props.submissionUncertain)
const canSubmit = computed(() => !props.submitting && !props.disabled && referenceDataReady.value && !referenceError.value && !props.submissionUncertain)
const actionLabel = computed(() => getTransactionActionLabel(form, Boolean(props.editing)))
const commandPreview = computed(() => {
  const result = buildTransactionCommand(form, context.value)
  if (!result.command) return null
  if (result.command.kind === 'update') return `將更新 ${form.date} 的 ${formatMoney(form.amount)} 交易。`
  return `將於 ${form.date} 建立 ${form.type === 'Income' ? '收入' : '支出'} ${formatMoney(form.amount)}。`
})

// 將目前表單狀態同步到仍然相容的網域值。
function synchronizeDomainState(): void {
  const normalized = normalizeTransactionForm(form, context.value)
  Object.assign(form, normalized)
}

// 根據表單互動狀態回傳應該顯示的欄位錯誤。
function fieldError(field: string): string | undefined {
  return displayedErrors.value[field]
}

// 記錄欄位已被使用者操作，以延遲顯示驗證訊息。
function touch(field: string): void {
  touched[field] = true
}

/**
 * 欄位以 DOM 順序呈現而非 CSS 重排，讓視覺、閱讀與鍵盤順序一致：
 * 新增以金額開始（記帳時最先知道的是金額），編輯沿用日期優先以利核對既有紀錄。
 */
type FieldKey = 'amount' | 'type' | 'description' | 'category' | 'payment' | 'date' | 'notes'
const fieldOrder = computed<FieldKey[]>(() => props.editing
  ? ['date', 'type', 'amount', 'category', 'description', 'payment', 'notes']
  : ['amount', 'type', 'description', 'category', 'payment', 'date', 'notes'])
const typeOptions = [{ value: 'Expense', label: '支出' }, { value: 'Income', label: '收入' }] as const

const fieldIds: Record<string, string> = {
  amount: 'transaction-amount',
  description: 'transaction-description',
  categoryId: 'transaction-category',
  paymentMethodId: 'transaction-payment-method',
  date: 'transaction-date',
}
const fieldErrorKeys: Record<FieldKey, string> = {
  amount: 'amount', type: 'type', description: 'description', category: 'categoryId', payment: 'paymentMethodId', date: 'date', notes: 'notes',
}
// 錯誤摘要依畫面欄位順序列出，每項可直接把焦點帶到對應欄位。
const orderedErrors = computed(() => fieldOrder.value
  .map(field => fieldErrorKeys[field])
  .filter(key => displayedErrors.value[key] && fieldIds[key])
  .map(key => ({ id: fieldIds[key], message: displayedErrors.value[key] })))

// 使用者選擇或清空類別；記錄為手動決定，之後不再自動套用預設。
function chooseCategory(id: number | null): void {
  manualSelections.category = true
  dirty.value = true
  form.categoryId = id
}

// 使用者選擇或清空支付方式；記錄為手動決定。
function choosePayment(id: number | null): void {
  manualSelections.payment = true
  dirty.value = true
  form.paymentMethodId = id
}

// 展開或收合備註；展開時把焦點移入輸入框，讓鍵盤使用者直接輸入。
function toggleNotes(): void {
  notesExpanded.value = !notesExpanded.value
  if (notesExpanded.value) focusField('transaction-notes')
}

// 將收支切換鈕的值寫回交易類型網域值。
function setTransactionType(value: TransactionType): void {
  form.type = value
}

// 依 id 聚焦表單內的欄位；欄位由 v-for 依模式產生，因此不逐一綁定 ref。
function focusField(id: string): void {
  nextTick(() => formElement.value?.querySelector<HTMLElement>(`#${id}`)?.focus())
}

// 將焦點移到錯誤摘要，讓鍵盤與輔助技術立即知道送出失敗原因。
function focusErrorSummary(): void {
  nextTick(() => errorSummary.value?.focus())
}

// 開啟表單後依模式聚焦首欄：新增為金額、編輯為日期。
function focusFirstField(): void {
  focusField(props.editing ? 'transaction-date' : 'transaction-amount')
}

// 將伺服器結果焦點移到表單內的可讀回饋區塊。
function focusSubmissionFeedback(): void {
  nextTick(() => (submissionErrorElement.value ?? submissionNoticeElement.value)?.focus())
}

// 處理表單送出並只發出已通過網域驗證的命令；兩個送出動作共用同一驗證與父層送出鎖。
function handleSubmit(intent: TransactionSubmitIntent = 'close'): void {
  if (props.submitting || props.submissionUncertain) return
  submitted.value = true
  synchronizeDomainState()
  const result = buildTransactionCommand(form, context.value)
  if (!referenceDataReady.value || referenceError.value || Object.keys(result.errors).length > 0 || !result.command) {
    focusErrorSummary()
    return
  }
  emit('submit', result.command, intent)
}

// 以新的父層初始值重置表單與延遲驗證狀態。
function resetFromProps(values: TransactionFormValues): void {
  Object.assign(form, cloneTransactionForm(values))
  Object.keys(touched).forEach(field => delete touched[field])
  submitted.value = false
  manualSelections.category = false
  manualSelections.payment = false
  dirty.value = false
  notesExpanded.value = Boolean(values.notes) || Boolean(props.editing)
  synchronizeDomainState()
  focusFirstField()
}

watch(
  () => [form.type, form.categoryId, form.paymentMethodId],
  synchronizeDomainState,
  { flush: 'sync' },
)

watch(() => props.initialValue, resetFromProps, { deep: true })

// 參考資料晚於表單到達時補上預設類別；僅限新增、尚未手動選擇、目前為空，且先前根本沒有相容類別可選。
// 最後一項避免複製草稿刻意清空的失效類別在參考資料重新整理時被默默填回。
watch(() => props.categories, (_, previous) => {
  if (props.editing || manualSelections.category || form.categoryId !== null) return
  if (previous?.some(category => category.type === form.type)) return
  form.categoryId = props.categories.find(category => category.type === form.type)?.id ?? null
})
watch(
  () => [props.submissionError, props.submissionNotice],
  ([error, notice], previous) => {
    if ((error && error !== previous[0]) || (notice && notice !== previous[1])) focusSubmissionFeedback()
  },
)

onMounted(focusFirstField)

/** 以目前畫面上的值另存範本；先同步相容性，避免保存已被清除的選項。 */
function requestSaveTemplate(): void {
  synchronizeDomainState()
  emit('saveTemplate', cloneTransactionForm(form))
}

defineExpose({ isDirty: () => dirty.value })
</script>

<template>
  <form ref="formElement" class="space-y-4" novalidate @submit.prevent="handleSubmit('close')" @input="dirty = true">
    <div
      v-if="submitted && (Object.keys(displayedErrors).length > 0 || !referenceDataReady || referenceError)"
      ref="errorSummary"
      tabindex="-1"
      role="alert"
      class="rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text focus:outline-none focus:ring-2 focus:ring-focus-ring"
    >
      <p>請修正表單中的錯誤後再送出。</p>
      <ul v-if="orderedErrors.length > 0" class="mt-1 list-disc pl-5">
        <li v-for="error in orderedErrors" :key="error.id">
          <button type="button" class="underline underline-offset-2 cursor-pointer" @click="focusField(error.id)">{{ error.message }}</button>
        </li>
      </ul>
    </div>

    <div v-if="referenceError" role="alert" class="flex items-center justify-between gap-3 rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
      <span>{{ referenceError }}</span>
      <Button type="button" variant="ghost" @click="emit('retryReferenceData')">重試</Button>
    </div>

    <div v-if="submissionError" ref="submissionErrorElement" role="alert" tabindex="-1" class="rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text focus:outline-none focus:ring-2 focus:ring-focus-ring">
      {{ submissionError }}
    </div>
    <div v-if="submissionNotice" ref="submissionNoticeElement" role="status" aria-live="polite" tabindex="-1" class="flex items-center justify-between gap-3 rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text focus:outline-none focus:ring-2 focus:ring-focus-ring">
      <span>{{ submissionNotice }}</span>
      <div class="flex shrink-0 flex-wrap justify-end gap-2">
        <Button v-if="canRetrySubmission" type="button" variant="ghost" :disabled="props.submitting" @click="emit('retrySubmission')">以原內容重試</Button>
        <Button type="button" variant="ghost" @click="emit('refreshTransactions')">重新整理交易列表</Button>
      </div>
    </div>

    <div v-if="successNotice" role="status" aria-live="polite" class="rounded-lg border border-color-income-text/40 bg-color-income-bg px-3 py-2 text-sm text-color-income-text">
      {{ successNotice }}
    </div>

    <div v-if="draftNotices.length > 0" role="status" class="rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
      <p v-for="notice in draftNotices" :key="notice">{{ notice }}</p>
    </div>

    <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <template v-for="field in fieldOrder" :key="field">
        <div v-if="field === 'amount'">
          <label for="transaction-amount" class="block text-sm font-medium text-text-primary mb-1">金額</label>
          <Input
            id="transaction-amount"
            :model-value="form.amount || ''"
            type="number"
            inputmode="decimal"
            step="0.01"
            :min="0"
            :disabled="fieldsDisabled"
            :error="fieldError('amount')"
            @update:model-value="form.amount = Number($event) || 0"
            @blur="touch('amount')"
          />
        </div>

        <fieldset v-else-if="field === 'type'" class="min-w-0">
          <legend class="block text-sm font-medium text-text-primary mb-1">交易類型</legend>
          <div class="grid grid-cols-2 gap-1 rounded-lg bg-bg-raised px-1">
            <label
              v-for="option in typeOptions"
              :key="option.value"
              :class="[
                'grid min-h-11 py-1 rounded-md text-sm has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-focus-ring',
                fieldsDisabled || isHistoricalCreditCard ? 'cursor-not-allowed opacity-60' : 'cursor-pointer',
              ]"
            >
              <input
                :id="`transaction-type-${option.value === 'Income' ? 'income' : 'expense'}`"
                type="radio"
                name="transaction-type"
                class="sr-only"
                :value="option.value"
                :checked="form.type === option.value"
                :disabled="fieldsDisabled || isHistoricalCreditCard"
                @change="setTransactionType(option.value)"
              />
              <span
                class="grid place-items-center rounded-md transition-colors"
                :class="form.type === option.value ? 'bg-bg-active font-medium text-text-primary shadow-sm' : 'text-text-secondary'"
              >{{ option.label }}</span>
            </label>
          </div>
        </fieldset>

        <div v-else-if="field === 'description'" class="sm:col-span-2">
          <label for="transaction-description" class="block text-sm font-medium text-text-primary mb-1">項目</label>
          <Input
            id="transaction-description"
            v-model="form.description"
            placeholder="例如：早餐店鐵板麵"
            :disabled="fieldsDisabled"
            :error="fieldError('description')"
            @blur="touch('description')"
          />
        </div>

        <div v-else-if="field === 'category'" :class="editing ? '' : 'sm:col-span-2'">
          <label for="transaction-category" class="block text-sm font-medium text-text-primary mb-1">類別</label>
          <Select
            id="transaction-category"
            :model-value="form.categoryId ?? ''"
            :options="categoryOptions"
            placeholder="選擇類別"
            :error="fieldError('categoryId')"
            :disabled="fieldsDisabled"
            @update:model-value="chooseCategory(Number($event) || null)"
            @blur="touch('categoryId')"
          />
          <div v-if="!editing && categoryShortcuts.length > 0" role="group" aria-label="常用類別" class="mt-2 flex flex-wrap gap-2">
            <button
              v-for="option in categoryShortcuts"
              :key="option.value"
              type="button"
              :aria-pressed="form.categoryId === option.value"
              :disabled="fieldsDisabled"
              :class="[
                'min-h-11 rounded-full border px-3 text-sm transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring disabled:cursor-not-allowed disabled:opacity-50',
                form.categoryId === option.value ? 'border-accent-primary bg-bg-active font-medium text-text-primary' : 'border-border-strong text-text-secondary hover:text-text-primary',
              ]"
              @click="chooseCategory(option.value)"
            >{{ option.label }}</button>
          </div>
        </div>

        <div v-else-if="field === 'payment'" class="sm:col-span-2">
          <label for="transaction-payment-method" class="block text-sm font-medium text-text-primary mb-1">支付方式</label>
          <Select
            v-if="!isHistoricalCreditCard"
            id="transaction-payment-method"
            :model-value="form.paymentMethodId ?? ''"
            :options="paymentMethodOptions"
            placeholder="選擇支付方式"
            :error="fieldError('paymentMethodId')"
            :disabled="fieldsDisabled || !referenceDataReady || Boolean(referenceError)"
            @update:model-value="choosePayment($event ? Number($event) : null)"
            @blur="touch('paymentMethodId')"
          />
          <Input
            v-else
            id="transaction-payment-method"
            :model-value="historicalPaymentMethodLabel"
            readonly
            aria-readonly="true"
            :disabled="fieldsDisabled"
          />
          <div v-if="!editing && !isHistoricalCreditCard && paymentShortcuts.length > 0" role="group" aria-label="常用支付方式" class="mt-2 flex flex-wrap gap-2">
            <button
              v-for="option in paymentShortcuts"
              :key="option.value"
              type="button"
              :aria-pressed="form.paymentMethodId === option.value"
              :disabled="fieldsDisabled || !referenceDataReady || Boolean(referenceError)"
              :class="[
                'min-h-11 rounded-full border px-3 text-sm transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring disabled:cursor-not-allowed disabled:opacity-50',
                form.paymentMethodId === option.value ? 'border-accent-primary bg-bg-active font-medium text-text-primary' : 'border-border-strong text-text-secondary hover:text-text-primary',
              ]"
              @click="choosePayment(option.value)"
            >{{ option.label }}</button>
          </div>
          <p v-if="isHistoricalCreditCard" class="mt-2 rounded-lg bg-bg-raised px-3 py-2 text-xs text-text-secondary">
            信用卡付款時程請至「信用卡交易」調整。
          </p>
        </div>

        <div v-else-if="field === 'date'">
          <label for="transaction-date" class="block text-sm font-medium text-text-primary mb-1">交易日期</label>
          <Input
            id="transaction-date"
            v-model="form.date"
            type="date"
            :disabled="fieldsDisabled"
            :error="fieldError('date')"
            @blur="touch('date')"
          />
        </div>

        <div v-else-if="field === 'notes'" class="sm:col-span-2">
          <button
            v-if="!editing"
            type="button"
            aria-controls="transaction-notes-panel"
            :aria-expanded="notesExpanded"
            class="inline-flex min-h-11 items-center gap-1 rounded-lg text-sm font-medium text-accent-primary cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
            @click="toggleNotes"
          >{{ notesExpanded ? '收合備註' : '新增備註' }}</button>
          <div v-if="notesExpanded" id="transaction-notes-panel">
            <label for="transaction-notes" :class="['block text-sm font-medium text-text-primary mb-1', editing ? '' : 'sr-only']">備註</label>
            <Input id="transaction-notes" v-model="form.notes" placeholder="備註說明" :disabled="fieldsDisabled" @blur="touch('notes')" />
          </div>
        </div>
      </template>
    </div>

    <div v-if="commandPreview" role="status" aria-live="polite" class="rounded-lg border border-color-income-text/40 bg-color-income-bg px-3 py-2 text-sm text-color-income-text">
      {{ commandPreview }}
    </div>

    <div class="flex flex-col-reverse gap-3 pt-2 sm:flex-row sm:justify-end">
      <Button type="button" variant="ghost" class="min-h-11 sm:mr-auto" :disabled="props.submitting" @click="requestSaveTemplate">另存為範本</Button>
      <Button type="button" variant="ghost" class="min-h-11" :disabled="props.submitting" @click="emit('cancel')">取消</Button>
      <Button
        v-if="!editing"
        type="button"
        variant="ghost"
        class="min-h-11 w-full sm:w-auto"
        :disabled="!canSubmit"
        @click="handleSubmit('continue')"
      >儲存並繼續</Button>
      <Button type="submit" class="min-h-11 w-full sm:w-auto" :loading="props.submitting" :disabled="!canSubmit">{{ actionLabel }}</Button>
    </div>
  </form>
</template>
