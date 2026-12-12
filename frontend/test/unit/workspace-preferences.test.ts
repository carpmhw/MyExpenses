import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PREFERENCES_STORAGE_KEY, resolveDefaultPeriod, useWorkspacePreferences } from '../../src/composables/useWorkspacePreferences'
import { resolvePostLoginPath } from '../../src/router'

const pageDefault = () => ({ start: '2026-12-01', end: '2026-12-31' })

describe('workspace preferences', () => {
  beforeEach(() => {
    localStorage.clear()
    useWorkspacePreferences().reload()
  })
  afterEach(() => {
    vi.restoreAllMocks()
    localStorage.clear()
    useWorkspacePreferences().reload()
  })

  it('keeps known values and falls back to defaults for unknown or malformed ones', () => {
    localStorage.setItem(PREFERENCES_STORAGE_KEY, JSON.stringify({
      version: 1,
      density: 'tiny',
      startPage: '/transactions',
      defaultPeriod: 'nextDecade',
      collapsedNavGroups: ['分析報告', 3],
      dashboardOrder: ['summary', 'bogus'],
      hiddenDashboardBlocks: ['summary', 'summary', 'other'],
    }))
    const { preferences, reload } = useWorkspacePreferences()
    reload()
    expect(preferences.density).toBe('comfortable')
    expect(preferences.startPage).toBe('/transactions')
    expect(preferences.defaultPeriod).toBe('page-default')
    expect(preferences.collapsedNavGroups).toEqual(['分析報告'])
    expect(preferences.dashboardOrder).toEqual(['summary', 'upcomingBills', 'activity'])
    expect(preferences.hiddenDashboardBlocks).toEqual(['summary'])

    localStorage.setItem(PREFERENCES_STORAGE_KEY, JSON.stringify({ version: 1, startPage: '/login' }))
    reload()
    expect(preferences.startPage).toBe('/dashboard')
    localStorage.setItem(PREFERENCES_STORAGE_KEY, '{not json')
    reload()
    expect(preferences.startPage).toBe('/dashboard')
  })

  it('persists updates and resets to the original defaults', () => {
    const { preferences, update, reset } = useWorkspacePreferences()
    update({ density: 'compact', startPage: '/transactions', defaultPeriod: 'last30Days' })
    expect(JSON.parse(localStorage.getItem(PREFERENCES_STORAGE_KEY)!)).toMatchObject({ version: 1, density: 'compact', startPage: '/transactions' })
    reset()
    expect(preferences.density).toBe('comfortable')
    expect(preferences.startPage).toBe('/dashboard')
    expect(preferences.defaultPeriod).toBe('page-default')
  })

  it('still applies a change for this session when storage is disabled', () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('blocked') })
    const { preferences, storageAvailable, update } = useWorkspacePreferences()
    update({ density: 'compact' })
    expect(preferences.density).toBe('compact')
    expect(storageAvailable.value).toBe(false)
  })

  it('uses the chosen period preset only as the page default', () => {
    const { update } = useWorkspacePreferences()
    expect(resolveDefaultPeriod('2026-12-13', pageDefault)).toEqual(pageDefault())
    update({ defaultPeriod: 'last30Days' })
    expect(resolveDefaultPeriod('2026-12-13', pageDefault)).toEqual({ start: '2026-11-14', end: '2026-12-13' })
  })

  it('prefers a valid explicit deep link after login and otherwise opens the start page', () => {
    const { update } = useWorkspacePreferences()
    update({ startPage: '/transactions' })
    expect(resolvePostLoginPath('/installments?cardId=5')).toBe('/installments?cardId=5')
    expect(resolvePostLoginPath(undefined)).toBe('/transactions')
    expect(resolvePostLoginPath('//evil.example')).toBe('/transactions')
    expect(resolvePostLoginPath('https://evil.example')).toBe('/transactions')
    expect(resolvePostLoginPath('/login')).toBe('/transactions')
    expect(resolvePostLoginPath('/no-such-page')).toBe('/transactions')
  })
})
