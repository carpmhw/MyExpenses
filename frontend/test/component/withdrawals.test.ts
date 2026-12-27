import { afterEach, describe, expect, it, vi } from 'vitest'
import { DOMWrapper, mount } from '@vue/test-utils'
import { ApiError, api } from '../../src/api'
import WithdrawalsPage from '../../src/pages/withdrawals/index.vue'
import ConfirmDialog from '../../src/components/ui/ConfirmDialog.vue'
import Icon from '../../src/components/ui/Icon.vue'
import type { BankAccountListResponse, Withdrawal, WithdrawalListResponse } from '../../src/types'
import { createTestRouter, mountWithAppProviders } from '../support/render'
import { deferred } from '../support/deferred'
import { requestCardPayment, requestQuickEntry } from '../../src/composables/useQuickEntry'
import { clearCardTransferCommand } from '../../src/composables/useCardTransferCommand'
import { amountsHidden, clearPrivacyMode, toggleAmountsHidden } from '../../src/composables/usePrivacyMode'
import { configureAmountMask } from '../../src/utils/format'

// 等待 Vue watcher 與非同步查詢完成目前排程。
async function flushPromises(): Promise<void> {
  await Promise.resolve()
  await Promise.resolve()
  await new Promise(resolve => setTimeout(resolve, 0))
}

const bankAccount = {
  id: 1,
  bankName: '測試銀行',
  accountNumber: '12345',
  accountType: '活期',
  balance: 1000,
  currencyCode: 'TWD' as const,
  createdAt: '2026-08-01T00:00:00Z',
  updatedAt: '2026-08-01T00:00:00Z',
  convertedBalance: 1000,
}
const usdAccount = { ...bankAccount, id: 2, bankName: '美元銀行', currencyCode: 'USD' as const, balance: 500 }
const card = { id: 5, bankName: '卡銀行', lastFourDigits: '5555', cardNetwork: 'VISA', statementDay: 1, dueDay: 15, creditLimit: 1000, notes: null, createdAt: '', updatedAt: '' }

// 建立提款頁測試使用的銀行帳戶 response。
function createBankAccountResponse(): BankAccountListResponse {
  return {
    items: [bankAccount, usdAccount],
    total: 2,
    page: 1,
    pageSize: 999,
    totalBalanceInBaseCurrency: 1000,
    baseCurrency: 'TWD',
    exchangeRateUpdatedAt: null,
    exchangeRateIsStale: false,
    conversionAvailable: true,
  }
}

// 建立同步扣款的 ATM 提款，可覆寫為匯款或歷史紀錄。
function createWithdrawal(overrides: Partial<Withdrawal> = {}): Withdrawal {
  return {
    id: 1,
    kind: 'Atm',
    amount: 100,
    date: '2026-08-01',
    description: '測試提款',
    bankAccountId: bankAccount.id,
    bankAccount: { id: 1, bankName: '測試銀行', accountNumber: '12345', currencyCode: 'TWD', balance: 1000, updatedAt: '2026-08-01T00:00:00Z' },
    balanceApplied: true,
    appliedCurrencyCode: 'TWD',
    cardId: null,
    card: null,
    dueMonth: null,
    selectedTotal: null,
    difference: null,
    payments: [],
    ...overrides,
  }
}

const transfer = createWithdrawal({
  id: 9,
  kind: 'CardTransfer',
  amount: 7000,
  cardId: 5,
  card: { id: 5, bankName: '卡銀行', lastFourDigits: '5555' },
  dueMonth: '2026-08',
  selectedTotal: 7090,
  difference: -90,
  payments: [
    { installmentPaymentId: 81, installmentId: 7, period: 1, periods: 3, amount: 3000, dueDate: '2026-08-15', description: '耳機' },
    { installmentPaymentId: 82, installmentId: 8, period: 1, periods: 1, amount: 4090, dueDate: '2026-08-15', description: '機票' },
  ],
})

// 建立可覆寫匯率狀態與項目的提款列表 response。
function createWithdrawalResponse(
  summaryOverrides: Partial<WithdrawalListResponse['summary']> = {},
  items: Withdrawal[] = [createWithdrawal()],
): WithdrawalListResponse {
  return {
    items,
    total: items.length,
    page: 1,
    pageSize: 15,
    summary: {
      totalAmount: 100,
      count: 1,
      averageAmount: 100,
      maxAmount: 100,
      baseCurrency: 'TWD',
      exchangeRateUpdatedAt: null,
      exchangeRateIsStale: false,
      conversionAvailable: true,
      totalAmountInBaseCurrency: 100,
      atmAmount: 100,
      atmCount: 1,
      cardTransferAmount: 0,
      cardTransferCount: 0,
      ...summaryOverrides,
    },
  }
}

const unlinkedTransfer = createWithdrawal({
  id: 10,
  kind: 'CardTransfer',
  amount: 3000,
  date: '2026-08-02',
  cardId: 5,
  card: { id: 5, bankName: '卡銀行', lastFourDigits: '5555' },
  dueMonth: '2026-08',
})

const noUnpaidItems = { cardId: 5, dueMonth: '2026-08', count: 0, totalAmount: 0, items: [] }

const unpaidItems = {
  cardId: 5,
  dueMonth: '2026-08',
  count: 2,
  totalAmount: 7090,
  items: [
    { paymentId: 81, installmentId: 7, period: 1, periods: 3, amount: 3000, dueDate: '2026-08-15', description: '耳機', purchaseDate: '2026-07-01', transactionId: null, cardId: 5 },
    { paymentId: 82, installmentId: 8, period: 1, periods: 1, amount: 4090, dueDate: '2026-08-15', description: '機票', purchaseDate: '2026-07-03', transactionId: null, cardId: 5 },
  ],
}

const mounted: { unmount: () => void }[] = []

// 以真實頁面掛載，Modal 改為同層 dialog 以便查詢表單內容；測試結束統一卸載，避免舊頁面消費一次性意圖。
function mountPage(toast = { success: vi.fn(), error: vi.fn() }, router = createTestRouter(), realModal = false) {
  const result = {
    toast,
    wrapper: mount(WithdrawalsPage, {
      attachTo: realModal ? document.body : undefined,
      global: {
        plugins: [router],
        stubs: realModal ? {} : {
          Modal: {
            props: ['open', 'title'],
            template: '<div v-if="open" role="dialog" :aria-label="title"><h2>{{ title }}</h2><slot /></div>',
          },
        },
        provide: {
          toast,
          timeZone: {
            timeZoneId: { value: 'Asia/Taipei' },
            isReady: { value: true },
            loadError: { value: false },
            getToday: () => '2026-08-02',
            formatDateTime: (value: string) => value,
          },
        },
      },
    }),
  }
  mounted.push(result.wrapper)
  return result
}

