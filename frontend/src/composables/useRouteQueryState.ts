import { computed, nextTick, onMounted, ref, watch, type Ref } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter, type LocationQuery } from 'vue-router'

export interface QueryField<T> {
  /** 該頁預設值；每次需要時重新計算，讓「本月」等預設跟著系統日期走。 */
  default: () => T
  /** 解析網址字串，無效時回傳 undefined 以改用預設。 */
  parse: (raw: string) => T | undefined
  /** 序列化為網址字串；回傳 undefined 表示不寫入網址。 */
  serialize: (value: T) => string | undefined
}

type FieldValues<F> = { [K in keyof F]: F[K] extends QueryField<infer T> ? T : never }
type FieldRefs<F> = { [K in keyof F]: Ref<FieldValues<F>[K]> }

interface RouteQueryStateOptions<F extends Record<string, QueryField<any>>> {
  /** 工作階段最近條件的分區名稱，每頁一個。 */
  scope: string
  fields: F
  /** 頁碼另由 usePagination 擁有，這裡只負責解析、寫回與條件變更時回到第一頁；沒有分頁的頁面可省略。 */
  page?: Ref<number>
  /** 跨欄位修正（例如日期區間無效時改回預設），在解析網址或最近條件後套用。 */
  sanitize?: (values: FieldValues<F>) => FieldValues<F>
  /** 目前查詢是否已成功取得「這次條件」的資料；用來決定何時復原捲動位置。掛載後才讀取，頁面可在之後建立查詢。 */
  isReady: () => boolean
}

// 工作階段最近條件只放記憶體，以序列化後的網址查詢保存；登出時清除。
const recentQueries = new Map<string, Record<string, string>>()
// 以瀏覽紀錄項目（history position + 完整網址）保存內容捲動位置。
const scrollPositions = new Map<string, number>()

/** 登出或工作階段失效時清除所有暫存條件與捲動位置，避免下一個工作階段沿用。 */
export function clearQueryHistory(): void {
  recentQueries.clear()
  scrollPositions.clear()
}

// 內容區由 MainLayout 的捲動容器負責（不是 window），以 data 屬性找出目前版型的那一個。
function scrollContainer(): HTMLElement | null {
  return document.querySelector<HTMLElement>('[data-scroll-container]')
}

const parsePositiveInt = (raw: string) => (/^\d+$/.test(raw) && Number(raw) >= 1 ? Number(raw) : undefined)

/**
 * 讓列表頁的篩選條件與網址雙向同步。優先順序：明確網址（未提供的欄位用預設，不混入舊值）→
 * 本工作階段該頁最近條件 → 頁面預設。頁內調整以 replace 寫回，不新增瀏覽紀錄；
 * 任何非頁碼條件變更都回到第一頁。返回時在「仍是這次條件」的資料成功後才復原捲動位置。
 */
