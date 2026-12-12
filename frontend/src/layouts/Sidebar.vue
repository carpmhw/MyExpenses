<script setup lang="ts">
import { computed, inject, nextTick, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  LayoutDashboard,
  Banknote,
  Receipt,
  CreditCard,
  BarChart3,
  Tags,
  TrendingUp,
  Building2,
  Wallet,
  Camera,
  Settings,
  Moon,
  Sun,
  Calculator,
  Activity,
  PanelLeftClose,
  PanelLeftOpen,
  FileText,
  X,
} from '@lucide/vue'
import { useAuth } from '../composables/useAuth'
import { useUnreadPeriodSummaries } from '../composables/useUnreadPeriodSummaries'
import QuickEntryMenu from '../components/ui/QuickEntryMenu.vue'

const props = defineProps<{
  isMobile?: boolean
  isTablet?: boolean
  isSidebarOpen?: boolean
  isCollapsed?: boolean
}>()

const emit = defineEmits<{
  close: []
  'open-exchange-rate': []
  'toggle-collapse': []
}>()

const route = useRoute()
const router = useRouter()
const auth = useAuth()
const darkMode = inject<{ isDark: { value: boolean }; toggle: () => void }>('darkMode')!
const isCompact = computed(() => Boolean(!props.isMobile && (props.isTablet || props.isCollapsed)))
const { unreadCount } = useUnreadPeriodSummaries()

const navItems = [
  { section: '主選單', items: [
    { label: '儀表板', icon: LayoutDashboard, route: '/dashboard' },
    { label: '提款紀錄', icon: Banknote, route: '/withdrawals' },
    { label: '交易明細', icon: Receipt, route: '/transactions' },
    { label: '信用卡交易', icon: CreditCard, route: '/installments' },
    { label: '報表分析', icon: BarChart3, route: '/reports' },
    { label: '總結報告', icon: FileText, route: '/summaries' },
    { label: '財務快照', icon: Camera, route: '/snapshots' },
    { label: '業務排程', icon: Activity, route: '/schedules' },
  ] },
  { section: '基本資料', items: [
    { label: '分類管理', icon: Tags, route: '/categories' },
    { label: '支付方式管理', icon: Wallet, route: '/payment-methods' },
    { label: '使用者設定', icon: Settings, route: '/settings' },
  ] },
  { section: '帳戶', items: [
    { label: '股票', icon: TrendingUp, route: '/stocks' },
    { label: '銀行帳戶', icon: Building2, route: '/bank-accounts' },
    { label: '信用卡', icon: CreditCard, route: '/credit-cards' },
  ] },
]

/** 判斷目前路由是否為導覽項目的 active 路徑；單份總結報告仍屬於總結報告項目。 */
const isActive = (path: string) =>
  route.path === path || (path === '/summaries' && route.path.startsWith('/summaries/'))

/** 只有總結報告項目帶未讀紅點。 */
const hasUnreadDot = (path: string) => path === '/summaries' && unreadCount.value > 0

/** 收合模式的 aria-label 會取代連結內容，未讀狀態必須併入名稱才讀得到。 */
const compactLabel = (item: { label: string; route: string }) =>
  hasUnreadDot(item.route) ? `${item.label}（有未讀報告）` : item.label

const drawer = ref<HTMLElement | null>(null)
const closeButton = ref<HTMLButtonElement | null>(null)

// 抽屜開啟後把焦點移入第一個操作（關閉鈕），讓鍵盤使用者不會停留在已被隔離的背景。
watch(() => props.isMobile && props.isSidebarOpen, async open => {
  if (!open) return
  await nextTick()
  closeButton.value?.focus()
}, { immediate: true })

/**
 * 手機抽屜是 modal：Escape 關閉，Tab／Shift+Tab 在抽屜內循環。
 * 背景已由 MainLayout 設為 inert，這裡只需處理頭尾循環，避免焦點跑到瀏覽器介面。
 */
