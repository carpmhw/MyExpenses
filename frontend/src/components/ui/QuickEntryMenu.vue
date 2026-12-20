<script setup lang="ts">
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuPortal, DropdownMenuRoot, DropdownMenuSeparator, DropdownMenuTrigger } from 'radix-vue'
import { Plus } from '@lucide/vue'
import { api } from '../../api'
import type { TransactionTemplate } from '../../types'
import { useAsyncQuery } from '../../composables/useAsyncQuery'
import { quickEntryOptions, requestQuickEntry, templateQuickEntryKind, type QuickEntryKind } from '../../composables/useQuickEntry'
import { templateKindLabels, templateNeedsAttention } from '../../utils/transactionTemplate'

const props = defineProps<{
  /** expanded：展開側欄；compact：精簡側欄只顯示圖示；bottom：手機底部導覽。 */
  variant: 'expanded' | 'compact' | 'bottom'
}>()

const router = useRouter()
type MenuSelection = { kind: QuickEntryKind; template: TransactionTemplate | null } | 'manage'
const selected = ref<MenuSelection | null>(null)

// 範本只在選單開啟時讀取，不在殼層常駐快取，登出後不會殘留金額或備註。
const templates = useAsyncQuery({
  key: () => ['quick-entry-templates'],
  query: ({ signal }) => api.transactionTemplates.list({ signal }),
  immediate: false,
})

/** 每次開啟選單都重新讀取，讓其他裝置新增或修改的範本立即可用。 */
function handleOpenChange(open: boolean): void {
  if (open) void templates.refresh()
}

// 選取時只記下意圖，等選單完全關閉後才導覽，避免選單回焦與目的頁對話框搶焦點。
function select(kind: QuickEntryKind, template: TransactionTemplate | null = null): void {
  selected.value = { kind, template }
}

/** 讀取失敗時保持選單開啟並重試，讓使用者不必重新找入口。 */
function retryTemplates(event: Event): void {
  event.preventDefault()
  void templates.retry()
}

/**
 * 選單關閉後才處理：未選擇（Escape、點外部）時讓 radix 把焦點還給觸發鈕且不切換頁面；
 * 已選擇時取消回焦，交由目的頁開啟的新增表單接手焦點。
 */
function handleCloseAutoFocus(event: Event): void {
  const selection = selected.value
  if (!selection) return
  event.preventDefault()
  selected.value = null
  if (selection === 'manage') void router.push('/templates')
  else void requestQuickEntry(router, selection.kind, selection.template)
}
</script>

<template>
  <DropdownMenuRoot @update:open="handleOpenChange">
    <DropdownMenuTrigger
      aria-label="快速新增"
      :class="[
        'cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring',
        props.variant === 'bottom'
          ? 'flex min-h-14 w-full flex-col items-center justify-center gap-0.5 rounded-lg text-xs font-medium text-accent-primary'
          : props.variant === 'compact'
            ? 'flex min-h-11 w-full items-center justify-center rounded-lg bg-accent-primary text-text-on-accent hover:bg-accent-primary-hover'
            : 'flex min-h-11 w-full items-center gap-3 rounded-lg bg-accent-primary px-3 text-sm font-medium text-text-on-accent hover:bg-accent-primary-hover',
      ]"
    >
      <Plus :class="props.variant === 'bottom' ? 'h-5 w-5' : 'h-[18px] w-[18px] shrink-0'" />
      <span v-if="props.variant === 'bottom'">新增</span>
      <span v-else-if="props.variant === 'expanded'">快速新增</span>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        :side="props.variant === 'bottom' ? 'top' : 'right'"
        :side-offset="8"
        align="start"
        class="z-50 max-h-[70dvh] min-w-44 max-w-72 overflow-y-auto rounded-xl border border-border-overlay bg-bg-card p-1 shadow-lg"
        @close-auto-focus="handleCloseAutoFocus"
      >
        <DropdownMenuItem
          v-for="option in quickEntryOptions"
          :key="option.kind"
          class="flex min-h-11 cursor-pointer items-center rounded-lg px-3 text-sm text-text-primary outline-none data-[highlighted]:bg-bg-raised"
          @select="select(option.kind)"
        >
          {{ option.label }}
        </DropdownMenuItem>
        <DropdownMenuSeparator class="my-1 h-px bg-border-default" />
        <DropdownMenuLabel class="px-3 py-1.5 text-xs font-medium text-text-tertiary">常用範本</DropdownMenuLabel>
        <DropdownMenuItem
          v-if="templates.status.value === 'loading'"
          disabled
          class="flex min-h-11 items-center px-3 text-sm text-text-tertiary outline-none"
        >載入範本中…</DropdownMenuItem>
        <DropdownMenuItem
          v-else-if="templates.status.value === 'error'"
          class="flex min-h-11 cursor-pointer items-center rounded-lg px-3 text-sm text-color-expense-text outline-none data-[highlighted]:bg-bg-raised"
          @select="retryTemplates"
        >範本載入失敗，重試</DropdownMenuItem>
        <DropdownMenuItem
          v-for="template in templates.data.value ?? []"
          :key="template.id"
          class="flex min-h-11 cursor-pointer flex-col items-start justify-center rounded-lg px-3 py-1 text-sm text-text-primary outline-none data-[highlighted]:bg-bg-raised"
          @select="select(templateQuickEntryKind(template), template)"
        >
          <span class="w-full truncate">{{ template.name }}</span>
          <span class="text-xs text-text-secondary">
            {{ templateKindLabels[template.kind] }}<template v-if="templateNeedsAttention(template)"> · 需處理</template>
          </span>
        </DropdownMenuItem>
        <DropdownMenuItem
          class="flex min-h-11 cursor-pointer items-center rounded-lg px-3 text-sm text-accent-primary outline-none data-[highlighted]:bg-bg-raised"
          @select="selected = 'manage'"
        >管理範本</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
