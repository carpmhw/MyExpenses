<script setup lang="ts">
import { inject, ref } from 'vue'
import { Eye, EyeOff, Menu, Moon, Sun } from '@lucide/vue'
import { PRIVACY_TOGGLE_BLOCKED_MESSAGE, amountsHidden, toggleAmountsHidden } from '../../composables/usePrivacyMode'

defineProps<{
  onMenuClick: () => void
  /** 抽屜是否開啟，讓選單按鈕對讀屏回報展開狀態。 */
  menuExpanded?: boolean
}>()

const darkMode = inject<{ isDark: { value: boolean }; toggle: () => void }>('darkMode')!
const menuButton = ref<HTMLButtonElement | null>(null)
const toast = inject<{ info: (message: string) => void } | null>('toast', null)

/** 切換金額遮蔽；含金額的編輯進行中時拒絕並提示。 */
function handlePrivacyToggle(): void {
  if (toggleAmountsHidden() === 'blocked-by-editor') toast?.info(PRIVACY_TOGGLE_BLOCKED_MESSAGE)
}

/** 讓 MainLayout 在抽屜真正關閉後把焦點還給觸發鈕；滑鼠點擊在部分瀏覽器不會先聚焦按鈕，因此不依賴 activeElement。 */
function focusMenuButton(): void {
  menuButton.value?.focus()
}

defineExpose({ focusMenuButton })
</script>

<template>
  <header class="flex flex-col items-center pt-2 pb-[max(0.5rem,env(safe-area-inset-bottom))] w-12 bg-bg-sidebar text-text-on-dark shrink-0 lg:hidden">
    <button
      ref="menuButton"
      type="button"
      aria-label="開啟選單"
      aria-controls="mobile-navigation"
      :aria-expanded="menuExpanded ?? false"
      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-mobile-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer"
      @click="onMenuClick"
    >
      <Menu :size="20" />
    </button>
    <button
      type="button"
      aria-label="隱藏金額"
      :aria-pressed="amountsHidden"
      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-mobile-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer mt-2"
      @click="handlePrivacyToggle"
    >
      <EyeOff v-if="amountsHidden" :size="18" />
      <Eye v-else :size="18" />
    </button>
    <button
      type="button"
      :aria-label="darkMode.isDark.value ? '切換為淺色模式' : '切換為深色模式'"
      class="inline-flex min-h-11 min-w-11 items-center justify-center rounded-lg hover:bg-bg-mobile-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer mt-auto"
      @click="darkMode.toggle()"
    >
      <Sun v-if="darkMode.isDark.value" :size="18" />
      <Moon v-else :size="18" />
    </button>
  </header>
</template>
