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
  ChevronDown,
  List,
  Eye,
  EyeOff,
  ShoppingBag,
  Bookmark,
  Repeat,
} from '@lucide/vue'
import { PRIVACY_TOGGLE_BLOCKED_MESSAGE, amountsHidden, toggleAmountsHidden } from '../composables/usePrivacyMode'
import { DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuPortal, DropdownMenuRoot, DropdownMenuSeparator, DropdownMenuTrigger } from 'radix-vue'
import { useWorkspacePreferences } from '../composables/useWorkspacePreferences'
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

// 單一導覽資料，桌面、平板文字選單與手機抽屜共用；依日常記帳、資產管理、分析報告、系統管理分組。
// 「信用卡交易」與「信用卡管理」名稱刻意區分，精簡圖示模式下也能辨識。
const navGroups = [
  { label: '日常記帳', items: [
    { label: '儀表板', icon: LayoutDashboard, route: '/dashboard' },
    { label: '交易明細', icon: Receipt, route: '/transactions' },
    { label: '提款與轉帳', icon: Banknote, route: '/withdrawals' },
    { label: '信用卡交易', icon: CreditCard, route: '/installments' },
    { label: '常用範本', icon: Bookmark, route: '/templates' },
    { label: '固定收支', icon: Repeat, route: '/recurring' },
  ] },
  { label: '資產管理', items: [
    { label: '銀行帳戶', icon: Building2, route: '/bank-accounts' },
    { label: '信用卡管理', icon: Wallet, route: '/credit-cards' },
    { label: '股票', icon: TrendingUp, route: '/stocks' },
    { label: '財務快照', icon: Camera, route: '/snapshots' },
  ] },
  { label: '分析報告', items: [
    { label: '消費明細', icon: ShoppingBag, route: '/consumption' },
    { label: '報表分析', icon: BarChart3, route: '/reports' },
    { label: '總結報告', icon: FileText, route: '/summaries' },
  ] },
  { label: '系統管理', items: [
    { label: '業務排程', icon: Activity, route: '/schedules' },
    { label: '分類管理', icon: Tags, route: '/categories' },
    { label: '支付方式管理', icon: Wallet, route: '/payment-methods' },
    { label: '使用者設定', icon: Settings, route: '/settings' },
  ] },
]
type NavGroup = typeof navGroups[number]

const { preferences, update } = useWorkspacePreferences()
const toast = inject<{ info: (message: string) => void } | null>('toast', null)

/** 切換金額遮蔽；含金額的編輯進行中時拒絕並提示先完成或取消。 */
function handlePrivacyToggle(): void {
  if (toggleAmountsHidden() === 'blocked-by-editor') toast?.info(PRIVACY_TOGGLE_BLOCKED_MESSAGE)
}

const compactHint = ref<{ text: string; top: number; left: number } | null>(null)

/** 精簡模式下懸停或鍵盤聚焦圖示時，在圖示右側顯示名稱提示。 */
function showCompactHint(event: Event, text: string): void {
  if (!isCompact.value) return
  const rect = (event.currentTarget as HTMLElement).getBoundingClientRect()
  compactHint.value = { text, top: rect.top + rect.height / 2, left: rect.right + 8 }
}

/** 當前路由所在的分組永遠展開，避免使用者看不到自己所在的位置。 */
function groupHasActive(group: NavGroup): boolean {
  return group.items.some(item => isActive(item.route))
}

/** 分組是否展開：未被收合，或包含目前頁面。 */
function isGroupOpen(group: NavGroup): boolean {
  return !preferences.collapsedNavGroups.includes(group.label) || groupHasActive(group)
}

/** 切換分組收合並記在本機偏好；與桌面側欄寬度偏好分開保存。 */
function toggleGroup(group: NavGroup): void {
  const collapsed = preferences.collapsedNavGroups.includes(group.label)
  update({
    collapsedNavGroups: collapsed
      ? preferences.collapsedNavGroups.filter(label => label !== group.label)
      : [...preferences.collapsedNavGroups, group.label],
  })
}