// 種入列表、帳戶、卡片與空的預設設定。
function mockLists(items: Withdrawal[] = [createWithdrawal()]) {
  vi.spyOn(api.settings, 'getTransactionDefaults').mockResolvedValue({ defaultBankAccountId: null, defaultCreditCardId: null })
  vi.spyOn(api.bankAccounts, 'list').mockResolvedValue(createBankAccountResponse())
  vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [card], total: 1, page: 1, pageSize: 100 })
  return vi.spyOn(api.withdrawals, 'list').mockResolvedValue(createWithdrawalResponse({}, items))
}

type Wrapper = ReturnType<typeof mountPage>['wrapper']

// 開啟新增表單。
async function openCreate(wrapper: Wrapper): Promise<void> {
  await wrapper.findAll('button').find(button => button.text() === '+ 新增提款與轉帳')!.trigger('click')
  await flushPromises()
}

// 取得新增或編輯表單所在的 dialog。
function formDialog(wrapper: Wrapper) {
  return wrapper.findAll('[role="dialog"]').find(dialog => dialog.find('form').exists())!
}

// 填入 ATM 帳戶與金額。
async function fillAtm(wrapper: Wrapper, amount: string, accountId = '1'): Promise<void> {
  const dialog = formDialog(wrapper)
  await dialog.get('#withdrawal-bank-account').setValue(accountId)
  await dialog.get('#withdrawal-amount').setValue(amount)
}

// 切換為網路匯款並選定 TWD 帳戶、卡片與截止月份，觸發期款查詢。
async function fillTransfer(wrapper: Wrapper, dueMonth = '2026-08'): Promise<void> {
  const dialog = formDialog(wrapper)
  await dialog.get('input[type="radio"][value="CardTransfer"]').setValue(true)
  await dialog.get('#withdrawal-bank-account').setValue('1')
  await dialog.get('#withdrawal-card').setValue('5')
  await dialog.get('#withdrawal-due-month').setValue(dueMonth)
  await flushPromises()
}

// 讀取表單目前的實付金額。
function amountValue(wrapper: Wrapper): string {
  return (formDialog(wrapper).get('#withdrawal-amount').element as HTMLInputElement).value
}

// 送出表單並等待命令處理完成。
async function submitForm(wrapper: Wrapper): Promise<void> {
  await formDialog(wrapper).get('form').trigger('submit')
  await flushPromises()
}

// 建立後端要求確認負餘額的錯誤。
function overdraftError(resultingBalance: number): ApiError {
  return new ApiError({
    status: 409,
    code: 'confirmation_required',
    title: 'Financial command conflict',
    detail: '請確認扣款影響後再送出',
    details: { currentBalance: 1000, resultingBalance, currencyCode: 'TWD', requiresBalanceConfirmation: true, requiresDifferenceConfirmation: false },
  })
}

