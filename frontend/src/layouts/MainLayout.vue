<script setup lang="ts">
import { computed, nextTick, ref } from 'vue'
import Sidebar from './Sidebar.vue'
import MobileHeader from '../components/ui/MobileHeader.vue'
import MobileBottomNav from '../components/ui/MobileBottomNav.vue'
import ExchangeRateDialog from '../components/exchange-rate/ExchangeRateDialog.vue'
import { useSidebar } from '../composables/useSidebar'

const {
  isMobile,
  isTablet,
  isSidebarOpen,
  isSidebarCollapsed,
  openSidebar,
  closeSidebar,
  toggleSidebarCollapsed,
} = useSidebar()
const exchangeRateOpen = ref(false)
const mobileHeader = ref<InstanceType<typeof MobileHeader> | null>(null)
// 抽屜可由左側工具列或底部「更多」開啟；記住實際觸發鈕，關閉時才能還原到原位置。
const drawerTrigger = ref<HTMLElement | null>(null)

// 背景隔離直接由抽屜狀態推導：關閉、導覽或切換到非手機斷點都會讓它自動解除，不需另外清理。
// 模板以 `|| undefined` 移除屬性；Vue 會把 false 渲染成 inert="false"，瀏覽器仍視為 inert。
const backgroundInert = computed(() => isMobile.value && isSidebarOpen.value)

// 記錄觸發鈕後開啟抽屜；未提供時代表由左側工具列開啟。
function openDrawer(trigger: HTMLElement | null = null): void {
  drawerTrigger.value = trigger
  openSidebar()
}

/**
 * 只有使用者真正關閉抽屜（關閉鈕、Escape、遮罩或導覽）才把焦點還給觸發鈕；
 * 斷點切換時觸發鈕已不存在，交由 useSidebar 關閉即可。
 */
async function closeDrawer(): Promise<void> {
  closeSidebar()
  await nextTick()
  if (drawerTrigger.value) drawerTrigger.value.focus()
  else mobileHeader.value?.focusMenuButton()
  drawerTrigger.value = null
}
</script>

<template>
  <div class="flex h-screen overflow-hidden">
    <MobileHeader
      v-if="isMobile"
      ref="mobileHeader"
      :on-menu-click="() => openDrawer()"
      :menu-expanded="isSidebarOpen"
      :inert="backgroundInert || undefined"
    />
    <div v-if="isMobile" data-testid="mobile-content" :inert="backgroundInert || undefined" class="flex-1 min-w-0 flex flex-col overflow-hidden">
      <!-- data-scroll-container：查詢狀態以此保存與復原各瀏覽紀錄的捲動位置。 -->
      <div data-scroll-container class="flex-1 overflow-y-auto bg-bg-app">
        <router-view />
      </div>
      <MobileBottomNav :more-expanded="isSidebarOpen" @more="openDrawer" />
    </div>
    <template v-else>
      <Sidebar
        :is-tablet="isTablet"
        :is-collapsed="isSidebarCollapsed"
        @toggle-collapse="toggleSidebarCollapsed"
        @open-exchange-rate="exchangeRateOpen = true"
      />
      <main data-scroll-container class="min-w-0 flex-1 overflow-y-auto bg-bg-app">
        <router-view />
      </main>
    </template>
    <Sidebar
      v-if="isMobile"
      :is-mobile="true"
      :is-sidebar-open="isSidebarOpen"
      @close="closeDrawer"
      @open-exchange-rate="exchangeRateOpen = true"
    />
    <ExchangeRateDialog :open="exchangeRateOpen" @update:open="exchangeRateOpen = $event" />
  </div>
</template>
