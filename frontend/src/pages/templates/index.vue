<script setup lang="ts">
import { computed, inject, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError, api } from '../../api'
import type { TransactionTemplate, TransactionTemplateRequest } from '../../types'
import Button from '../../components/ui/Button.vue'
import Card from '../../components/ui/Card.vue'
import ConfirmDialog from '../../components/ui/ConfirmDialog.vue'
import Modal from '../../components/ui/Modal.vue'
import QueryState from '../../components/ui/QueryState.vue'
import TransactionTemplateForm from '../../components/transactions/TransactionTemplateForm.vue'
import { useAsyncMutation } from '../../composables/useAsyncMutation'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { guardAmountEdit, useAmountEditorLock } from '../../composables/usePrivacyMode'
import { requestQuickEntry, templateQuickEntryKind } from '../../composables/useQuickEntry'
import { formatMoney } from '../../utils/format'
import { templateKindLabels } from '../../utils/transactionTemplate'

const toast = inject<{ success: (m: string) => void; error: (m: string) => void }>('toast')!
const router = useRouter()

const templates = useAsyncQuery({
  key: () => ['transaction-templates'],
  query: ({ signal }) => api.transactionTemplates.list({ signal }),
  isEmpty: items => items.length === 0,
})

// 編輯範本需要的參照清單；失敗時仍可瀏覽與刪除範本，只有編輯需重試。
const references = useAsyncQuery({
  key: () => ['template-references'],
  query: async ({ signal }) => {
    const [categories, paymentMethods, creditCards] = await Promise.all([
      api.categories.list({ pageSize: 999 }, { signal }),
      api.paymentMethods.list({ pageSize: 999 }, { signal }),
      api.creditCards.list({ pageSize: 100 }, { signal }),
    ])
    return { categories: categories.items, paymentMethods: paymentMethods.items, creditCards: creditCards.items }
  },
})

const editorOpen = ref(false)
useAmountEditorLock(editorOpen)
const editing = ref<TransactionTemplate | null>(null)
const editorKey = ref(0)
// 確認對話框會先送出關閉再送出確認，因此刪除目標與開關狀態分開保存。
const deleting = ref<TransactionTemplate | null>(null)
const deleteOpen = ref(false)

type SaveInput = { id: number | null; data: TransactionTemplateRequest }
const saveMutation = useAsyncMutation<SaveInput, TransactionTemplate>({
  mutate: input => input.id === null ? api.transactionTemplates.create(input.data) : api.transactionTemplates.update(input.id, input.data),
})
const deleteMutation = useAsyncMutation<number, void>({
  mutate: id => api.transactionTemplates.delete(id),
})
const saving = computed(() => saveMutation.status.value === 'submitting')
const serverErrors = computed(() => saveMutation.error.value instanceof ApiError ? saveMutation.error.value.fieldErrors : {})
const saveErrorMessage = computed(() => {
  const error = saveMutation.error.value
  if (!error) return null
  if (error instanceof ApiError && Object.keys(error.fieldErrors).length > 0) return '請修正標示的欄位後再儲存。'
  return error instanceof ApiError ? error.userMessage : '範本儲存失敗，請重試。'
})

const referenceLabels = { category: '類別', paymentMethod: '支付方式', card: '信用卡' } as const

/** 列出範本已失效的參照名稱，讓使用者知道套用後需要處理哪些欄位。 */
function invalidReferences(template: TransactionTemplate): string[] {
  return (Object.keys(referenceLabels) as (keyof typeof referenceLabels)[])
    .filter(key => template.references[key] === 'Invalid')
    .map(key => referenceLabels[key])
}

/** 範本摘要；金額經 formatMoney 顯示，金額遮蔽時一併隱藏。 */
function templateSummary(template: TransactionTemplate): string {
  const parts = [template.amount === null ? '未指定金額' : formatMoney(template.amount)]
  if (template.kind === 'CreditCard' && template.periods) parts.push(`${template.periods} 期`)
  if (template.description) parts.push(template.description)
  return parts.join(' · ')
}

/** 開啟新增或修改；含金額欄位，金額遮蔽時不可開啟。 */
function openEditor(template: TransactionTemplate | null): void {
  if (!guardAmountEdit(toast.error)) return
  editing.value = template
  saveMutation.reset()
  editorKey.value += 1
  editorOpen.value = true
  if (references.status.value === 'error' || references.status.value === 'stale') void references.retry()
}

/** 儲存範本；只寫入範本表，成功後重新讀取列表。 */
async function save(data: TransactionTemplateRequest): Promise<void> {
  try {
    await saveMutation.submit({ id: editing.value?.id ?? null, data })
  } catch {
    return
  }
  editorOpen.value = false
  toast.success(editing.value ? '範本已更新' : '範本已新增')
  await templates.refresh()
}