function handleDrawerKeydown(event: KeyboardEvent) {
  if (!props.isMobile || !props.isSidebarOpen || !drawer.value) return
  if (event.key === 'Escape') {
    event.preventDefault()
    emit('close')
    return
  }
  if (event.key !== 'Tab') return
  const focusables = [...drawer.value.querySelectorAll<HTMLElement>('a[href], button:not([disabled])')]
  const first = focusables[0]
  const last = focusables.at(-1)
  if (!first || !last) return
  if (event.shiftKey && document.activeElement === first) {
    event.preventDefault()
    last.focus()
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault()
    first.focus()
  }
}

/** 點擊手機導覽項目後關閉 Drawer，桌面與平板維持原狀態。 */
function handleNavClick() {
  if (props.isMobile) {
    emit('close')
  }
}

/** 導向使用者設定，並在手機版先關閉 Drawer。 */
function goToSettings() {
  if (props.isMobile) emit('close')
  router.push('/settings')
}
</script>

<template>
  <!-- Mobile overlay backdrop -->
  <div
    v-if="isMobile && isSidebarOpen"
    class="fixed inset-0 bg-black/50 z-40 lg:hidden"
    @click="emit('close')"
  />

  <!-- Sidebar -->
  <aside
    :id="isMobile ? 'mobile-navigation' : undefined"
    ref="drawer"
    :role="isMobile ? 'dialog' : undefined"
    :aria-modal="isMobile ? 'true' : undefined"
    :aria-label="isMobile ? '主選單' : undefined"
    :class="[
      'h-screen bg-bg-sidebar flex flex-col shrink-0 transition-all duration-200',
      isMobile
        ? (isSidebarOpen ? 'fixed inset-y-0 left-0 z-50 w-64' : 'hidden')
        : isCompact
          ? 'w-16'
          : 'w-60',
    ]"
    @keydown="handleDrawerKeydown"
  >
    <!-- Brand -->
    <div
      :class="[
        'flex transition-all duration-200',
        isCompact ? 'flex-col items-center gap-2 px-2 py-4' : 'items-center gap-3 px-3 py-6',
      ]"
    >
      <div class="w-9 h-9 shrink-0">
        <img src="/favicon.svg" alt="MyExpenses Logo" class="w-full h-full" />
      </div>
      <div v-if="!isCompact" class="flex min-w-0 flex-col">
        <span class="text-text-on-dark font-bold text-sm">MyExpenses</span>
        <span class="text-text-on-dark-muted text-xs">個人記帳</span>
      </div>
      <button
        v-if="!isMobile && !isTablet"
        type="button"
        :aria-label="isCollapsed ? '展開側邊欄' : '收合側邊欄'"
        :title="isCollapsed ? '展開側邊欄' : '收合側邊欄'"
        :class="[
          'shrink-0 rounded-lg p-1.5 text-text-on-dark-muted hover:bg-bg-sidebar-raised hover:text-text-on-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer',
          isCompact ? '' : 'ml-auto',
        ]"
        @click="emit('toggle-collapse')"
      >
        <PanelLeftOpen v-if="isCollapsed" class="w-[18px] h-[18px]" />
        <PanelLeftClose v-else class="w-[18px] h-[18px]" />
      </button>
      <button
        v-if="isMobile"
        ref="closeButton"
        type="button"
        aria-label="關閉選單"
        class="ml-auto inline-flex min-h-11 min-w-11 shrink-0 items-center justify-center rounded-lg text-text-on-dark-muted hover:bg-bg-sidebar-raised hover:text-text-on-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer"
        @click="emit('close')"
      >
        <X class="w-[18px] h-[18px]" />
      </button>
    </div>

    <!-- 快速新增：手機改由底部導覽提供，抽屜內不重複。 -->
    <div v-if="!isMobile" :class="isCompact ? 'px-2 pb-2' : 'px-4 pb-2'">
      <QuickEntryMenu :variant="isCompact ? 'compact' : 'expanded'" />
    </div>

    <!-- Navigation -->
    <nav :class="['flex-1 overflow-y-auto', isCompact ? 'px-2' : 'px-4']">
      <template v-for="section in navItems" :key="section.section">
        <div v-if="!isCompact" class="pt-4 pb-2 px-1">
          <span class="text-text-on-dark-muted text-xs font-medium uppercase tracking-wider">{{ section.section }}</span>
        </div>
        <router-link
          v-for="item in section.items"
          :key="item.route"
          :to="item.route"
          :title="isCompact ? compactLabel(item) : undefined"
          :aria-label="isCompact ? compactLabel(item) : undefined"
          :class="[
            'relative flex items-center gap-3 rounded-lg py-2.5 text-sm transition-colors mb-1',
            isCompact ? 'justify-center px-2' : 'px-3',
            isActive(item.route)
              ? 'bg-bg-sidebar-active text-text-on-dark'
              : 'text-text-on-dark-muted hover:text-text-on-dark hover:bg-bg-sidebar-raised',
          ]"
          @click="handleNavClick"
        >
          <component :is="item.icon" class="w-[18px] h-[18px] shrink-0" :class="isActive(item.route) ? 'text-accent-primary' : ''" />
          <span v-if="!isCompact" class="whitespace-nowrap">{{ item.label }}</span>
          <!-- 收合時疊在圖示右上角，展開時靠右。 -->
          <span
            v-if="hasUnreadDot(item.route)"
            role="img"
            aria-label="有未讀報告"
            class="h-2 w-2 shrink-0 rounded-full bg-color-expense"
            :class="isCompact ? 'absolute right-2.5 top-1.5' : 'ml-auto'"
          />
        </router-link>
      </template>
    </nav>

    <!-- Footer: dark mode toggle + user card -->
    <div :class="['border-t border-border-sidebar-divider', isCompact ? 'p-2' : 'p-4']">
      <button
        type="button"
        :aria-label="isCompact ? (darkMode.isDark.value ? '淺色模式' : '深色模式') : undefined"
        :title="isCompact ? (darkMode.isDark.value ? '淺色模式' : '深色模式') : undefined"
        :class="[
          'flex items-center gap-3 w-full rounded-lg py-2.5 text-sm text-text-on-dark-muted hover:text-text-on-dark hover:bg-bg-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer mb-2',
          isCompact ? 'justify-center px-2' : 'px-3',
        ]"
        @click="darkMode.toggle()"
      >
        <component :is="darkMode.isDark.value ? Sun : Moon" class="w-[18px] h-[18px] shrink-0" />
        <span v-if="!isCompact" class="whitespace-nowrap">{{ darkMode.isDark.value ? '淺色模式' : '深色模式' }}</span>
      </button>
      <button
        type="button"
        :aria-label="isCompact ? '匯率計算機' : undefined"
        :title="isCompact ? '匯率計算機' : undefined"
        :class="[
          'flex items-center gap-3 w-full rounded-lg py-2.5 text-sm text-text-on-dark-muted hover:text-text-on-dark hover:bg-bg-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer mb-2',
          isCompact ? 'justify-center px-2' : 'px-3',
        ]"
        @click="emit('open-exchange-rate')"
      >
        <Calculator class="w-[18px] h-[18px] shrink-0" />
        <span v-if="!isCompact" class="whitespace-nowrap">匯率計算機</span>
      </button>
      <button
        type="button"
        :aria-label="isCompact ? '使用者設定' : undefined"
        :title="isCompact ? (auth.user.value?.displayName || '使用者') : undefined"
        :class="[
          'flex items-center gap-3 w-full rounded-lg py-2.5 text-sm transition-colors cursor-pointer hover:bg-bg-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring',
          isCompact ? 'justify-center px-2' : 'px-3',
        ]"
        @click="goToSettings"
      >
        <div class="w-9 h-9 rounded-full bg-accent-primary flex items-center justify-center text-text-on-accent font-semibold text-sm shrink-0">
          {{ (auth.user.value?.displayName || 'U')[0].toUpperCase() }}
        </div>
        <div v-if="!isCompact" class="min-w-0 flex flex-col text-left">
          <span class="truncate text-text-on-dark text-sm font-medium">{{ auth.user.value?.displayName || '使用者' }}</span>
          <span class="text-text-on-dark-muted text-xs">{{ auth.user.value?.email || 'user@example.com' }}</span>
        </div>
      </button>
    </div>
  </aside>
</template>
