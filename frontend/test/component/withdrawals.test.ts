import { afterEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { ApiError, api } from '../../src/api'
import WithdrawalsPage from '../../src/pages/withdrawals/index.vue'
import ConfirmDialog from '../../src/components/ui/ConfirmDialog.vue'
import Icon from '../../src/components/ui/Icon.vue'
import type { BankAccountListResponse, Withdrawal, WithdrawalListResponse } from '../../src/types'
import { createTestRouter, mountWithAppProviders } from '../support/render'
import { deferred } from '../support/deferred'
import { requestCardPayment } from '../../src/composables/useQuickEntry'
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
function mountPage(toast = { success: vi.fn(), error: vi.fn() }, router = createTestRouter()) {
  const result = {
    toast,
    wrapper: mount(WithdrawalsPage, {
      global: {
        plugins: [router],
        stubs: {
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

describe('withdrawal query reliability', () => {
  afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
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