export function useRouteQueryState<F extends Record<string, QueryField<any>>>(options: RouteQueryStateOptions<F>) {
  const route = useRoute()
  const router = useRouter()
  const path = route.path
  const keys = Object.keys(options.fields) as (keyof F & string)[]
  const page = options.page ?? ref(1)
  const values = Object.fromEntries(keys.map(key => [key, ref(options.fields[key].default())])) as FieldRefs<F>
  let applying = false
  // 待復原的捲動位置；任何條件變更都會取消，避免套用到不同查詢的結果上。
  let pendingScroll: number | null = null

  // 由一組原始查詢字串建立完整條件；缺少或無效的欄位一律用預設。
  function parse(query: Record<string, unknown>): { fields: FieldValues<F>; page: number } {
    const raw = (key: string) => (typeof query[key] === 'string' ? query[key] as string : undefined)
    const fields = Object.fromEntries(keys.map(key => {
      const text = raw(key)
      const parsed = text === undefined ? undefined : options.fields[key].parse(text)
      return [key, parsed === undefined ? options.fields[key].default() : parsed]
    })) as FieldValues<F>
    return {
      fields: options.sanitize ? options.sanitize(fields) : fields,
      page: parsePositiveInt(raw('page') ?? '') ?? 1,
    }
  }

  // 套用條件時暫停「條件變更回第一頁」，讓網址中的頁碼得以保留。
  function apply(next: { fields: FieldValues<F>; page: number }): void {
    applying = true
    for (const key of keys) values[key].value = next.fields[key]
    page.value = next.page
    applying = false
    pendingScroll = null
  }

  const serialized = computed(() => {
    const query: Record<string, string> = {}
    for (const key of keys) {
      const text = options.fields[key].serialize(values[key].value)
      if (text !== undefined && text !== '') query[key] = text
    }
    if (page.value > 1) query.page = String(page.value)
    return query
  })

  // 只比較本頁擁有的欄位，判斷網址是否已與目前條件一致。
  function sameAsCurrent(query: LocationQuery): boolean {
    const current = serialized.value
    return [...keys, 'page'].every(key => (current[key] ?? undefined) === (typeof query[key] === 'string' ? query[key] : undefined))
  }

  const explicit = [...keys, 'page'].some(key => key in route.query)
  const recent = recentQueries.get(options.scope)
  apply(parse(explicit ? route.query : recent ?? {}))

  watch(serialized, query => {
    recentQueries.set(options.scope, query)
    if (route.path !== path || sameAsCurrent(route.query)) return
    void router.replace({ query })
  }, { immediate: true })

  // 任何非頁碼條件改變都回到第一頁並取消待復原的捲動；sync 讓同一批變更只送一次查詢。
  watch(() => keys.map(key => values[key].value), () => {
    if (applying) return
    pendingScroll = null
    page.value = 1
  }, { flush: 'sync' })

  // 同一元件因新網址（例如同頁追查或瀏覽器返回）更新時，以新網址為準重新套用。
  watch(() => route.query, query => {
    if (route.path !== path || sameAsCurrent(query)) return
    apply(parse(query))
  })

  // 捲動位置以瀏覽紀錄項目為單位保存；記憶體 history 沒有 position 時退回只用網址。
  const entryKey = () => `${(router.options.history.state as { position?: number } | null)?.position ?? ''}|${route.fullPath}`
  function saveScroll(): void {
    const container = scrollContainer()
    if (container) scrollPositions.set(entryKey(), container.scrollTop)
  }
  onBeforeRouteLeave(saveScroll)
  onBeforeRouteUpdate(saveScroll)

  pendingScroll = scrollPositions.get(entryKey()) ?? null
  scrollPositions.delete(entryKey())
  // 掛載後才監看資料就緒：頁面通常在呼叫本 composable 之後才建立查詢，setup 階段讀取會碰到尚未初始化的變數。
  onMounted(() => {
    watch(options.isReady, async ready => {
      if (!ready || pendingScroll === null) return
      const target = pendingScroll
      pendingScroll = null
      await nextTick()
      const container = scrollContainer()
      if (container) container.scrollTop = Math.min(target, Math.max(0, container.scrollHeight - container.clientHeight))
    })
  })

  /** 清除條件：回到該頁預設期間與第一頁，並清除其他篩選。 */
  function reset(): void {
    apply(parse({}))
  }

  return { ...values, reset }
}

export const queryFields = {
  /** YYYY-MM-DD 日期欄位；格式不符即視為無效。 */
  date: (fallback: () => string): QueryField<string> => ({
    default: fallback,
    parse: raw => (/^\d{4}-\d{2}-\d{2}$/.test(raw) ? raw : undefined),
    serialize: value => value,
  }),
  /** 正整數識別欄位；空字串代表未篩選。 */
  id: (): QueryField<number | ''> => ({
    default: () => '',
    parse: raw => parsePositiveInt(raw),
    serialize: value => (value === '' ? undefined : String(value)),
  }),
  /** 限定值清單的欄位，例如分頁名稱或狀態。 */
  oneOf: <T extends string>(allowed: readonly T[], fallback: T): QueryField<T> => ({
    default: () => fallback,
    parse: raw => (allowed.includes(raw as T) ? raw as T : undefined),
    serialize: value => (value === fallback ? undefined : value),
  }),
  /** 自由文字欄位（搜尋字）。 */
  text: (): QueryField<string> => ({
    default: () => '',
    parse: raw => raw,
    serialize: value => value || undefined,
  }),
}
