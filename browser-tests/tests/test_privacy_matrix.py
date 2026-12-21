from __future__ import annotations

import re
from urllib.parse import urlparse

import pytest
from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json, route_reference_options


UNIQUE = 987654.32
# 未遮蔽時應出現的文字，以及遮蔽後在畫面與可存取樹中都不可出現的樣式（含千分位與否、不同幣別格式）。
UNIQUE_TEXT = "987,654.32"
LEAK = re.compile(r"987[,.]?654")

CARD = {"id": 5, "bankName": "隱私銀行", "lastFourDigits": "5555", "cardNetwork": "Visa", "statementDay": 1, "dueDay": 15, "creditLimit": UNIQUE, "notes": None, "createdAt": "", "updatedAt": ""}
ACCOUNT = {"id": 3, "bankName": "隱私銀行", "accountNumber": "12345", "currencyCode": "TWD", "balance": UNIQUE, "accountType": "活期", "createdAt": "", "updatedAt": "", "convertedBalance": UNIQUE}
CATEGORY = {"id": 1, "name": "餐飲", "type": "Expense", "icon": "", "color": "#4F759D", "sortOrder": 1}


def privacy_api(route: Route) -> None:
    """以同一個獨特金額回應各財務 API，讓遮蔽前後可逐路由比對畫面與可存取樹。"""
    path = urlparse(route.request.url).path
    if route.request.method != "GET":
        route.fallback()
        return
    page = {"total": 1, "page": 1, "pageSize": 15}
    if path.endswith("/reports/dashboard-summary"):
        route_json(route, {"totalWithdrawals": UNIQUE, "withdrawalCount": 1, "totalExpenses": UNIQUE, "expenseCount": 1, "disposableBalance": UNIQUE, "installmentDueAmount": UNIQUE, "installmentDuePaymentCount": 1, "activeInstallmentCount": 1, "previousDisposableBalance": 1, "baseCurrency": "TWD", "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "conversionAvailable": True})
    elif path.endswith("/installments/unpaid-groups"):
        route_json(route, {"items": [{"cardId": 5, "cardBankName": "隱私銀行", "cardLastFourDigits": "5555", "dueMonth": "2026-12", "earliestDueDate": "2026-12-20", "count": 1, "amount": UNIQUE}], "groupCount": 1, "paymentCount": 1, "totalAmount": UNIQUE, "recentThrough": "2027-01-31", "recentAmount": UNIQUE})
    elif path.endswith("/transactions"):
        route_json(route, {**page, "items": [{"id": 1, "type": "Expense", "amount": UNIQUE, "date": "2026-12-01", "description": "隱私測試", "notes": None, "categoryId": 1, "paymentMethodId": None, "createdAt": "2026-12-01T00:00:00Z", "category": CATEGORY, "paymentMethod": None}], "summary": {"totalAmount": UNIQUE, "totalIncome": 0, "totalExpense": UNIQUE, "count": 1, "dailyAverage": UNIQUE, "maxAmount": UNIQUE}})
    elif path.endswith("/withdrawals"):
        route_json(route, {**page, "items": [{"id": 1, "kind": "Atm", "bankAccountId": 3, "bankAccount": ACCOUNT, "amount": UNIQUE, "date": "2026-12-01", "description": "隱私提款", "balanceApplied": True, "appliedCurrencyCode": "TWD", "cardId": None, "card": None, "dueMonth": None, "selectedTotal": None, "difference": None, "payments": []}], "summary": {"totalAmount": UNIQUE, "count": 1, "averageAmount": UNIQUE, "maxAmount": UNIQUE, "baseCurrency": "TWD", "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "conversionAvailable": True, "totalAmountInBaseCurrency": UNIQUE, "atmAmount": UNIQUE, "atmCount": 1, "cardTransferAmount": 0, "cardTransferCount": 0}})
    elif path.endswith("/installments"):
        route_json(route, {**page, "items": [{"id": 7, "transactionId": None, "cardId": 5, "card": CARD, "totalAmount": UNIQUE, "periods": 1, "perPeriod": UNIQUE, "remainingPeriods": 1, "status": "Active", "purchaseDate": "2026-12-01", "createdAt": "2026-12-01T00:00:00Z", "description": "隱私消費", "transaction": None, "payments": []}], "summary": {"totalCount": 1, "activeCount": 1, "dueAmount": UNIQUE, "duePaymentCount": 1}})
    elif path.endswith("/credit-cards"):
        route_reference_options(route, [CARD])
    elif path.endswith("/bank-accounts"):
        route_json(route, {**page, "items": [ACCOUNT], "baseCurrency": "TWD", "totalBalanceInBaseCurrency": UNIQUE, "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "conversionAvailable": True})
    elif path.endswith("/snapshots"):
        route_json(route, {**page, "items": [{"id": 1, "name": "隱私快照", "snapshotDate": "2026-12-01T00:00:00Z", "notes": None, "totalAssets": UNIQUE, "totalLiabilities": 0, "totalNetWorth": UNIQUE, "netWorthBasis": "AssetsMinusLiabilities", "totalBankBalance": UNIQUE, "totalStockValue": 0, "totalStockCost": 0, "bankDetails": [], "stockDetails": [], "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "isMonthEnd": False}]})
    elif path.endswith("/snapshots/trend"):
        route_json(route, [{"snapshotId": 1, "snapshotDate": "2026-12-01T00:00:00Z", "name": "隱私快照", "totalAssets": UNIQUE, "totalNetWorth": UNIQUE, "totalBankBalance": UNIQUE, "totalStockValue": 0}])
    elif path.endswith("/reports/category-distribution"):
        route_json(route, [{"categoryId": 1, "categoryName": "餐飲", "color": "#4F759D", "icon": "", "total": UNIQUE, "percentage": 100}])
    elif path.endswith("/period-summaries"):
        route_json(route, {**page, "items": [{"id": 9, "periodType": "Monthly", "year": 2026, "month": 11, "isBackfilled": False, "generatedAtUtc": "2026-12-01T00:00:00Z", "isRead": True, "income": UNIQUE, "expense": UNIQUE}], "nextScheduledAtUtc": "2026-12-31T15:50:00Z"})
    else:
        route.fallback()


ROUTES = [
    "/dashboard",
    "/transactions",
    "/withdrawals",
    "/installments",
    "/credit-cards",
    "/bank-accounts",
    "/snapshots",
    "/reports?tab=category",
    "/summaries",
]


def assert_no_amount(page: Page) -> None:
    """畫面文字與可存取樹（含 aria-label、title 衍生名稱）都不可出現測試金額。"""
    expect(page.locator("body")).not_to_contain_text(LEAK)
    snapshot = page.locator("body").aria_snapshot()
    assert not LEAK.search(snapshot), snapshot
    titles = page.evaluate("() => [...document.querySelectorAll('[title],[aria-label]')].map(el => (el.getAttribute('title') ?? '') + (el.getAttribute('aria-label') ?? '')).join('|')")
    assert not LEAK.search(titles), titles


@pytest.mark.parametrize("path", ROUTES)
def test_route_amounts_visible_then_masked_after_reload(mocked_page: Page, path: str) -> None:
    """逐路由：未遮蔽基準可見獨特金額；開啟遮蔽後重新整理，畫面與可存取樹都不含該金額。"""
    mocked_page.route("**/api/**", privacy_api)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(path)
    expect(mocked_page.locator("body")).to_contain_text(UNIQUE_TEXT)

    toggle = mocked_page.get_by_role("button", name="隱藏金額")
    toggle.click()
    expect(toggle).to_have_attribute("aria-pressed", "true")
    assert_no_amount(mocked_page)
    mocked_page.reload()
    expect(mocked_page.get_by_role("button", name="隱藏金額")).to_have_attribute("aria-pressed", "true")
    mocked_page.wait_for_load_state("networkidle")
    assert_no_amount(mocked_page)


def test_masking_persists_across_pages_and_blocks_amount_forms(mocked_page: Page) -> None:
    """遮蔽跨頁維持；遮蔽中不能開啟含金額的新增表單，解除後恢復顯示。"""
    mocked_page.route("**/api/**", privacy_api)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/transactions")
    mocked_page.get_by_role("button", name="隱藏金額").click()
    mocked_page.get_by_role("link", name="提款與轉帳").click()
    mocked_page.wait_for_load_state("networkidle")
    assert_no_amount(mocked_page)

    mocked_page.get_by_role("button", name="+ 新增提款與轉帳").click()
    expect(mocked_page.get_by_role("dialog")).to_have_count(0)
    expect(mocked_page.get_by_role("region", name="通知")).to_contain_text("請先解除遮蔽")

    mocked_page.get_by_role("button", name="隱藏金額").click()
    expect(mocked_page.locator("body")).to_contain_text(UNIQUE_TEXT)


def test_open_amount_draft_blocks_switching_and_keeps_input(mocked_page: Page) -> None:
    """含金額的草稿開啟時無法切換遮蔽，輸入保留；取消後才可切換。"""
    mocked_page.route("**/api/**", privacy_api)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/withdrawals")
    mocked_page.get_by_role("button", name="+ 新增提款與轉帳").click()
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    amount = dialog.locator('input[type="number"]').first
    amount.fill("4321")
    mocked_page.keyboard.press("Escape")
    expect(dialog).to_be_hidden()

    mocked_page.get_by_role("button", name="+ 新增提款與轉帳").click()
    dialog.locator('input[type="number"]').first.fill("4321")
    mocked_page.evaluate("() => document.querySelector('aside button[aria-pressed]').click()")
    # 對話框開啟時 radix 會把背景（含通知區）自可存取樹隱藏，因此以文字確認提示出現。
    expect(mocked_page.get_by_text("請先完成或取消目前含金額的編輯", exact=False)).to_be_visible()
    expect(dialog.locator('input[type="number"]').first).to_have_value("4321")
    expect(mocked_page.locator("aside button[aria-pressed]")).to_have_attribute("aria-pressed", "false")