/** 確認刪除；只刪除範本，既有交易與刷卡紀錄不受影響。 */
async function doDelete(): Promise<void> {
  const target = deleting.value
  if (!target) return
  try {
    await deleteMutation.submit(target.id)
  } catch (error) {
    toast.error(error instanceof ApiError ? error.userMessage : '範本刪除失敗，請重試。')
    return
  }
  deleteOpen.value = false
  deleting.value = null
  toast.success('範本已刪除，既有交易不受影響')
  await templates.refresh()
}

/** 開啟刪除確認。 */
function confirmDelete(template: TransactionTemplate): void {
  deleting.value = template
  deleteOpen.value = true
}

/** 以範本開啟對應的新增草稿；內容透過記憶體意圖傳遞，不放入網址。 */
function apply(template: TransactionTemplate): void {
  void requestQuickEntry(router, templateQuickEntryKind(template), template)
}

/** 送出期間不允許關閉，避免遺失結果。 */
function handleEditorOpenChange(open: boolean): void {
  if (!open && saving.value) return
  editorOpen.value = open
}
</script>

<template>
  <div class="p-4 lg:p-6">
    <div class="flex items-center justify-between gap-3 mb-4 md:mb-6">
      <div class="min-w-0">
        <h1 class="text-2xl font-bold text-text-primary">常用範本</h1>
        <p class="hidden text-xs text-text-secondary mt-1 md:block">保存常用的收支與刷卡內容，從快速新增一鍵帶入 · Templates</p>
      </div>
      <Button class="shrink-0" @click="openEditor(null)">+ 新增範本</Button>
    </div>

    <Card class="max-md:p-3">
      <section aria-label="範本列表" :aria-busy="templates.status.value === 'loading' ? 'true' : undefined">
        <QueryState
          :status="templates.status.value"
          error-message="範本載入失敗，請重試。"
          empty-message="尚無範本。可在新增交易時按「另存為範本」，或按右上角新增。"
          :last-success-at="templates.lastSuccessAt.value"
          :retry="templates.retry"
        >
          <ul class="divide-y divide-border-default">
            <li v-for="template in templates.data.value ?? []" :key="template.id" class="flex flex-col gap-2 py-3 sm:flex-row sm:items-center">
              <div class="min-w-0 flex-1">
                <p class="flex flex-wrap items-center gap-2">
                  <span class="font-medium text-text-primary wrap-anywhere">{{ template.name }}</span>
                  <span class="inline-flex items-center rounded-md bg-bg-raised px-2 py-0.5 text-xs text-text-secondary">{{ templateKindLabels[template.kind] }}</span>
                </p>
                <p class="text-sm text-text-secondary tabular-nums wrap-anywhere">{{ templateSummary(template) }}</p>
                <p v-if="invalidReferences(template).length > 0" class="text-xs text-color-warning-text">
                  需處理：{{ invalidReferences(template).join('、') }}已失效，套用時須重新選擇
                </p>
              </div>
              <div class="-mr-2 flex shrink-0 items-center gap-1">
                <Button variant="ghost" class="min-h-11" :aria-label="`套用 ${template.name}`" @click="apply(template)">套用</Button>
                <Button variant="ghost" class="min-h-11" :aria-label="`編輯 ${template.name}`" @click="openEditor(template)">編輯</Button>
                <Button variant="ghost" class="min-h-11 text-color-expense-text" :aria-label="`刪除 ${template.name}`" @click="confirmDelete(template)">刪除</Button>
              </div>
            </li>
          </ul>
        </QueryState>
      </section>
    </Card>

    <Modal
      :open="editorOpen"
      :title="editing ? '編輯範本' : '新增範本'"
      description="設定範本名稱、類型與要帶入的欄位"
      size="lg"
      mobile-full-screen
      :close-disabled="saving"
      @update:open="handleEditorOpenChange"
    >
      <div v-if="references.status.value === 'error' || references.status.value === 'stale'" role="alert" class="mb-4 flex items-center justify-between gap-3 rounded-lg border border-color-warning-text/40 bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
        <span>類別、支付方式或信用卡資料載入失敗，請重試。</span>
        <Button type="button" variant="ghost" @click="references.retry">重試</Button>
      </div>
      <p v-if="saveErrorMessage" role="alert" class="mb-4 rounded-lg border border-color-expense-text/40 bg-color-expense-bg px-3 py-2 text-sm text-color-expense-text">
        {{ saveErrorMessage }}
      </p>
      <TransactionTemplateForm
        v-if="editorOpen"
        :key="editorKey"
        :template="editing"
        :categories="references.data.value?.categories ?? []"
        :payment-methods="references.data.value?.paymentMethods ?? []"
        :credit-cards="references.data.value?.creditCards ?? []"
        :references-ready="references.data.value !== undefined"
        :submitting="saving"
        :server-errors="serverErrors"
        @submit="save"
        @cancel="handleEditorOpenChange(false)"
      />
    </Modal>

    <ConfirmDialog
      :open="deleteOpen"
      title="刪除範本"
      :description="`確定要刪除範本「${deleting?.name ?? ''}」嗎？只會刪除範本，既有交易不受影響。`"
      variant="danger"
      @update:open="deleteOpen = $event"
      @confirm="doDelete"
    />
  </div>
</template>
