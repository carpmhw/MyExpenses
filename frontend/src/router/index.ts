import { createRouter, createWebHistory } from 'vue-router'
import type { LocationQueryValue } from 'vue-router'
import { useAuth } from '../composables/useAuth'
import { useWorkspacePreferences } from '../composables/useWorkspacePreferences'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    // 根路徑依使用者的啟動頁偏好導向；偏好在讀取時已限制於既有可導覽頁面。
    { path: '/', redirect: () => useWorkspacePreferences().preferences.startPage },
    {
      path: '/login',
      name: 'login',
      component: () => import('../pages/login/index.vue'),
      meta: { title: '登入', public: true },
    },
    {
      path: '/dashboard',
      name: 'dashboard',
      component: () => import('../pages/dashboard/index.vue'),
      meta: { title: '儀表板' },
    },
    {
      path: '/transactions',
      name: 'transactions',
      component: () => import('../pages/expenses/index.vue'),
      meta: { title: '交易明細' },
    },
    {
      path: '/expenses',
      redirect: '/transactions',
    },
    {
      path: '/withdrawals',
      name: 'withdrawals',
      component: () => import('../pages/withdrawals/index.vue'),
      meta: { title: '提款與轉帳' },
    },
    {
      path: '/installments',
      name: 'installments',
      component: () => import('../pages/installments/index.vue'),
      meta: { title: '信用卡交易' },
    },
    {
      path: '/consumption',
      name: 'consumption',
      component: () => import('../pages/consumption/index.vue'),
      meta: { title: '消費明細' },
    },
    {
      path: '/reports',
      name: 'reports',
      component: () => import('../pages/reports/index.vue'),
      meta: { title: '報表分析' },
    },
    {
      path: '/summaries',
      name: 'summaries',
      component: () => import('../pages/summaries/index.vue'),
      meta: { title: '總結報告' },
    },
    {
      path: '/summaries/:id(\\d+)',
      name: 'summary-detail',
      component: () => import('../pages/summaries/detail.vue'),
      meta: { title: '總結報告' },
    },
    {
      path: '/templates',
      name: 'templates',
      component: () => import('../pages/templates/index.vue'),
      meta: { title: '常用範本' },
    },
    {
      path: '/recurring',
      name: 'recurring',
      component: () => import('../pages/recurring/index.vue'),
      meta: { title: '固定收支' },
    },
    {
      path: '/categories',
      name: 'categories',
      component: () => import('../pages/categories/index.vue'),
      meta: { title: '分類管理' },
    },
    {
      path: '/payment-methods',
      name: 'payment-methods',
      component: () => import('../pages/payment-methods/index.vue'),
      meta: { title: '支付方式管理' },
    },
    {
      path: '/stocks',
      name: 'stocks',
      component: () => import('../pages/stocks/index.vue'),
      meta: { title: '股票管理' },
    },
    {
      path: '/bank-accounts',
      name: 'bank-accounts',
      component: () => import('../pages/bank-accounts/index.vue'),
      meta: { title: '銀行帳戶管理' },
    },
    {
      path: '/credit-cards',
      name: 'credit-cards',
      component: () => import('../pages/credit-cards/index.vue'),
      meta: { title: '信用卡管理' },
    },
    {
      path: '/snapshots',
      name: 'snapshots',
      component: () => import('../pages/snapshots/index.vue'),
      meta: { title: '財務快照' },
    },
    {
      path: '/schedules',
      name: 'schedules',
      component: () => import('../pages/schedules/index.vue'),
      meta: { title: '業務排程' },
    },
    {
      path: '/snapshots/compare',
      name: 'snapshot-compare',
      component: () => import('../pages/snapshots/compare.vue'),
      meta: { title: '快照比對' },
    },
    {
      path: '/settings',
      name: 'settings',
      component: () => import('../pages/settings/index.vue'),
      meta: { title: '使用者設定' },
    },
    {
      path: '/:pathMatch(.*)*',
      name: 'not-found',
      component: () => import('../pages/NotFound.vue'),
      meta: { title: '404' },
    },
  ],
})

/**
 * 登入後的目的地：明確的返回網址優先，但只接受站內、需登入且存在的路由，
 * 避免開放式轉址；沒有或無效時進入使用者的啟動頁。
 */
export function resolvePostLoginPath(redirect: LocationQueryValue | LocationQueryValue[] | undefined): string {
  const startPage = useWorkspacePreferences().preferences.startPage
  if (typeof redirect !== 'string' || !redirect.startsWith('/') || redirect.startsWith('//')) return startPage
  const target = router.resolve(redirect)
  const known = target.matched.length > 0 && target.name !== 'not-found' && !target.meta.public
  return known ? target.fullPath : startPage
}

// Waits for shared auth initialization before allowing public or protected navigation.
router.beforeEach(async (to) => {
  const auth = useAuth()
  await auth.initialize()
  if (to.meta.public) {
    return auth.isAuthenticated.value && to.name === 'login' ? resolvePostLoginPath(to.query.redirect) : true
  }
  if (auth.isAuthenticated.value) return true
  // 保留原本要去的深連結，登入後回到該頁而不是啟動頁。
  return to.fullPath === '/' ? '/login' : { path: '/login', query: { redirect: to.fullPath } }
})

export default router
