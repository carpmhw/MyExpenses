import type {
  Category,
  CreditCard,
  PaymentMethod,
  RecurringConfirmRequest,
  RecurringIntervalUnit,
  RecurringPendingItem,
  RecurringRuleKind,
  RecurringRuleStatus,
} from '../types'
import { isCreditCardPaymentMethod } from './transactionForm'

export const recurringKindLabels: Record<RecurringRuleKind, string> = {
  Expense: '一般支出',
  Income: '一般收入',
  CreditCard: '刷卡',
}

export const recurringStatusLabels: Record<RecurringRuleStatus, string> = {
  Active: '進行中',
  Paused: '已暫停',
  Ended: '已結束',
  Terminated: '已終止',
}

const monthPresets: Record<number, string> = { 1: '每月', 3: '每季', 6: '每半年', 12: '每年' }

/** 節奏的中文說明；3、6、12 個月以季、半年、年呈現，與後端以月倍數計算一致。 */
export function describeCadence(unit: RecurringIntervalUnit, count: number): string {
  if (unit === 'Week') return count === 1 ? '每週' : `每 ${count} 週`
  return monthPresets[count] ?? `每 ${count} 個月`
}

/**
 * 以待辦內容組出確認草稿：日期預填原到期日，其餘取該期生效的規則版本。
 * 已失效的參照清空並要求重選，不默換成其他選項；草稿只套用這一次，不回寫規則。
 */
export function createConfirmDraft(item: RecurringPendingItem): RecurringConfirmRequest {
  return {
    amount: item.amount,
    date: item.dueDate,
    description: item.description,
    categoryId: item.references.category === 'Invalid' ? null : item.categoryId,
    paymentMethodId: item.references.paymentMethod === 'Invalid' ? null : item.paymentMethodId,
    cardId: item.references.card === 'Invalid' ? null : item.cardId,
    notes: item.notes,
  }
}

/** 依記帳類型列出可選的類別、支付方式與信用卡；信用卡支付方式不適用一般收支。 */
export function recurringReferenceOptions(
  kind: RecurringRuleKind,
  references: { categories: Category[]; paymentMethods: PaymentMethod[]; creditCards: CreditCard[] },
) {
  const categoryType = kind === 'Income' ? 'Income' : 'Expense'
  return {
    categories: references.categories
      .filter(category => category.type === categoryType)
      .map(category => ({ value: category.id, label: category.name })),
    paymentMethods: references.paymentMethods
      .filter(method => !isCreditCardPaymentMethod(method))
      .map(method => ({ value: method.id, label: method.name })),
    creditCards: references.creditCards.map(card => ({ value: card.id, label: `${card.bankName} (${card.lastFourDigits})` })),
  }
}
