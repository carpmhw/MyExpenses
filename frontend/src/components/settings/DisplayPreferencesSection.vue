<script setup lang="ts">
import { computed, inject } from 'vue'
import type { Ref } from 'vue'
import type { ThemePreference } from '../../composables/useDarkMode'
import {
  defaultPeriodOptions,
  startPageOptions,
  useWorkspacePreferences,
  type DefaultPeriod,
  type Density,
} from '../../composables/useWorkspacePreferences'

const darkMode = inject<{
  preference: Ref<ThemePreference>
  storageAvailable: Ref<boolean>
  setPreference: (value: ThemePreference) => void
}>('darkMode')!
const { preferences, storageAvailable, update, reset } = useWorkspacePreferences()

const themeOptions: { value: ThemePreference; label: string }[] = [
  { value: 'light', label: '淺色' },
  { value: 'dark', label: '深色' },
  { value: 'system', label: '跟隨系統' },
]
const densityOptions: { value: Density; label: string }[] = [
  { value: 'comfortable', label: '一般' },
  { value: 'compact', label: '緊湊' },
]

// 偏好或主題任一無法寫入本機儲存時提示：變更只在這次開啟期間有效。
const cannotPersist = computed(() => !storageAvailable.value || !darkMode.storageAvailable.value)

// 恢復原首頁、密度、期間、導覽分組與總覽區塊，主題回到跟隨系統。
function resetAll(): void {
  reset()
  darkMode.setPreference('system')
}
</script>

<template>
  <section class="bg-bg-card rounded-xl p-6 shadow-sm border border-border-default space-y-4" aria-labelledby="display-preferences-heading">
    <div>
      <h2 id="display-preferences-heading" class="text-lg font-semibold text-text-primary">顯示偏好</h2>
      <p class="mt-1 text-xs text-text-secondary">只儲存在這個瀏覽器，不會同步到其他裝置，也不影響帳務資料。</p>
    </div>

    <p v-if="cannotPersist" role="status" class="rounded-lg bg-color-warning-bg px-3 py-2 text-sm text-color-warning-text">
      瀏覽器無法儲存設定，變更僅在本次開啟期間生效。
    </p>

    <fieldset>
      <legend class="mb-2 text-sm font-medium text-text-primary">外觀</legend>
      <div class="flex flex-wrap gap-2">
        <label
          v-for="option in themeOptions"
          :key="option.value"
          class="inline-flex min-h-11 cursor-pointer items-center gap-2 rounded-lg border border-border-strong px-3 text-sm text-text-primary has-[:checked]:border-accent-primary has-[:checked]:bg-bg-active has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-focus-ring"
        >
          <input
            type="radio"
            name="theme-preference"
            class="accent-accent-primary"
            :value="option.value"
            :checked="darkMode.preference.value === option.value"
            @change="darkMode.setPreference(option.value)"
          />
          {{ option.label }}
        </label>
      </div>
    </fieldset>

    <fieldset>
      <legend class="mb-2 text-sm font-medium text-text-primary">資訊密度</legend>
      <div class="flex flex-wrap gap-2">
        <label
          v-for="option in densityOptions"
          :key="option.value"
          class="inline-flex min-h-11 cursor-pointer items-center gap-2 rounded-lg border border-border-strong px-3 text-sm text-text-primary has-[:checked]:border-accent-primary has-[:checked]:bg-bg-active has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-focus-ring"
        >
          <input
            type="radio"
            name="density-preference"
            class="accent-accent-primary"
            :value="option.value"
            :checked="preferences.density === option.value"
            @change="update({ density: option.value })"
          />
          {{ option.label }}
        </label>
      </div>
    </fieldset>

    <div class="grid gap-4 sm:grid-cols-2">
      <div>
        <label for="start-page-preference" class="mb-1 block text-sm font-medium text-text-primary">啟動頁</label>
        <select
          id="start-page-preference"
          :value="preferences.startPage"
          aria-describedby="start-page-hint"
          class="w-full min-h-11 rounded-lg border border-border-strong bg-bg-card px-3 py-2 text-sm text-text-primary focus:outline-none focus:ring-2 focus:ring-focus-ring"
          @change="update({ startPage: ($event.target as HTMLSelectElement).value })"
        >
          <option v-for="option in startPageOptions" :key="option.value" :value="option.value">{{ option.label }}</option>
        </select>
        <p id="start-page-hint" class="mt-1 text-xs text-text-tertiary">登入或開啟首頁時進入；開啟特定網址時仍以該網址為準。</p>
      </div>
      <div>
        <label for="default-period-preference" class="mb-1 block text-sm font-medium text-text-primary">預設查詢期間</label>
        <select
          id="default-period-preference"
          :value="preferences.defaultPeriod"
          aria-describedby="default-period-hint"
          class="w-full min-h-11 rounded-lg border border-border-strong bg-bg-card px-3 py-2 text-sm text-text-primary focus:outline-none focus:ring-2 focus:ring-focus-ring"
          @change="update({ defaultPeriod: ($event.target as HTMLSelectElement).value as DefaultPeriod })"
        >
          <option v-for="option in defaultPeriodOptions" :key="option.value" :value="option.value">{{ option.label }}</option>
        </select>
        <p id="default-period-hint" class="mt-1 text-xs text-text-tertiary">套用於交易、提款、信用卡交易、快照與收支報表；網址或本次查詢條件優先，總覽月份與投資報表期間不受影響。</p>
      </div>
    </div>

    <div class="flex justify-end">
      <button
        type="button"
        class="min-h-11 rounded-lg px-4 text-sm font-medium text-accent-primary hover:bg-bg-raised cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus-ring"
        @click="resetAll"
      >恢復預設</button>
    </div>
  </section>
</template>
