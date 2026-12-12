<script setup lang="ts">
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { DropdownMenuContent, DropdownMenuItem, DropdownMenuPortal, DropdownMenuRoot, DropdownMenuTrigger } from 'radix-vue'
import { Plus } from '@lucide/vue'
import { quickEntryOptions, requestQuickEntry, type QuickEntryKind } from '../../composables/useQuickEntry'

const props = defineProps<{
  /** expanded：展開側欄；compact：精簡側欄只顯示圖示；bottom：手機底部導覽。 */
  variant: 'expanded' | 'compact' | 'bottom'
}>()

const router = useRouter()
const selectedKind = ref<QuickEntryKind | null>(null)

// 選取時只記下意圖，等選單完全關閉後才導覽，避免選單回焦與目的頁對話框搶焦點。
function select(kind: QuickEntryKind): void {
  selectedKind.value = kind
}

/**
 * 選單關閉後才處理：未選擇（Escape、點外部）時讓 radix 把焦點還給觸發鈕且不切換頁面；
 * 已選擇時取消回焦，交由目的頁開啟的新增表單接手焦點。
 */
function handleCloseAutoFocus(event: Event): void {
  const kind = selectedKind.value
  if (!kind) return
  event.preventDefault()
  selectedKind.value = null
  void requestQuickEntry(router, kind)
}
</script>

<template>
  <DropdownMenuRoot>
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
        class="z-50 min-w-44 rounded-xl border border-border-overlay bg-bg-card p-1 shadow-lg"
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
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
