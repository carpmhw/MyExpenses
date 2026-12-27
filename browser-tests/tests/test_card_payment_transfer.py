from __future__ import annotations

import json
import re
from typing import Any
from urllib.parse import parse_qs, urlparse

import pytest
from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json


CARD = {"id": 5, "bankName": "卡銀行", "lastFourDigits": "5555", "cardNetwork": "VISA", "statementDay": 1, "dueDay": 20, "creditLimit": 100000, "notes": None, "createdAt": "", "updatedAt": ""}
VIEWPORTS = {"desktop": {"width": 1280, "height": 900}, "mobile": {"width": 390, "height": 844}}


class FakeLedger:
    """以記憶體模擬帳戶餘額、期款與匯款關聯，讓瀏覽器流程能核對帳戶、首頁與時程是否一致。"""

    def __init__(self, *, with_payments: bool = True) -> None:
        """建立 50,000 元 TWD 帳戶；預設含同卡同月兩筆未繳期款，也可模擬從無交易的卡片。"""
        self.balance = 50000.0
        self.payments = [] if not with_payments else [
            {"id": 81, "installmentId": 7, "period": 1, "periods": 3, "amount": 3000.0, "dueDate": "2026-12-20", "description": "耳機", "isPaid": False, "paidDate": None, "linkedWithdrawalId": None},
            {"id": 82, "installmentId": 8, "period": 1, "periods": 1, "amount": 4090.0, "dueDate": "2026-12-20", "description": "機票", "isPaid": False, "paidDate": None, "linkedWithdrawalId": None},
        ]
        self.withdrawals: list[dict[str, Any]] = []
        self.posts: list[dict[str, Any]] = []
        self.keys: list[str] = []
        self.receipts: dict[str, tuple[dict[str, Any], dict[str, Any]]] = {}
        self.lose_next_response = False

    def account(self) -> dict[str, Any]:
        """回傳目前帳戶狀態。"""
        return {"id": 1, "bankName": "薪轉銀行", "accountNumber": "12345", "currencyCode": "TWD", "balance": self.balance, "accountType": "活期", "createdAt": "2026-01-01T00:00:00Z", "updatedAt": "2026-12-01T00:00:00Z", "convertedBalance": self.balance}

    def unpaid(self) -> list[dict[str, Any]]:
        """列出未繳期款。"""
        return [payment for payment in self.payments if not payment["isPaid"]]

    def installment(self, installment_id: int) -> dict[str, Any]:
        """以目前期款狀態組出分期與付款時程。"""
        payments = [payment for payment in self.payments if payment["installmentId"] == installment_id]
        total = sum(payment["amount"] for payment in payments)
        remaining = sum(1 for payment in payments if not payment["isPaid"])
        return {
            "id": installment_id, "transactionId": None, "cardId": 5, "card": CARD, "totalAmount": total,
            "periods": payments[0]["periods"], "perPeriod": payments[0]["amount"], "remainingPeriods": remaining,
            "status": "Active" if remaining else "PaidOff", "purchaseDate": "2026-11-25", "createdAt": "2026-11-25T00:00:00Z",
            "description": payments[0]["description"], "transaction": None,
            "payments": [{key: payment[key] for key in ("id", "installmentId", "period", "amount", "paidDate", "dueDate", "isPaid", "linkedWithdrawalId")} for payment in payments],
        }

    def handle(self, route: Route) -> None:
        """依路徑與方法回應財務 API，未涵蓋的請求交給共用 mock。"""
        request = route.request
        url = urlparse(request.url)
        path = url.path
        if path == "/api/installments/unpaid-groups":
            unpaid = self.unpaid()
            groups = [] if not unpaid else [{"cardId": 5, "cardBankName": "卡銀行", "cardLastFourDigits": "5555", "dueMonth": "2026-12", "earliestDueDate": "2026-12-20", "count": len(unpaid), "amount": sum(item["amount"] for item in unpaid)}]
            total = sum(item["amount"] for item in unpaid)
            route_json(route, {"items": groups, "groupCount": len(groups), "paymentCount": len(unpaid), "totalAmount": total, "recentThrough": "2027-01-31", "recentAmount": total})
        elif path == "/api/installments/unpaid-items":
            assert parse_qs(url.query) == {"cardId": ["5"], "dueMonth": ["2026-12"]}
            items = [{"paymentId": p["id"], "installmentId": p["installmentId"], "period": p["period"], "periods": p["periods"], "amount": p["amount"], "dueDate": p["dueDate"], "description": p["description"], "purchaseDate": "2026-11-25", "transactionId": None, "cardId": 5} for p in self.unpaid()]
            route_json(route, {"cardId": 5, "dueMonth": "2026-12", "items": items, "count": len(items), "totalAmount": sum(item["amount"] for item in items)})
        elif re.fullmatch(r"/api/installments/\d+", path):
            route_json(route, self.installment(int(path.rsplit("/", 1)[1])))
        elif path == "/api/installments":
            items = [self.installment(installment_id) for installment_id in sorted({p["installmentId"] for p in self.payments})]
            route_json(route, {"items": items, "total": len(items), "page": 1, "pageSize": 15, "summary": {"totalCount": len(items), "activeCount": len(items), "dueAmount": 0, "duePaymentCount": 0}})
        elif path == "/api/credit-cards":
            route_json(route, {"items": [CARD], "total": 1, "page": 1, "pageSize": 100})
        elif path == "/api/bank-accounts":
            route_json(route, {"items": [self.account()], "total": 1, "page": 1, "pageSize": 100, "baseCurrency": "TWD", "totalBalanceInBaseCurrency": self.balance, "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "conversionAvailable": True})
        elif path == "/api/withdrawals" and request.method == "GET":
            total = sum(item["amount"] for item in self.withdrawals)
            route_json(route, {"items": self.withdrawals, "total": len(self.withdrawals), "page": 1, "pageSize": 15, "summary": {"totalAmount": total, "count": len(self.withdrawals), "averageAmount": total / max(len(self.withdrawals), 1), "maxAmount": total, "baseCurrency": "TWD", "exchangeRateUpdatedAt": None, "exchangeRateIsStale": False, "conversionAvailable": True, "totalAmountInBaseCurrency": total, "atmAmount": 0, "atmCount": 0, "cardTransferAmount": total, "cardTransferCount": len(self.withdrawals)}})
        elif path == "/api/withdrawals" and request.method == "POST":
            self.create(route)
        elif re.fullmatch(r"/api/withdrawals/\d+", path) and request.method == "DELETE":
            self.delete(route, int(path.rsplit("/", 1)[1]))
        else:
            route.fallback()

    def create(self, route: Route) -> None:
        """模擬伺服器重驗勾選、要求差額確認，確認後扣實付並逐期結清；空清單只扣實付且不得帶合計。
        同鍵同內容回放原結果；lose_next_response 模擬已入帳但回應遺失。"""
        body = json.loads(route.request.post_data or "{}")
        key = route.request.headers.get("idempotency-key")
        assert key
        self.posts.append(body)
        self.keys.append(key)
        if key in self.receipts:
            original, stored = self.receipts[key]
            assert original == body
            route_json(route, stored, 201)
            return
        selected = [payment for payment in self.payments if payment["id"] in body["installmentPaymentIds"]]
        if selected:
            total = sum(payment["amount"] for payment in selected)
            assert body["expectedSelectedTotal"] == total
            difference = body["amount"] - total
        else:
            assert "expectedSelectedTotal" not in body and "confirmedDifference" not in body
            total = difference = None
        if difference and body.get("confirmedDifference") != difference:
            route_json(route, {"title": "Financial command conflict", "status": 409, "detail": "請確認扣款影響後再送出", "code": "confirmation_required", "currentBalance": self.balance, "deduction": body["amount"], "resultingBalance": self.balance - body["amount"], "currencyCode": "TWD", "selectedTotal": total, "difference": difference, "requiresBalanceConfirmation": False, "requiresDifferenceConfirmation": True}, 409)
            return
        withdrawal_id = 31 + len(self.withdrawals)
        self.balance -= body["amount"]
        for payment in selected:
            payment.update(isPaid=True, paidDate=body["date"], linkedWithdrawalId=withdrawal_id)
        account = self.account()
        withdrawal = {
            "id": withdrawal_id, "kind": "CardTransfer", "amount": body["amount"], "date": body["date"], "description": body.get("description"),
            "bankAccountId": 1, "bankAccount": {key: account[key] for key in ("id", "bankName", "accountNumber", "currencyCode", "balance", "updatedAt")},
            "balanceApplied": True, "appliedCurrencyCode": "TWD", "cardId": 5, "card": {"id": 5, "bankName": "卡銀行", "lastFourDigits": "5555"},
            "dueMonth": body["dueMonth"], "selectedTotal": total, "difference": difference,
            "payments": [{"installmentPaymentId": p["id"], "installmentId": p["installmentId"], "period": p["period"], "periods": p["periods"], "amount": p["amount"], "dueDate": p["dueDate"], "description": p["description"]} for p in selected],
        }
        self.withdrawals = [withdrawal, *self.withdrawals]
        self.receipts[key] = (body, withdrawal)
        if self.lose_next_response:
            self.lose_next_response = False
            route.abort("connectionreset")
            return
        route_json(route, withdrawal, 201)

    def delete(self, route: Route, withdrawal_id: int) -> None:
        """撤銷匯款：加回實付並只還原其關聯期款。"""
        withdrawal = next(item for item in self.withdrawals if item["id"] == withdrawal_id)
        self.balance += withdrawal["amount"]
        for payment in self.payments:
            if payment["linkedWithdrawalId"] == withdrawal_id:
                payment.update(isPaid=False, paidDate=None, linkedWithdrawalId=None)
        self.withdrawals = [item for item in self.withdrawals if item["id"] != withdrawal_id]
        route.fulfill(status=204, body="")


@pytest.mark.parametrize("viewport", ["desktop", "mobile"])
def test_pay_unpaid_group_by_transfer_then_undo(mocked_page: Page, viewport: str) -> None:
    """從應繳群組進入匯款、確認少繳差額後結清，再撤銷還原；帳戶、首頁與時程都需一致。"""
    ledger = FakeLedger()
    mocked_page.route("**/api/**", ledger.handle)
    mocked_page.set_viewport_size(VIEWPORTS[viewport])

    mocked_page.goto("/installments")
    unpaid = mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")
    expect(unpaid).to_contain_text("非銀行正式帳單")
    expect(unpaid).to_contain_text("NT$ 7,090")
    unpaid.get_by_role("button", name="繳納 卡銀行 (5555) 2026-12 卡費").click()

    expect(mocked_page).to_have_url(re.compile(r"/withdrawals"))
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    expect(dialog).to_be_visible()
    expect(dialog.get_by_label("網路匯款（繳卡費）")).to_be_checked()
    expect(dialog.get_by_label("信用卡")).to_have_value("5")
    expect(dialog.get_by_label("截止月份")).to_have_value("2026-12")
    expect(dialog.get_by_label("實付金額")).to_have_value("7090")
    dialog.get_by_label("實付金額").fill("7000")
    dialog.get_by_label("銀行帳戶").select_option("1")
    expect(dialog).to_contain_text("差額 NT$ -90")
    dialog.get_by_role("button", name="儲存").click()

    confirm = mocked_page.get_by_role("dialog", name="確認扣款影響")
    expect(confirm).to_contain_text("NT$ -90")
    confirm.get_by_role("button", name="確認並送出").click()
    expect(confirm).to_be_hidden()
    expect(dialog).to_be_hidden()
    assert len(ledger.posts) == 2
    assert ledger.posts[1]["confirmedDifference"] == -90
    assert sorted(ledger.posts[1]["installmentPaymentIds"]) == [81, 82]
    expect(mocked_page.get_by_role("table", name="提款與轉帳紀錄")).to_contain_text("網路匯款")

    mocked_page.goto("/bank-accounts")
    expect(mocked_page.locator("body")).to_contain_text("43,000")
    mocked_page.goto("/dashboard")
    expect(mocked_page.get_by_test_id("dashboard-block-upcomingBills")).to_contain_text("目前沒有未繳應付款")
    mocked_page.goto("/installments")
    expect(mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")).to_contain_text("目前無未繳應付款")
    mocked_page.get_by_role("button", name="檢視 耳機 的付款時程").click()
    schedule = mocked_page.get_by_role("dialog", name="付款時程")
    expect(schedule).to_contain_text("匯款已繳")
    expect(schedule.get_by_role("link", name="查看匯款紀錄")).to_be_visible()
    expect(schedule.get_by_role("button", name="取消已繳")).to_have_count(0)
    mocked_page.keyboard.press("Escape")

    mocked_page.goto("/withdrawals")
    mocked_page.get_by_role("button", name=re.compile(r"^刪除 網路匯款")).click()
    alert = mocked_page.get_by_role("alertdialog")
    expect(alert).to_contain_text("薪轉銀行 將加回 NT$ 7,000")
    expect(alert).to_contain_text("2 筆期款")
    alert.get_by_role("button", name=re.compile("確認|刪除")).click()
    expect(mocked_page.get_by_role("table", name="提款與轉帳紀錄")).not_to_contain_text("網路匯款")

    mocked_page.goto("/bank-accounts")
    expect(mocked_page.locator("body")).to_contain_text("50,000")
    mocked_page.goto("/installments")
    expect(mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")).to_contain_text("NT$ 7,090")


@pytest.mark.parametrize("viewport", ["desktop", "mobile"])
def test_record_payment_for_card_without_transactions_then_undo(mocked_page: Page, viewport: str) -> None:
    """從無交易的卡片可直接記錄實付卡費，依卡片查得紀錄，刪除後只還原帳戶餘額。"""
    ledger = FakeLedger(with_payments=False)
    mocked_page.route("**/api/**", ledger.handle)
    mocked_page.set_viewport_size(VIEWPORTS[viewport])

    mocked_page.goto("/withdrawals")
    mocked_page.get_by_role("button", name="新增提款與轉帳").click()
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    dialog.get_by_label("網路匯款（繳卡費）").check()
    dialog.get_by_label("信用卡").select_option("5")
    dialog.get_by_label("截止月份").fill("2026-12")
    dialog.get_by_label("截止月份").press("Tab")
    expect(dialog).to_contain_text("此卡此月份沒有未繳期款，可直接輸入實付金額記錄繳款。")
    dialog.get_by_label("實付金額").fill("3000")
    dialog.get_by_label("銀行帳戶").select_option("1")
    expect(dialog.get_by_test_id("balance-preview")).to_contain_text("47,000")
    dialog.get_by_role("button", name="儲存").click()
    expect(dialog).to_be_hidden()
    assert len(ledger.posts) == 1
    assert ledger.posts[0]["installmentPaymentIds"] == []
    assert ledger.posts[0]["amount"] == 3000

    mocked_page.get_by_role("search").get_by_label("信用卡").select_option("5")
    table = mocked_page.get_by_role("table", name="提款與轉帳紀錄")
    expect(table).to_contain_text("未關聯期款")
    expect(table).to_contain_text("卡銀行 (5555)")
    mocked_page.get_by_role("button", name=re.compile(r"^查看匯款明細")).click()
    detail = mocked_page.get_by_role("dialog", name="匯款明細")
    expect(detail).to_contain_text("實付 NT$ 3,000")
    expect(detail).to_contain_text("未關聯期款")
    expect(detail).not_to_contain_text("差額")
    mocked_page.keyboard.press("Escape")
    expect(detail).to_be_hidden()
    mocked_page.goto("/bank-accounts")
    expect(mocked_page.locator("body")).to_contain_text("47,000")

    mocked_page.goto("/withdrawals")
    mocked_page.get_by_role("button", name=re.compile(r"^刪除 網路匯款")).click()
    alert = mocked_page.get_by_role("alertdialog")
    expect(alert).to_contain_text("薪轉銀行 將加回 NT$ 3,000")
    expect(alert).to_contain_text("不影響任何期款")
    alert.get_by_role("button", name=re.compile("確認|刪除")).click()
    expect(table).not_to_contain_text("網路匯款")
    mocked_page.goto("/bank-accounts")
    expect(mocked_page.locator("body")).to_contain_text("50,000")


def test_record_payment_while_keeping_payments_unpaid(mocked_page: Page) -> None:
    """有未繳期款時可取消全選只記錄扣款，提示期款維持未繳，送出後應繳群組金額不變。"""
    ledger = FakeLedger()
    mocked_page.route("**/api/**", ledger.handle)

    mocked_page.goto("/installments")
    unpaid = mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")
    unpaid.get_by_role("button", name="繳納 卡銀行 (5555) 2026-12 卡費").click()
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    expect(dialog.get_by_label("實付金額")).to_have_value("7090")
    dialog.get_by_label("全選（2 筆）").uncheck()
    expect(dialog.get_by_label("實付金額")).to_have_value("")
    expect(dialog).to_contain_text("期款維持未繳")
    dialog.get_by_label("實付金額").fill("3000")
    dialog.get_by_label("銀行帳戶").select_option("1")
    expect(dialog).not_to_contain_text("差額")
    dialog.get_by_role("button", name="儲存").click()
    expect(dialog).to_be_hidden()

    assert len(ledger.posts) == 1
    assert ledger.posts[0]["installmentPaymentIds"] == []
    assert ledger.balance == 47000
    mocked_page.goto("/installments")
    expect(unpaid).to_contain_text("NT$ 7,090")


@pytest.mark.parametrize("typed", ["", "2026/12"], ids=["empty", "slash"])
def test_invalid_due_month_explains_why_saving_is_blocked(mocked_page: Page, typed: str) -> None:
    """Firefox 的月份欄位是純文字框；空白或格式不符時須說明原因，改正後即可儲存。"""
    ledger = FakeLedger(with_payments=False)
    mocked_page.route("**/api/**", ledger.handle)

    mocked_page.goto("/withdrawals")
    mocked_page.get_by_role("button", name="新增提款與轉帳").click()
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    dialog.get_by_label("網路匯款（繳卡費）").check()
    dialog.get_by_label("信用卡").select_option("5")
    month = dialog.get_by_label("截止月份")
    month.press_sequentially(typed)
    month.press("Tab")
    dialog.get_by_label("銀行帳戶").select_option("1")
    dialog.get_by_label("實付金額").fill("3000")
    dialog.get_by_role("button", name="儲存").click()

    expect(month).to_have_accessible_description(re.compile("例如 2026-12"))
    expect(dialog).to_contain_text("例如 2026-12")
    assert ledger.posts == []

    month.clear()
    month.press_sequentially("2026-12")
    month.press("Tab")
    expect(dialog).not_to_contain_text("例如 2026-12")
    dialog.get_by_role("button", name="儲存").click()
    expect(dialog).to_be_hidden()
    assert len(ledger.posts) == 1
    assert ledger.posts[0]["dueMonth"] == "2026-12"


@pytest.mark.parametrize("linked", [True, False], ids=["linked", "unlinked"])
def test_lost_response_is_retried_as_the_original_transfer(mocked_page: Page, linked: bool) -> None:
    """已扣款但回應遺失時，暫時關閉並往返其他頁後仍以原鍵原內容重試；期款已從未繳清單消失也只扣一次。"""
    ledger = FakeLedger()
    ledger.lose_next_response = True
    mocked_page.route("**/api/**", ledger.handle)
    amount, balance = (7090, 42910) if linked else (3000, 47000)

    mocked_page.goto("/installments")
    unpaid = mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")
    unpaid.get_by_role("button", name="繳納 卡銀行 (5555) 2026-12 卡費").click()
    dialog = mocked_page.get_by_role("dialog", name="新增提款與轉帳")
    expect(dialog.get_by_label("實付金額")).to_have_value("7090")
    if not linked:
        dialog.get_by_label("全選（2 筆）").uncheck()
        dialog.get_by_label("實付金額").fill("3000")
    dialog.get_by_label("銀行帳戶").select_option("1")
    dialog.get_by_label("說明").fill("十二月卡費")
    dialog.get_by_role("button", name="儲存").click()

    expect(dialog.get_by_role("alert")).to_contain_text("可能已扣款")
    expect(dialog.get_by_label("說明")).to_be_disabled()
    expect(dialog.get_by_label("實付金額")).to_be_disabled()
    assert ledger.balance == balance
    mocked_page.keyboard.press("Escape")
    expect(dialog).to_be_hidden()

    # 站內導覽往返，不重新載入，命令須仍在記憶體。
    mocked_page.get_by_role("link", name="信用卡交易").first.click()
    expect(mocked_page).to_have_url(re.compile(r"/installments"))
    mocked_page.go_back()
    expect(mocked_page).to_have_url(re.compile(r"/withdrawals"))
    notice = mocked_page.get_by_role("region", name="未確認的網路匯款")
    expect(notice).to_contain_text("卡銀行 (5555)")
    assert len(ledger.posts) == 1
    resume = notice.get_by_role("button", name="查看原匯款")
    resume.focus()
    mocked_page.keyboard.press("Enter")
    expect(dialog.get_by_label("說明")).to_have_value("十二月卡費")
    expect(dialog.get_by_label("實付金額")).to_have_value(str(amount))
    if linked:
        assert ledger.unpaid() == []
        expect(dialog.get_by_label("全選（2 筆）")).to_be_checked()
    dialog.get_by_role("button", name="重試原匯款").click()

    expect(dialog).to_be_hidden()
    expect(notice).to_be_hidden()
    assert len(ledger.posts) == 2
    assert ledger.posts[0] == ledger.posts[1]
    assert ledger.keys[0] == ledger.keys[1]
    assert ledger.posts[0]["installmentPaymentIds"] == ([81, 82] if linked else [])
    assert len(ledger.withdrawals) == 1
    assert ledger.balance == balance
    expect(mocked_page.get_by_role("table", name="提款與轉帳紀錄")).to_contain_text("十二月卡費")
