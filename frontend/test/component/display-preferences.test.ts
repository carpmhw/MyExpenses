import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import DisplayPreferencesSection from '../../src/components/settings/DisplayPreferencesSection.vue'
import { useWorkspacePreferences } from '../../src/composables/useWorkspacePreferences'

/** 掛載顯示偏好區塊，主題以可觀察的假物件提供。 */
function mountSection() {
  const darkMode = { preference: ref('system'), storageAvailable: ref(true), setPreference: vi.fn((value: string) => { darkMode.preference.value = value }) }
  const wrapper = mount(DisplayPreferencesSection, { global: { provide: { darkMode } } })
  return { wrapper, darkMode }
}

describe('DisplayPreferencesSection', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    useWorkspacePreferences().reset()
  })

  it('offers light, dark and follow-system themes and saves the other preferences', async () => {
    const { wrapper, darkMode } = mountSection()
    expect(wrapper.findAll('input[name="theme-preference"]').map(input => input.element.parentElement?.textContent?.trim())).toEqual(['淺色', '深色', '跟隨系統'])

    await wrapper.findAll('input[name="theme-preference"]')[1].setValue(true)
    expect(darkMode.setPreference).toHaveBeenCalledWith('dark')
    await wrapper.findAll('input[name="density-preference"]')[1].setValue(true)
    await wrapper.get('#start-page-preference').setValue('/transactions')
    await wrapper.get('#default-period-preference').setValue('last30Days')
    const { preferences } = useWorkspacePreferences()
    expect(preferences.density).toBe('compact')
    expect(preferences.startPage).toBe('/transactions')
    expect(preferences.defaultPeriod).toBe('last30Days')

    await wrapper.findAll('button').find(button => button.text() === '恢復預設')!.trigger('click')
    expect(preferences.density).toBe('comfortable')
    expect(preferences.startPage).toBe('/dashboard')
    expect(darkMode.setPreference).toHaveBeenLastCalledWith('system')
  })

  it('explains that changes last only for this session when storage is unavailable', async () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('blocked') })
    const { wrapper } = mountSection()
    expect(wrapper.text()).not.toContain('僅在本次開啟期間生效')
    await wrapper.findAll('input[name="density-preference"]')[1].setValue(true)
    expect(wrapper.get('[role="status"]').text()).toContain('變更僅在本次開啟期間生效')
    expect(useWorkspacePreferences().preferences.density).toBe('compact')
  })
})