describe('withdrawal query reliability', () => {
  afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
    clearCardTransferCommand()
    clearPrivacyMode()
    vi.restoreAllMocks()
  })

  it('shows an initial list error instead of synthetic zero values or an empty success state', async () => {
    vi.spyOn(api.bankAccounts, 'list').mockResolvedValue({ ...createBankAccountResponse(), items: [], total: 0 })
    vi.spyOn(api.creditCards, 'list').mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100 })
    vi.spyOn(api.withdrawals, 'list').mockRejectedValue(new Error('匯率服務目前無法使用'))

    const wrapper = mountWithAppProviders(WithdrawalsPage)
    mounted.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('提款與轉帳')
    expect(wrapper.text()).toContain('載入失敗')
    expect(wrapper.text()).toContain('重試')
    expect(wrapper.text()).not.toContain('尚無提款與轉帳紀錄')
    expect(wrapper.text()).not.toContain('本期流出總額')
    expect(wrapper.text()).not.toContain('共 0 筆')
  })

  it('shows the stored update time when withdrawal conversion uses stale rates', async () => {
    mockLists()
    vi.mocked(api.withdrawals.list).mockResolvedValue(createWithdrawalResponse({
      exchangeRateIsStale: true,
      exchangeRateUpdatedAt: '2026-08-01T00:00:00Z',
    }))

    const wrapper = mountWithAppProviders(WithdrawalsPage)
    mounted.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('提款摘要使用過期匯率')
    expect(wrapper.text()).toContain('2026/08/01 08:00')
  })

  it('shows the outflow, ATM and transfer split from the complete summary with kind, card and difference rows', async () => {
    mockLists([createWithdrawal(), transfer])
    vi.mocked(api.withdrawals.list).mockResolvedValue(createWithdrawalResponse({
      totalAmount: 7100, count: 2, atmAmount: 100, atmCount: 1, cardTransferAmount: 7000, cardTransferCount: 1,
    }, [createWithdrawal(), transfer]))
    const { wrapper } = mountPage()
    await flushPromises()

    expect(wrapper.text()).toContain('本期流出總額')
    expect(wrapper.text()).toContain('NT$ 7,100')
    expect(wrapper.text()).toContain('ATM 提款')
    expect(wrapper.text()).toContain('網路匯款')
    expect(wrapper.text()).toContain('卡銀行 (5555)')
    await wrapper.get('button[aria-label="查看匯款明細 2026-08-01"]').trigger('click')
    await flushPromises()
    const detail = wrapper.findAll('[role="dialog"]').find(dialog => dialog.text().includes('匯款明細'))!
    expect(detail.text()).toContain('差額 NT$ -90')
    expect(detail.text()).toContain('機票')
  })

  it('sends kind, account and card filters together with the date range', async () => {
    const list = mockLists()
    const { wrapper } = mountPage()
    await flushPromises()

    await wrapper.get('#withdrawal-filter-kind').setValue('CardTransfer')
    await wrapper.get('#withdrawal-filter-account').setValue('1')
    await wrapper.get('#withdrawal-filter-card').setValue('5')
    await flushPromises()

    expect(list.mock.calls.at(-1)?.[0]).toMatchObject({ kind: 'CardTransfer', bankAccountId: 1, cardId: 5, page: 1 })
  })

  // 驗證明確選擇帳戶後，金融寫入成功與後續重新整理失敗仍分開回報，且不會重送命令。
  it('reports create success separately when the following refresh fails and never resubmits', async () => {
    mockLists()
    vi.mocked(api.withdrawals.list)
      .mockResolvedValueOnce(createWithdrawalResponse())
      .mockRejectedValueOnce(new Error('refresh failed'))
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(createWithdrawal({ id: 2, amount: 200 }))
    const { wrapper, toast } = mountPage()
    await flushPromises()

    await openCreate(wrapper)
    expect(formDialog(wrapper).get<HTMLInputElement>('input[type="radio"][value="Atm"]').element.checked).toBe(true)
    await fillAtm(wrapper, '200')
    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(1)
    expect(create).toHaveBeenCalledWith(expect.objectContaining({ kind: 'Atm', amount: 200, bankAccountId: 1 }), expect.any(String))
    expect(toast.success).toHaveBeenCalledWith('提款已建立')
    expect(toast.error).toHaveBeenCalledWith('提款已成功，但資料重新整理失敗，請稍後重試')
    expect(wrapper.text()).toContain('資料可能已過期')
  })

  it('locks duplicate submission while the command is pending', async () => {
    mockLists()
    const pending = deferred<Withdrawal>()
    const create = vi.spyOn(api.withdrawals, 'create').mockReturnValue(pending.promise)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillAtm(wrapper, '200')

    await formDialog(wrapper).get('form').trigger('submit')
    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(1)
    pending.resolve(createWithdrawal())
    await flushPromises()
  })

  it('retries an uncertain result with the same key and content, and a changed command gets a new key', async () => {
    mockLists()
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValueOnce(new ApiError({ status: null, title: 'Network error', detail: null, userMessage: '無法連線至伺服器，請稍後再試' }))
      .mockRejectedValueOnce(new ApiError({ status: 503, title: 'Unavailable', detail: null }))
      .mockResolvedValueOnce(createWithdrawal())
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillAtm(wrapper, '200')

    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()
    expect(formDialog(wrapper).text()).toContain('無法確認上一次送出是否完成')
    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()
    await formDialog(wrapper).get('#withdrawal-amount').setValue('250')
    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()

    expect(create.mock.calls[0]![1]).toBe(create.mock.calls[1]![1])
    expect(create.mock.calls[0]![0]).toEqual(create.mock.calls[1]![0])
    expect(create.mock.calls[2]![1]).not.toBe(create.mock.calls[0]![1])
    expect(create.mock.calls[2]![0]).toMatchObject({ amount: 250 })
  })

  it('previews the original-currency deduction and hides it in privacy mode', async () => {
    mockLists()
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillAtm(wrapper, '1200')

    const preview = formDialog(wrapper).get('[data-testid="balance-preview"]').text()
    expect(preview).toContain('NT$ 1,000')
    expect(preview).toContain('NT$ -200')

    await fillAtm(wrapper, '20', '2')
    expect(formDialog(wrapper).get('[data-testid="balance-preview"]').text()).toContain('US$480')

    configureAmountMask(() => true)
    try {
      const masked = mountPage()
      await flushPromises()
      // 遮蔽時不允許開啟含金額的編輯表單，因此不會顯示任何扣款預覽。
      await openCreate(masked.wrapper)
      expect(masked.wrapper.find('[data-testid="balance-preview"]').exists()).toBe(false)
    } finally {
      configureAmountMask(() => false)
    }
  })

  it('discloses the overdraft, resubmits only after confirmation, and cancel writes nothing', async () => {
    mockLists()
    const confirmationError = new ApiError({
      status: 409,
      code: 'confirmation_required',
      title: 'Financial command conflict',
      detail: '請確認扣款影響後再送出',
      details: { currentBalance: 1000, resultingBalance: -200, currencyCode: 'TWD', requiresBalanceConfirmation: true, requiresDifferenceConfirmation: false },
    })
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValueOnce(confirmationError)
      .mockRejectedValueOnce(confirmationError)
      .mockResolvedValueOnce(createWithdrawal())
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillAtm(wrapper, '1200')

    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()
    let confirmDialog = wrapper.findAll('[role="dialog"]').find(dialog => dialog.text().includes('確認扣款影響'))!
    expect(confirmDialog.text()).toContain('NT$ -200')
    await confirmDialog.findAll('button').find(button => button.text() === '取消')!.trigger('click')
    await flushPromises()
    expect(create).toHaveBeenCalledTimes(1)

    await formDialog(wrapper).get('form').trigger('submit')
    await flushPromises()
    confirmDialog = wrapper.findAll('[role="dialog"]').find(dialog => dialog.text().includes('確認扣款影響'))!
    await confirmDialog.findAll('button').find(button => button.text() === '確認並送出')!.trigger('click')
    await flushPromises()

    expect(create).toHaveBeenCalledTimes(3)
    expect(create.mock.calls[2]![0]).toMatchObject({ amount: 1200, confirmedResultingBalance: -200 })
  })

  it('selects card-month payments, prefills the actual amount, keeps a manual amount and sends the verified selection', async () => {
    mockLists()
    const items = vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(transfer)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    let dialog = formDialog(wrapper)

    await dialog.get('input[type="radio"][value="CardTransfer"]').setValue(true)
    await dialog.get('#withdrawal-card').setValue('5')
    await flushPromises()
    await dialog.get('#withdrawal-due-month').setValue('2026-08')
    await dialog.get('#withdrawal-due-month').trigger('change')
    await flushPromises()
    dialog = formDialog(wrapper)

    expect(items).toHaveBeenLastCalledWith({ cardId: 5, dueMonth: '2026-08' })
    expect((dialog.get('#withdrawal-amount').element as HTMLInputElement).value).toBe('7090')
    await dialog.get('#withdrawal-amount').setValue('7000')
    const boxes = dialog.findAll('fieldset input[type="checkbox"]')
    await boxes[2]!.setValue(false)
    expect((dialog.get('#withdrawal-amount').element as HTMLInputElement).value).toBe('7000')
    await boxes[2]!.setValue(true)
    expect(dialog.text()).toContain('差額 NT$ -90')

    await dialog.get('#withdrawal-bank-account').setValue('1')
    await dialog.get('form').trigger('submit')
    await flushPromises()

    expect(create).toHaveBeenCalledWith(expect.objectContaining({
      kind: 'CardTransfer',
      amount: 7000,
      cardId: 5,
      dueMonth: '2026-08',
      installmentPaymentIds: [81, 82],
      expectedSelectedTotal: 7090,
    }), expect.any(String))
    expect(toast.success).toHaveBeenCalledWith('匯款已建立')
  })

  it('asks to switch to a TWD account before a card transfer', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
    const router = createTestRouter([
      { path: '/', component: { template: '<div />' } },
      { path: '/withdrawals', component: { template: '<div />' } },
    ])
    await router.push('/withdrawals')
    const { wrapper } = mountPage(undefined, router)
    await flushPromises()
    await requestCardPayment(router, { cardId: 5, dueMonth: '2026-08' })
    await flushPromises()
    const dialog = formDialog(wrapper)
    expect((dialog.get('#withdrawal-card').element as HTMLSelectElement).value).toBe('5')
    expect((dialog.get('#withdrawal-due-month').element as HTMLInputElement).value).toBe('2026-08')

    await dialog.get('#withdrawal-bank-account').setValue('2')
    await dialog.get('form').trigger('submit')
    await flushPromises()

    expect(dialog.text()).toContain('信用卡繳款請改選 TWD 帳戶')
    expect(create).not.toHaveBeenCalled()
  })

  it('explains the expected due month format when it blocks saving, and clears the message once valid', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper, '')
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)

    expect(create).not.toHaveBeenCalled()
    const month = () => formDialog(wrapper).get('#withdrawal-due-month')
    expect(month().attributes('aria-invalid')).toBe('true')
    expect(formDialog(wrapper).get(`#${month().attributes('aria-describedby')}`).text()).toContain('例如 2026-12')

    await month().setValue('2026-08')
    await month().trigger('change')
    await flushPromises()
    expect(month().attributes('aria-invalid')).toBeUndefined()
    expect(formDialog(wrapper).text()).not.toContain('例如 2026-12')
  })

  it('edits only the description of a card transfer', async () => {
    mockLists([transfer])
    const update = vi.spyOn(api.withdrawals, 'update').mockResolvedValue({ ...transfer, description: '八月卡費' })
    const { wrapper } = mountPage()
    await flushPromises()

    await wrapper.get('button[aria-label="編輯 網路匯款 2026-08-01"]').trigger('click')
    await flushPromises()
    const dialog = formDialog(wrapper)
    expect(dialog.text()).toContain('只可修改說明')
    expect(dialog.get('#withdrawal-amount').attributes('disabled')).toBeDefined()
    expect(dialog.get('#withdrawal-bank-account').attributes('disabled')).toBeDefined()
    await dialog.get('#withdrawal-description').setValue('八月卡費')
    await dialog.get('form').trigger('submit')
    await flushPromises()

    expect(update).toHaveBeenCalledWith(9, expect.objectContaining({ amount: 7000, bankAccountId: 1, description: '八月卡費' }))
    // 後端只要收到期款清單就會整筆拒絕，說明更新必須省略。
    expect(update.mock.calls[0]![1]).not.toHaveProperty('installmentPaymentIds')
  })

  it('discloses the refund and restored payments before deleting a transfer, and notes legacy rows keep balances', async () => {
    mockLists([transfer, createWithdrawal({ id: 3, date: '2026-07-01', balanceApplied: false, appliedCurrencyCode: null })])
    const { wrapper } = mountPage()
    await flushPromises()

    await wrapper.get('button[aria-label="刪除 網路匯款 2026-08-01"]').trigger('click')
    const transferDescription = wrapper.findComponent(ConfirmDialog).props('description') as string
    expect(transferDescription).toContain('測試銀行 將加回 NT$ 7,000')
    expect(transferDescription).toContain('2 筆期款')
    expect(transferDescription).toContain('恢復未繳')

    await wrapper.get('button[aria-label="刪除 ATM 提款 2026-07-01"]').trigger('click')
    expect(wrapper.findComponent(ConfirmDialog).props('description')).toContain('不影響任何帳戶餘額')
  })

  it('reports delete success separately when the following refresh fails', async () => {
    const toast = { success: vi.fn(), error: vi.fn() }
    mockLists()
    vi.mocked(api.withdrawals.list)
      .mockResolvedValueOnce(createWithdrawalResponse())
      .mockRejectedValueOnce(new Error('refresh failed'))
    vi.spyOn(api.withdrawals, 'delete').mockResolvedValue(undefined)
    const { wrapper } = mountPage(toast)
    await flushPromises()

    const deleteButton = wrapper.findAll('button').find(button => {
      const icon = button.findComponent(Icon)
      return icon.exists() && icon.props('name') === 'trash-2'
    })
    expect(deleteButton, 'withdrawal delete button should be rendered').toBeDefined()
    await deleteButton!.trigger('click')
    wrapper.findComponent(ConfirmDialog).vm.$emit('confirm')
    await flushPromises()

    expect(toast.success).toHaveBeenCalledWith('提款已刪除')
    expect(toast.error).toHaveBeenCalledWith('提款已成功，但資料重新整理失敗，請稍後重試')
    expect(toast.error).not.toHaveBeenCalledWith('刪除失敗')
    expect(wrapper.text()).toContain('測試提款')
    expect(wrapper.text()).toContain('資料可能已過期')
  })
})

