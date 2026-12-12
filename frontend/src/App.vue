<script setup lang="ts">
import { provide, onMounted, watch, watchEffect } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import MainLayout from './layouts/MainLayout.vue'
import ToastContainer from './components/ui/ToastContainer.vue'
import { useToast } from './composables/useToast'
import { useDarkMode } from './composables/useDarkMode'
import { useAuth } from './composables/useAuth'
import { useTimeZone } from './composables/useTimeZone'
import { useWorkspacePreferences } from './composables/useWorkspacePreferences'
import { amountsHidden } from './composables/usePrivacyMode'

const route = useRoute()
const router = useRouter()
const toast = useToast()
const auth = useAuth()
const timeZone = useTimeZone()
provide('toast', toast)
provide('timeZone', timeZone)

const darkMode = useDarkMode()
provide('darkMode', darkMode)

// 密度設在根元素，讓透過 portal 掛在 body 的對話框也套用相同間距。
const { preferences } = useWorkspacePreferences()
watchEffect(() => {
  document.documentElement.dataset.density = preferences.density
})

// 開啟金額遮蔽時清掉既有通知，避免先前產生、可能含金額的提示仍留在畫面上。
watch(amountsHidden, hidden => {
  if (hidden) toast.clear()
})

// Loads authentication and system time zone state before authenticated pages render.
async function initializeApplication(): Promise<void> {
  await auth.initialize()
}

onMounted(initializeApplication)

watch(() => auth.authState.value, async (state) => {
  if (state === 'guest' && !route.meta?.public) {
    await router.replace('/login')
    return
  }
  const authenticated = state === 'authenticated'
  if (authenticated && !timeZone.isReady.value) await timeZone.fetchTimeZone()
  if (!authenticated) timeZone.resetTimeZone()
})
</script>

<template>
  <router-view v-if="route.meta?.public" />
  <MainLayout v-else-if="auth.authState.value === 'authenticated' && timeZone.isReady.value" />
  <div v-else class="min-h-screen flex items-center justify-center bg-bg-app p-6">
    <div class="max-w-sm text-center space-y-3">
      <p class="text-sm text-text-secondary">
        {{ auth.authState.value === 'unknown'
          ? '驗證登入狀態中...'
          : timeZone.loadError.value ? '無法載入系統時區設定。' : '載入系統時區設定中...' }}
      </p>
      <button v-if="timeZone.loadError.value" @click="timeZone.fetchTimeZone"
        class="px-4 py-2 bg-accent-primary hover:bg-accent-primary-hover text-text-on-accent rounded-lg text-sm cursor-pointer">
        重試
      </button>
    </div>
  </div>
  <ToastContainer />
</template>
