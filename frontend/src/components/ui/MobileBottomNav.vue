<script setup lang="ts">
import { useRoute } from 'vue-router'
import { Building2, LayoutDashboard, Menu, Receipt } from '@lucide/vue'
import QuickEntryMenu from './QuickEntryMenu.vue'

defineProps<{
  /** 抽屜是否開啟，讓「更多」對讀屏回報展開狀態。 */
  moreExpanded?: boolean
}>()

const emit = defineEmits<{
  /** 開啟完整選單；附上觸發鈕，讓抽屜真正關閉後能把焦點還給它。 */
  more: [trigger: HTMLElement]
}>()

const route = useRoute()

const links = [
  { label: '總覽', to: '/dashboard', icon: LayoutDashboard },
  { label: '明細', to: '/transactions', icon: Receipt },
] as const
const trailingLinks = [{ label: '帳戶', to: '/bank-accounts', icon: Building2 }] as const

/** 底部導覽是版面內的固定列而非浮層，內容區在它上方捲動，因此末筆資料不會被遮住；底部保留裝置安全區。 */
const itemClass = 'flex min-h-14 w-full flex-col items-center justify-center gap-0.5 rounded-lg text-xs font-medium transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring'
</script>

<template>
  <nav aria-label="底部導覽" class="shrink-0 border-t border-border-default bg-bg-card px-1 pb-[env(safe-area-inset-bottom)]">
    <ul class="grid grid-cols-5">
      <li v-for="link in links" :key="link.to">
        <router-link
          :to="link.to"
          :aria-current="route.path === link.to ? 'page' : undefined"
          :class="[itemClass, route.path === link.to ? 'text-accent-primary' : 'text-text-secondary hover:text-text-primary']"
        >
          <component :is="link.icon" class="h-5 w-5" />
          {{ link.label }}
        </router-link>
      </li>
      <li>
        <QuickEntryMenu variant="bottom" />
      </li>
      <li v-for="link in trailingLinks" :key="link.to">
        <router-link
          :to="link.to"
          :aria-current="route.path === link.to ? 'page' : undefined"
          :class="[itemClass, route.path === link.to ? 'text-accent-primary' : 'text-text-secondary hover:text-text-primary']"
        >
          <component :is="link.icon" class="h-5 w-5" />
          {{ link.label }}
        </router-link>
      </li>
      <li>
        <button
          type="button"
          aria-controls="mobile-navigation"
          :aria-expanded="moreExpanded ?? false"
          :class="[itemClass, 'cursor-pointer text-text-secondary hover:text-text-primary']"
          @click="emit('more', $event.currentTarget as HTMLElement)"
        >
          <Menu class="h-5 w-5" />
          更多
        </button>
      </li>
    </ul>
  </nav>
</template>