describe('unlinked card payments', () => {
  afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
    clearCardTransferCommand()
    clearPrivacyMode()
    vi.restoreAllMocks()
  })

  it('records only the actual payment when the card month has no unpaid payments', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(unlinkedTransfer)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)

    expect(formDialog(wrapper).text()).toContain('此卡此月份沒有未繳期款，可直接輸入實付金額記錄繳款。')
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await formDialog(wrapper).get('#withdrawal-date').setValue('2026-08-02')
    expect(formDialog(wrapper).text()).not.toContain('差額')
    await submitForm(wrapper)

    expect(create).toHaveBeenCalledTimes(1)
    expect(create.mock.calls[0]![0]).toEqual({
      kind: 'CardTransfer',
      amount: 3000,
      date: '2026-08-02',
      bankAccountId: 1,
      description: null,
      cardId: 5,
      dueMonth: '2026-08',
      installmentPaymentIds: [],
    })
    expect(toast.success).toHaveBeenCalledWith('匯款已建立')
  })

  it('clears the prefilled total when the last payment is deselected and warns that payments stay unpaid', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(unlinkedTransfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    expect(amountValue(wrapper)).toBe('7090')
    expect(formDialog(wrapper).text()).not.toContain('期款維持未繳')

    await formDialog(wrapper).findAll('fieldset input[type="checkbox"]')[0]!.setValue(false)

    expect(amountValue(wrapper)).toBe('')
    expect(formDialog(wrapper).text()).toContain('期款維持未繳')
    expect(formDialog(wrapper).text()).not.toContain('差額')
    await submitForm(wrapper)
    expect(create).not.toHaveBeenCalled()

    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)
    const request = create.mock.calls[0]![0]
    expect(request).toMatchObject({ amount: 3000, installmentPaymentIds: [] })
    expect(request).not.toHaveProperty('expectedSelectedTotal')
    expect(request).not.toHaveProperty('confirmedDifference')
  })

  it('keeps a manually entered amount after every payment is deselected', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(unlinkedTransfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)

    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    const boxes = formDialog(wrapper).findAll('fieldset input[type="checkbox"]')
    await boxes[1]!.setValue(false)
    await boxes[2]!.setValue(false)
    expect(amountValue(wrapper)).toBe('3000')
    await submitForm(wrapper)

    expect(create.mock.calls[0]![0]).toMatchObject({ amount: 3000, installmentPaymentIds: [] })
  })

  it('blocks submission until the current card month loads and ignores a late response of the previous month', async () => {
    mockLists()
    const august = deferred<typeof unpaidItems>()
    const september = deferred<typeof noUnpaidItems>()
    vi.spyOn(api.installments, 'unpaidItems').mockImplementation(({ dueMonth }) =>
      dueMonth === '2026-08' ? august.promise : september.promise)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(unlinkedTransfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)
    expect(create).not.toHaveBeenCalled()

    await formDialog(wrapper).get('#withdrawal-due-month').setValue('2026-09')
    august.resolve(unpaidItems)
    await flushPromises()
    expect(formDialog(wrapper).text()).not.toContain('機票')
    expect(formDialog(wrapper).text()).not.toContain('沒有未繳期款')
    await submitForm(wrapper)
    expect(create).not.toHaveBeenCalled()

    september.resolve({ ...noUnpaidItems, dueMonth: '2026-09' })
    await flushPromises()
    await submitForm(wrapper)
    expect(create.mock.calls[0]![0]).toMatchObject({ dueMonth: '2026-09', amount: 3000, installmentPaymentIds: [] })
  })

  it('drops the previous selection and prefilled total when the card is cleared while loading', async () => {
    mockLists()
    const pending = deferred<typeof unpaidItems>()
    vi.spyOn(api.installments, 'unpaidItems')
      .mockResolvedValueOnce(unpaidItems)
      .mockReturnValueOnce(pending.promise)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    expect(amountValue(wrapper)).toBe('7090')

    await formDialog(wrapper).get('#withdrawal-due-month').setValue('2026-09')
    expect(amountValue(wrapper)).toBe('')
    await formDialog(wrapper).get('#withdrawal-card').setValue('')
    pending.resolve(unpaidItems)
    await flushPromises()

    expect(formDialog(wrapper).text()).not.toContain('機票')
    expect(formDialog(wrapper).text()).not.toContain('載入應繳期款中')
    expect(amountValue(wrapper)).toBe('')
  })

  it('treats a failed lookup as unknown, blocks submission and preselects payments after a retry', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems')
      .mockRejectedValueOnce(new ApiError({ status: 503, title: 'Unavailable', detail: null }))
      .mockResolvedValueOnce(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create').mockResolvedValue(transfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('7090')

    expect(formDialog(wrapper).text()).not.toContain('沒有未繳期款')
    await submitForm(wrapper)
    expect(create).not.toHaveBeenCalled()

    await formDialog(wrapper).findAll('button').find(button => button.text() === '重試')!.trigger('click')
    await flushPromises()
    await submitForm(wrapper)
    expect(create.mock.calls[0]![0]).toMatchObject({ amount: 7090, installmentPaymentIds: [81, 82], expectedSelectedTotal: 7090 })
  })

  it('never turns a rejected selection into an unlinked payment without a new amount', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems')
      .mockResolvedValueOnce(unpaidItems)
      .mockResolvedValueOnce(noUnpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValue(new ApiError({ status: 409, code: 'selection_changed', title: 'Conflict', detail: '部分期款已繳，請重新核對' }))
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('7000')

    await submitForm(wrapper)
    await submitForm(wrapper)

    expect(create).toHaveBeenCalledTimes(1)
    expect(amountValue(wrapper)).toBe('')
  })

  it('discards the pending confirmation once the amount changes', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValueOnce(overdraftError(-2000))
      .mockResolvedValueOnce(unlinkedTransfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)
    expect(wrapper.text()).toContain('確認扣款影響')
    expect(wrapper.text()).not.toContain('實付與勾選合計差額')

    await formDialog(wrapper).get('#withdrawal-amount').setValue('500')
    expect(wrapper.text()).not.toContain('確認扣款影響')
    await submitForm(wrapper)

    expect(create.mock.calls[1]![0]).toMatchObject({ amount: 500 })
    expect(create.mock.calls[1]![0]).not.toHaveProperty('confirmedResultingBalance')
  })

  it('retries an uncertain confirmed payment with the frozen content and key', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValueOnce(overdraftError(-2000))
      .mockRejectedValueOnce(new ApiError({ status: null, title: 'Network error', detail: null }))
      .mockResolvedValueOnce(unlinkedTransfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)
    await wrapper.findAll('button').find(button => button.text() === '確認並送出')!.trigger('click')
    await flushPromises()
    expect(formDialog(wrapper).text()).toContain('無法確認上一次送出是否完成')
    await submitForm(wrapper)

    expect(create).toHaveBeenCalledTimes(3)
    expect(create.mock.calls[1]![0]).toMatchObject({ confirmedResultingBalance: -2000, installmentPaymentIds: [] })
    expect(create.mock.calls[2]).toEqual(create.mock.calls[1])
  })

  it('locks the selection of an uncertain linked payment so it cannot be rebuilt as unlinked', async () => {
    mockLists()
    const lookup = vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const create = vi.spyOn(api.withdrawals, 'create')
      .mockRejectedValueOnce(new ApiError({ status: null, title: 'Network error', detail: null }))
      .mockResolvedValueOnce(transfer)
    const { wrapper } = mountPage()
    await flushPromises()
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    const lookups = lookup.mock.calls.length
    await submitForm(wrapper)

    const dialog = formDialog(wrapper)
    for (const control of [
      dialog.get('#withdrawal-card'),
      dialog.get('#withdrawal-due-month'),
      ...dialog.findAll('input[type="radio"]'),
      ...dialog.findAll('fieldset input[type="checkbox"]'),
    ]) expect(control.attributes('disabled')).toBeDefined()
    await submitForm(wrapper)

    expect(lookup).toHaveBeenCalledTimes(lookups)
    expect(create.mock.calls[1]).toEqual(create.mock.calls[0])
    expect(create.mock.calls[1]![0]).toMatchObject({ installmentPaymentIds: [81, 82], expectedSelectedTotal: 7090 })
  })

  it('marks unlinked transfers in the list and detail without totals, difference or overpayment hints', async () => {
    mockLists([unlinkedTransfer, transfer, createWithdrawal()])
    const { wrapper } = mountPage()
    await flushPromises()

    const rows = wrapper.findAll('tbody tr')
    expect(rows[0]!.text()).toContain('未關聯期款')
    expect(rows[0]!.text()).toContain('卡銀行 (5555)')
    expect(rows[1]!.text()).not.toContain('未關聯期款')
    expect(rows[2]!.text()).not.toContain('未關聯期款')

    await wrapper.get('button[aria-label="查看匯款明細 2026-08-02"]').trigger('click')
    const detail = wrapper.findAll('[role="dialog"]').find(dialog => dialog.text().includes('匯款明細'))!
    expect(detail.text()).toContain('未關聯期款')
    expect(detail.text()).toContain('卡銀行 (5555)')
    expect(detail.text()).toContain('2026-08')
    expect(detail.text()).toContain('NT$ 3,000')
    expect(detail.text()).not.toContain('勾選合計')
    expect(detail.text()).not.toContain('差額')
    expect(detail.text()).not.toContain('多繳')
  })

  it('discloses that deleting an unlinked transfer refunds the account without touching payments', async () => {
    mockLists([unlinkedTransfer])
    const remove = vi.spyOn(api.withdrawals, 'delete').mockResolvedValue(undefined)
    const { wrapper, toast } = mountPage()
    await flushPromises()

    await wrapper.get('button[aria-label="刪除 網路匯款 2026-08-02"]').trigger('click')
    const description = wrapper.findComponent(ConfirmDialog).props('description') as string
    expect(description).toContain('測試銀行 將加回 NT$ 3,000')
    expect(description).toContain('不影響任何期款')
    expect(description).not.toContain('恢復未繳')
    expect(description).not.toContain('合計')
    wrapper.findComponent(ConfirmDialog).vm.$emit('confirm')
    await flushPromises()

    expect(remove).toHaveBeenCalledWith(10)
    expect(toast.success).toHaveBeenCalledWith('匯款已刪除')
  })
})

