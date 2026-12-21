import type { Category, PaymentMethod, TransactionTemplate, TransactionTemplateKind, TransactionTemplateRequest } from '../types'
import { isCreditCardPaymentMethod, type TransactionFormValues, type TransactionType } from './transactionForm'

export const templateKindLabels: Record<TransactionTemplateKind, string> = {
  Expense: '一般支出',
  Income: '一般收入',
  CreditCard: '刷卡',
}

/** 另存範本時由表單提供的內容；名稱由使用者另外輸入。 */
export type TemplateDraft = Omit<TransactionTemplateRequest, 'name'>

/**
 * 以一般收支範本建立新增草稿：日期一律為傳入的業務今日，不帶任何交易身分或冪等資訊。
 * 未指定類別才套用既有預設（第一個同型別類別）；已失效的類別清空並要求重選，不默換成預設。
 * 已失效的支付方式保留原 ID，讓表單驗證擋下送出，使用者必須重選或明確改為不指定。
 */
export function createTransactionFromTemplate(
  template: TransactionTemplate,
  today: string,
  categories: Category[],
  paymentMethods: PaymentMethod[],
): { values: TransactionFormValues; notices: string[] } {
  const type = template.kind as TransactionType
  const notices: string[] = []
  let categoryId: number | null
  if (template.categoryId === null) {
    categoryId = categories.find(category => category.type === type)?.id ?? null
  } else {
    categoryId = categories.find(category => category.id === template.categoryId && category.type === type)?.id ?? null
    if (categoryId === null) notices.push('範本指定的類別已失效，請重新選擇。')
  }
  const paymentMethod = paymentMethods.find(item => item.id === template.paymentMethodId)
  if (template.paymentMethodId !== null && (!paymentMethod || isCreditCardPaymentMethod(paymentMethod)))
    notices.push('範本指定的支付方式已失效，請重新選擇或改為不指定。')
  return {
    values: {
      type,
      amount: template.amount ?? 0,
      date: today,
      categoryId,
      description: template.description ?? '',
      notes: template.notes ?? '',
      paymentMethodId: template.paymentMethodId,
    },
    notices,
  }
}

/** 把一般收支表單目前的值轉成範本內容；未填金額或信用卡支付方式不保存。 */
export function templateDraftFromTransaction(values: TransactionFormValues, paymentMethods: PaymentMethod[]): TemplateDraft {
  const paymentMethod = paymentMethods.find(item => item.id === values.paymentMethodId)
  return {
    kind: values.type,
    amount: Number.isFinite(values.amount) && values.amount > 0 ? values.amount : null,
    categoryId: values.categoryId,
    paymentMethodId: paymentMethod && !isCreditCardPaymentMethod(paymentMethod) ? paymentMethod.id : null,
    cardId: null,
    description: values.description.trim() || null,
    notes: values.notes.trim() || null,
    periods: null,
  }
}

/** 刷卡表單中可保存為範本的欄位；刷卡日期、交易關聯與付款進度刻意不含。 */
export interface CardTemplateSource {
  cardId: number | null
  totalAmount: number
  periods: number
  description: string
  categoryId: number | null
}

/** 把刷卡表單目前的值轉成範本內容；期數不合法時交由伺服器回欄位錯誤。 */
export function templateDraftFromCard(values: CardTemplateSource): TemplateDraft {
  return {
    kind: 'CreditCard',
    amount: Number.isFinite(values.totalAmount) && values.totalAmount > 0 ? values.totalAmount : null,
    categoryId: values.categoryId,
    paymentMethodId: null,
    cardId: values.cardId,
    description: values.description.trim() || null,
    notes: null,
    periods: values.periods,
  }
}

/** 範本是否有已失效的參照，供列表與選單標示「需處理」。 */
export function templateNeedsAttention(template: TransactionTemplate): boolean {
  return Object.values(template.references).includes('Invalid')
}