/** 收合後看不到的未讀提示改由組標題呈現。 */
function groupHasHiddenUnread(group: NavGroup): boolean {
  return !isGroupOpen(group) && group.items.some(item => hasUnreadDot(item.route))
}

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

    <!-- 平板精簡列另提供具名文字選單，列出所有目的地；Escape 或選擇後關閉並由 radix 還原焦點。不改變 64px 寬度與桌面偏好。 -->
    <div v-if="isTablet && !isMobile" class="px-2 pb-2">
      <DropdownMenuRoot>
        <DropdownMenuTrigger
          aria-label="開啟文字導覽"
          title="文字導覽"
          class="flex min-h-11 w-full items-center justify-center rounded-lg text-text-on-dark-muted hover:bg-bg-sidebar-raised hover:text-text-on-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring cursor-pointer"
        >
          <List class="h-[18px] w-[18px]" />
        </DropdownMenuTrigger>
        <DropdownMenuPortal>
          <DropdownMenuContent side="right" align="start" :side-offset="8" class="z-50 max-h-[80dvh] min-w-56 overflow-y-auto rounded-xl border border-border-overlay bg-bg-card p-1 shadow-lg">
            <template v-for="(group, groupIndex) in navGroups" :key="group.label">
              <DropdownMenuSeparator v-if="groupIndex > 0" class="my-1 h-px bg-border-default" />
              <DropdownMenuLabel class="px-3 py-1.5 text-xs font-medium text-text-tertiary">{{ group.label }}</DropdownMenuLabel>
              <DropdownMenuItem
                v-for="item in group.items"
                :key="item.route"
                as-child
                @select="router.push(item.route)"
              >
                <a
                  :href="router.resolve(item.route).href"
                  :aria-current="isActive(item.route) ? 'page' : undefined"
                  class="flex min-h-11 cursor-pointer items-center gap-3 rounded-lg px-3 text-sm text-text-primary outline-none data-[highlighted]:bg-bg-raised"
                  @click.prevent
                >
                  <component :is="item.icon" class="h-4 w-4 shrink-0 text-text-secondary" />
                  {{ compactLabel(item) }}
                </a>
              </DropdownMenuItem>
            </template>
          </DropdownMenuContent>
        </DropdownMenuPortal>
      </DropdownMenuRoot>
    </div>

    <!-- Navigation：展開模式可收合分組；精簡模式只顯示圖示，以分隔線區分群組，懸停與鍵盤焦點都會顯示名稱提示。 -->
    <nav aria-label="主導覽" :class="['flex-1 overflow-y-auto', isCompact ? 'px-2' : 'px-4']">
      <div v-for="(group, groupIndex) in navGroups" :key="group.label">
        <div v-if="isCompact && groupIndex > 0" class="mx-2 my-2 h-px bg-border-sidebar-divider" aria-hidden="true" />
        <button
          v-if="!isCompact"
          type="button"
          :aria-expanded="isGroupOpen(group)"
          :aria-controls="`nav-group-${groupIndex}`"
          :aria-label="groupHasHiddenUnread(group) ? `${group.label}（有未讀報告）` : undefined"
          class="mt-3 flex min-h-9 w-full items-center gap-2 rounded-lg px-1 text-left text-xs font-medium uppercase tracking-wider text-text-on-dark-muted hover:text-text-on-dark focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring cursor-pointer"
          @click="toggleGroup(group)"
        >
          <span class="flex-1">{{ group.label }}</span>
          <span v-if="groupHasHiddenUnread(group)" class="h-2 w-2 rounded-full bg-color-expense" aria-hidden="true" />
          <ChevronDown :class="['h-3.5 w-3.5 transition-transform', isGroupOpen(group) ? '' : '-rotate-90']" />
        </button>
        <div v-show="isCompact || isGroupOpen(group)" :id="`nav-group-${groupIndex}`" :class="isCompact ? '' : 'pt-1'">
          <router-link
            v-for="item in group.items"
            :key="item.route"
            :to="item.route"
            :title="isCompact ? compactLabel(item) : undefined"
            :aria-label="isCompact ? compactLabel(item) : undefined"
            @mouseenter="showCompactHint($event, compactLabel(item))"
            @focus="showCompactHint($event, compactLabel(item))"
            @mouseleave="compactHint = null"
            @blur="compactHint = null"
            :class="[
              'relative flex items-center gap-3 rounded-lg py-2.5 text-sm transition-colors mb-1 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring',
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
        </div>
      </div>
    </nav>

    <!-- 精簡模式的名稱提示掛在 body，避免被導覽的捲動區裁切；可存取名稱已由 aria-label 提供，因此對讀屏隱藏。 -->
    <Teleport to="body">
      <span
        v-if="compactHint"
        aria-hidden="true"
        data-testid="compact-nav-hint"
        class="pointer-events-none fixed z-50 -translate-y-1/2 whitespace-nowrap rounded-md bg-bg-card px-2 py-1 text-xs text-text-primary shadow-md"
        :style="{ top: `${compactHint.top}px`, left: `${compactHint.left}px` }"
      >{{ compactHint.text }}</span>
    </Teleport>

    <!-- Footer: dark mode toggle + user card -->
    <div :class="['border-t border-border-sidebar-divider', isCompact ? 'p-2' : 'p-4']">
      <!-- 金額隱私：名稱固定為「隱藏金額」，以 aria-pressed 表示目前是否遮蔽。 -->
      <button
        type="button"
        :aria-pressed="amountsHidden"
        :aria-label="isCompact ? '隱藏金額' : undefined"
        :title="isCompact ? (amountsHidden ? '顯示金額' : '隱藏金額') : undefined"
        :class="[
          'flex items-center gap-3 w-full rounded-lg py-2.5 text-sm text-text-on-dark-muted hover:text-text-on-dark hover:bg-bg-sidebar-raised focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring transition-colors cursor-pointer mb-2',
          isCompact ? 'justify-center px-2' : 'px-3',
          amountsHidden ? 'bg-bg-sidebar-raised text-text-on-dark' : '',
        ]"
        @click="handlePrivacyToggle"
      >
        <component :is="amountsHidden ? EyeOff : Eye" class="w-[18px] h-[18px] shrink-0" />
        <span v-if="!isCompact" class="whitespace-nowrap">隱藏金額</span>
      </button>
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