const networkError = () => new ApiError({ status: null, title: 'Network error', detail: null, userMessage: '無法連線至伺服器，請稍後再試' })

// 建立後端要求確認差額的錯誤。
function differenceError(difference: number): ApiError {
  return new ApiError({
    status: 409,
    code: 'confirmation_required',
    title: 'Financial command conflict',
    detail: '請確認扣款影響後再送出',
    details: { currentBalance: 10000, resultingBalance: 3000, difference, currencyCode: 'TWD', requiresBalanceConfirmation: false, requiresDifferenceConfirmation: true },
  })
}

// 按下指定文字的按鈕並等待後續查詢與命令完成。
async function clickButton(wrapper: Wrapper, label: string): Promise<void> {
  await wrapper.findAll('button').find(button => button.text() === label)!.trigger('click')
  await flushPromises()
}

// 以重試按鈕所屬表單送出；元件未掛入文件時，點擊提交按鈕不會觸發原生 submit。
async function retryOriginal(wrapper: Wrapper): Promise<void> {
  expect(formDialog(wrapper).get('button[type="submit"]').text()).toBe('重試原匯款')
  await submitForm(wrapper)
}

const uncertainScenarios = [
  { name: 'linked', items: unpaidItems, amount: '7090', confirmation: null, expected: { installmentPaymentIds: [81, 82], expectedSelectedTotal: 7090 } },
  { name: 'unlinked', items: noUnpaidItems, amount: '3000', confirmation: null, expected: { installmentPaymentIds: [] } },
  { name: 'difference', items: unpaidItems, amount: '7000', confirmation: () => differenceError(-90), expected: { installmentPaymentIds: [81, 82], confirmedDifference: -90 } },
  { name: 'overdraft', items: noUnpaidItems, amount: '3000', confirmation: () => overdraftError(-2000), expected: { installmentPaymentIds: [], confirmedResultingBalance: -2000 } },
]
type UncertainScenario = typeof uncertainScenarios[number]

// 送出匯款（必要時先確認影響），讓首次結果因回應遺失而不明；回傳建立命令的 spy。
async function submitUncertain(wrapper: Wrapper, scenario: UncertainScenario) {
  const create = vi.spyOn(api.withdrawals, 'create')
  if (scenario.confirmation) create.mockRejectedValueOnce(scenario.confirmation())
  create.mockRejectedValueOnce(networkError())
  await openCreate(wrapper)
  await fillTransfer(wrapper)
  await formDialog(wrapper).get('#withdrawal-amount').setValue(scenario.amount)
  await formDialog(wrapper).get('#withdrawal-description').setValue('原說明')
  await submitForm(wrapper)
  if (scenario.confirmation) await clickButton(wrapper, '確認並送出')
  expect(create.mock.calls.at(-1)![0]).toMatchObject({ ...scenario.expected, description: '原說明' })
  return create
}

describe('uncertain card transfer protection', () => {
  afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
    clearCardTransferCommand()
    clearPrivacyMode()
    vi.restoreAllMocks()
  })

  it.each(uncertainScenarios)('keeps the original $name command when the description is edited before retrying', async scenario => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(scenario.items)
    const { wrapper } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, scenario)
    const original = structuredClone(create.mock.calls.at(-1))
    create.mockResolvedValueOnce(transfer)

    await formDialog(wrapper).get('#withdrawal-description').setValue('改過的說明')
    await submitForm(wrapper)

    expect(create.mock.calls.at(-1)).toEqual(original)
    expect(create).toHaveBeenCalledTimes(scenario.confirmation ? 3 : 2)
  })

  it.each(uncertainScenarios)('restores the original $name command after the form is closed and a new transfer is started', async scenario => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValueOnce(scenario.items).mockResolvedValue(noUnpaidItems)
    const { wrapper } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, scenario)
    const original = structuredClone(create.mock.calls.at(-1))
    const calls = create.mock.calls.length
    create.mockResolvedValueOnce(transfer)

    await formDialog(wrapper).findAll('button').find(button => ['取消', '暫時關閉'].includes(button.text()))!.trigger('click')
    await openCreate(wrapper)
    await formDialog(wrapper).get('input[type="radio"][value="CardTransfer"]').setValue(true)
    await flushPromises()
    expect(create).toHaveBeenCalledTimes(calls)
    expect((formDialog(wrapper).get('#withdrawal-description').element as HTMLInputElement).value).toBe('原說明')
    await submitForm(wrapper)

    expect(create.mock.calls.at(-1)).toEqual(original)
    expect(create).toHaveBeenCalledTimes(calls + 1)
  })

  // 建立可在提款頁與其他頁往返的 router。
  async function createWithdrawalsRouter() {
    const router = createTestRouter([
      { path: '/', component: { template: '<div />' } },
      { path: '/withdrawals', component: { template: '<div />' } },
    ])
    await router.push('/withdrawals')
    return router
  }

  const [linkedScenario, unlinkedScenario] = uncertainScenarios as [UncertainScenario, UncertainScenario]

  it('disables every control and close path while sending, and only allows a temporary close once uncertain', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(unpaidItems)
    const pending = deferred<Withdrawal>()
    const create = vi.spyOn(api.withdrawals, 'create').mockReturnValue(pending.promise)
    const { wrapper } = mountPage(undefined, undefined, true)
    await flushPromises()
    const body = new DOMWrapper(document.body)
    await openCreate(wrapper)
    await body.get('input[type="radio"][value="CardTransfer"]').setValue(true)
    await body.get('#withdrawal-bank-account').setValue('1')
    await body.get('#withdrawal-card').setValue('5')
    await body.get('#withdrawal-due-month').setValue('2026-08')
    await flushPromises()
    await body.get('form').trigger('submit')
    await body.get('form').trigger('submit')
    await flushPromises()

    const dialog = () => body.find('[role="dialog"]')
    // 依序嘗試取消、關閉按鈕、Escape 與遮罩。
    const tryClosing = [
      () => dialog().findAll('button').find(button => /取消|暫時關閉/.test(button.text()))!.trigger('click'),
      () => dialog().get('button[aria-label="關閉"]').trigger('click'),
      () => body.trigger('keydown', { key: 'Escape' }),
      () => body.get('.fixed.inset-0').trigger('pointerdown', { button: 0 }),
    ]
    const controls = dialog().findAll('form input, form select, form button')
    expect(controls).toHaveLength(13)
    for (const control of controls) expect(control.attributes('disabled'), control.html()).toBeDefined()
    for (const close of tryClosing) {
      await close()
      await flushPromises()
      expect(dialog().exists()).toBe(true)
    }
    expect(create).toHaveBeenCalledTimes(1)

    pending.reject(networkError())
    await flushPromises()
    for (const control of dialog().findAll('form input, form select')) expect(control.attributes('disabled')).toBeDefined()
    expect(dialog().text()).toContain('可能已扣款')
    for (const close of tryClosing) {
      await close()
      await flushPromises()
      expect(dialog().exists()).toBe(false)
      await wrapper.findAll('button').find(button => button.text() === '查看原匯款')!.trigger('click')
      await flushPromises()
      expect((dialog().get('#withdrawal-amount').element as HTMLInputElement).value).toBe('7090')
    }
    expect(create).toHaveBeenCalledTimes(1)
  })

  it('resumes the original from an unpaid group without requerying payments or applying the new preselection', async () => {
    mockLists()
    const lookup = vi.spyOn(api.installments, 'unpaidItems').mockResolvedValueOnce(unpaidItems).mockResolvedValue(noUnpaidItems)
    const router = await createWithdrawalsRouter()
    const { wrapper } = mountPage(undefined, router)
    await flushPromises()
    const create = await submitUncertain(wrapper, linkedScenario)
    await clickButton(wrapper, '暫時關閉')

    await requestCardPayment(router, { cardId: 6, dueMonth: '2026-09' })
    await flushPromises()

    const dialog = formDialog(wrapper)
    expect((dialog.get('#withdrawal-card').element as HTMLSelectElement).value).toBe('5')
    expect((dialog.get('#withdrawal-due-month').element as HTMLInputElement).value).toBe('2026-08')
    expect(dialog.findAll('fieldset input[type="checkbox"]').map(box => (box.element as HTMLInputElement).checked)).toEqual([true, true, true])
    expect(dialog.text()).toContain('機票')
    expect(dialog.find('[data-testid="balance-preview"]').exists()).toBe(false)
    expect(lookup).toHaveBeenCalledTimes(1)
    expect(create).toHaveBeenCalledTimes(1)
  })

  it('keeps the original across an ATM withdrawal from quick entry and a page remount', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const router = await createWithdrawalsRouter()
    const first = mountPage(undefined, router)
    await flushPromises()
    const create = await submitUncertain(first.wrapper, unlinkedScenario)
    const original = structuredClone(create.mock.calls[0])
    await clickButton(first.wrapper, '暫時關閉')

    create.mockResolvedValueOnce(createWithdrawal())
    await requestQuickEntry(router, 'withdrawal')
    await flushPromises()
    await fillAtm(first.wrapper, '200')
    await submitForm(first.wrapper)
    expect(create.mock.calls[1]![0]).toMatchObject({ kind: 'Atm', amount: 200 })
    expect(create.mock.calls[1]![1]).not.toBe(original![1])

    first.wrapper.unmount()
    const { wrapper, toast } = mountPage(undefined, router)
    await flushPromises()
    expect(create).toHaveBeenCalledTimes(2)
    create.mockResolvedValueOnce(unlinkedTransfer)
    await clickButton(wrapper, '查看原匯款')
    await retryOriginal(wrapper)

    expect(create.mock.calls[2]).toEqual(original)
    expect(toast.success).toHaveBeenCalledWith('匯款已建立')
    expect(wrapper.text()).not.toContain('查看原匯款')
  })

  it('masks the pending amount and requires unmasking before the original can be resumed', async () => {
    // 前面的案例會把遮蔽函式固定為常數；須在首次渲染前接回共用狀態，畫面才會追蹤切換。
    configureAmountMask(() => amountsHidden.value)
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, unlinkedScenario)
    await clickButton(wrapper, '暫時關閉')
    const notice = () => wrapper.get('section[aria-label="未確認的網路匯款"]').text()
    expect(notice()).toContain('NT$ 3,000')

    expect(toggleAmountsHidden()).toBe('toggled')
    await flushPromises()
    expect(notice()).not.toContain('3,000')
    await clickButton(wrapper, '查看原匯款')
    expect(wrapper.find('form').exists()).toBe(false)
    expect(toast.error).toHaveBeenLastCalledWith(expect.stringContaining('請先解除遮蔽'))

    toggleAmountsHidden()
    await clickButton(wrapper, '查看原匯款')
    expect(amountValue(wrapper)).toBe('3000')
    expect(create).toHaveBeenCalledTimes(1)
  })

  it('repeats the same command through consecutive failures, never resends after a failed refresh, then allows a new transfer', async () => {
    const list = mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, uncertainScenarios[3]!)
    const original = structuredClone(create.mock.calls[1])
    for (const status of [null, 504, 500]) {
      create.mockRejectedValueOnce(new ApiError({ status, title: 'Failure', detail: null }))
      await retryOriginal(wrapper)
      expect(create.mock.calls.at(-1)).toEqual(original)
      expect(formDialog(wrapper).text()).toContain('可能已扣款')
    }
    expect(create).toHaveBeenCalledTimes(5)

    create.mockResolvedValueOnce(unlinkedTransfer)
    list.mockRejectedValueOnce(new Error('refresh failed'))
    await retryOriginal(wrapper)
    expect(create.mock.calls.at(-1)).toEqual(original)
    expect(create).toHaveBeenCalledTimes(6)
    expect(toast.success).toHaveBeenCalledTimes(1)
    expect(toast.error).toHaveBeenLastCalledWith('提款已成功，但資料重新整理失敗，請稍後重試')
    expect(wrapper.find('form').exists()).toBe(false)

    create.mockResolvedValueOnce(unlinkedTransfer)
    await openCreate(wrapper)
    await fillTransfer(wrapper)
    await formDialog(wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(wrapper)
    expect(create).toHaveBeenCalledTimes(7)
    expect(create.mock.calls[6]![1]).not.toBe(original![1])
    expect(create.mock.calls[6]![0]).not.toHaveProperty('confirmedResultingBalance')
  })

  it('unlocks the form for correction with a new key only after a definite rejection', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, unlinkedScenario)
    create
      .mockRejectedValueOnce(new ApiError({ status: 404, title: 'Financial resource not found', detail: '銀行帳戶不存在' }))
      .mockResolvedValueOnce(unlinkedTransfer)
    await retryOriginal(wrapper)

    expect(toast.error).toHaveBeenLastCalledWith('銀行帳戶不存在')
    expect(formDialog(wrapper).text()).not.toContain('可能已扣款')
    expect(amountValue(wrapper)).toBe('3000')
    await formDialog(wrapper).get('#withdrawal-amount').setValue('2500')
    await submitForm(wrapper)

    expect(create.mock.calls[2]![0]).toMatchObject({ amount: 2500, description: '原說明' })
    expect(create.mock.calls[2]![1]).not.toBe(create.mock.calls[0]![1])
  })

  it('discloses a changed impact again instead of reusing the previous confirmation', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const { wrapper } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, uncertainScenarios[3]!)
    create.mockRejectedValueOnce(overdraftError(-2500)).mockResolvedValueOnce(unlinkedTransfer)
    await retryOriginal(wrapper)

    expect(create).toHaveBeenCalledTimes(3)
    expect(wrapper.text()).toContain('NT$ -2,500')
    await clickButton(wrapper, '確認並送出')
    expect(create.mock.calls[3]![0]).toMatchObject({ amount: 3000, confirmedResultingBalance: -2500 })
    expect(create.mock.calls[3]![1]).not.toBe(create.mock.calls[2]![1])
  })

  it.each([
    { status: 410, code: 'result_unavailable', detail: '此筆提款已刪除，不會重新建立' },
    { status: 409, code: 'idempotency_key_reused', detail: 'Idempotency-Key 已用於不同的請求' },
  ])('stops retrying and asks to check the records on $code', async problem => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const { wrapper, toast } = mountPage()
    await flushPromises()
    const create = await submitUncertain(wrapper, unlinkedScenario)
    create.mockRejectedValueOnce(new ApiError({ ...problem, title: 'Conflict' }))
    await retryOriginal(wrapper)

    expect(toast.error).toHaveBeenLastCalledWith(expect.stringContaining('請先核對提款與轉帳紀錄'))
    expect(wrapper.find('form').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('查看原匯款')
    expect(create).toHaveBeenCalledTimes(2)
  })

  it('reports a result that arrived while the page was unmounted, and restores the form for a required confirmation', async () => {
    mockLists()
    vi.spyOn(api.installments, 'unpaidItems').mockResolvedValue(noUnpaidItems)
    const pending = deferred<Withdrawal>()
    const create = vi.spyOn(api.withdrawals, 'create').mockReturnValueOnce(pending.promise).mockResolvedValueOnce(unlinkedTransfer)
    const first = mountPage()
    await flushPromises()
    await openCreate(first.wrapper)
    await fillTransfer(first.wrapper)
    await formDialog(first.wrapper).get('#withdrawal-amount').setValue('3000')
    await submitForm(first.wrapper)
    first.wrapper.unmount()
    pending.reject(overdraftError(-2000))
    await flushPromises()

    const { wrapper, toast } = mountPage()
    await flushPromises()
    expect(amountValue(wrapper)).toBe('3000')
    expect(wrapper.text()).toContain('確認扣款影響')
    expect(create).toHaveBeenCalledTimes(1)
    await clickButton(wrapper, '確認並送出')

    expect(create.mock.calls[1]![0]).toMatchObject({ amount: 3000, confirmedResultingBalance: -2000 })
    expect(toast.success).toHaveBeenCalledWith('匯款已建立')
  })
})
