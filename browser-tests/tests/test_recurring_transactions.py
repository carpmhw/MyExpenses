from __future__ import annotations

import re
from typing import Any
from urllib.parse import parse_qs, urlparse

from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json, route_reference_options

FUN = {"id": 1, "name": "娛樂", "type": "Expense", "icon": "", "color": "", "sortOrder": 1}
CASH = {"id": 11, "name": "現金", "systemCode": "cash", "icon": "", "sortOrder": 1, "color": ""}
VALID = {"category": "Valid", "paymentMethod": "Valid", "card": "Unset"}


def pending_item(due_date: str, description: str) -> dict[str, Any]:
    """一期待確認的一般支出。"""
    return {
        "ruleId": 1, "dueDate": due_date, "kind": "Expense", "isSubscription": True, "amount": 100, "description": description,
        "categoryId": 1, "paymentMethodId": 11, "cardId": None, "notes": "家庭方案", "references": VALID,
    }


def install_recurring_api(page: Page) -> dict[str, Any]:
    """有狀態的假 API：待辦在確認或略過後移除，並記錄每一次寫入（含冪等鍵）；可指定下一次確認以網路中斷失敗。"""
    state: dict[str, Any] = {
        "pending": [pending_item("2026-01-15", "影音"), pending_item("2026-02-15", "影音"), pending_item("2026-03-15", "影音")],
        "confirms": [], "skips": [], "fail_next_confirm": False,
    }

    def rule() -> dict[str, Any]:
        """唯一的訂閱規則；待辦筆數依目前狀態計算，規則金額不受當次修改影響。"""
        return {
            "id": 1, "kind": "Expense", "categoryId": 1, "paymentMethodId": 11, "cardId": None, "notes": "家庭方案", "isSubscription": True,
            "startDate": "2026-01-15", "intervalUnit": "Month", "intervalCount": 1, "endDate": None, "terminatedOn": None, "status": "Active",
            "amount": 100, "description": "影音", "scheduledChange": None, "references": VALID,
            "pendingCount": len(state["pending"]), "nextDueDate": "2099-01-15",
            "annualEstimate": {"year": 2026, "plannedAmount": 1200, "plannedCount": 12, "basis": [{"amount": 100, "count": 12}], "actualAmount": 0, "actualCount": 0},
            "createdAt": "", "updatedAt": "",
        }

    def handle(route: Route) -> None:
        """依路徑回應規則、待辦、紀錄與確認／略過命令。"""
        request = route.request
        url = urlparse(request.url)
        path = url.path
        command = re.search(r"/recurring-transactions/1/occurrences/([\d-]+)/(confirm|skip)$", path)
        if command and request.method == "POST":
            due_date, action = command.groups()
            if action == "confirm" and state["fail_next_confirm"]:
                state["fail_next_confirm"] = False
                state["confirms"].append({"body": request.post_data_json, "key": request.headers.get("idempotency-key"), "failed": True})
                route.abort("failed")
                return
            if action == "confirm":
                state["confirms"].append({"body": request.post_data_json, "key": request.headers.get("idempotency-key"), "failed": False})
            else:
                state["skips"].append(due_date)
            state["pending"] = [item for item in state["pending"] if item["dueDate"] != due_date]
            route_json(route, {"ruleId": 1, "dueDate": due_date, "status": "Confirmed" if action == "confirm" else "Skipped",
                               "transactionId": 100 if action == "confirm" else None, "installmentId": None, "replayed": False})
            return
        if path.endswith("/recurring-transactions/pending"):
            query = parse_qs(url.query)
            page_number, size = int(query["page"][0]), int(query["pageSize"][0])
            items = state["pending"][(page_number - 1) * size:page_number * size]
            route_json(route, {"items": items, "total": len(state["pending"]), "page": page_number, "pageSize": size})
            return
        if path.endswith("/recurring-transactions/history"):
            route_json(route, {"items": [], "total": 0, "page": 1, "pageSize": 20})
            return
        if path.endswith("/recurring-transactions"):
            route_json(route, [rule()])
            return
        if path.endswith("/categories"):
            route_reference_options(route, [FUN])
            return
        if path.endswith("/payment-methods"):
            route_reference_options(route, [CASH])
            return
        if path.endswith("/credit-cards"):
            route_reference_options(route, [])
            return
        route.fallback()

    for pattern in ("**/api/recurring-transactions**", "**/api/categories**", "**/api/payment-methods**", "**/api/credit-cards**"):
        page.route(pattern, handle)
    return state


def test_pending_occurrences_cancel_skip_edit_retry_and_count(mocked_page: Page) -> None:
    """首頁入口到逐期處理：取消不寫入、略過不記帳、修改當次後網路中斷以同鍵重試，成功後首頁筆數更新。"""
    state = install_recurring_api(mocked_page)
    mocked_page.goto("/dashboard")
    card = mocked_page.get_by_test_id("recurring-pending-card")
    expect(card).to_contain_text("固定收支待確認 3 筆")
    card.get_by_role("link", name="前往處理").click()
    expect(mocked_page).to_have_url(re.compile(r"/recurring$"))
    pending = mocked_page.get_by_role("region", name=re.compile("待確認"))
    expect(pending).to_contain_text("共 3 筆")

    # 取消：修改到一半關閉，該期仍待處理，沒有任何寫入。
    pending.get_by_role("button", name="確認 影音 2026-01-15").click()
    dialog = mocked_page.get_by_role("dialog", name="確認「影音」")
    expect(dialog.get_by_label("入帳日期")).to_have_value("2026-01-15")
    dialog.get_by_label("金額").fill("999")
    dialog.get_by_role("button", name="取消").click()
    expect(dialog).to_be_hidden()
    expect(pending).to_contain_text("共 3 筆")
    assert not state["confirms"] and not state["skips"]

    # 略過：只寫處理紀錄，不建立交易。
    pending.get_by_role("button", name="略過 影音 2026-02-15").click()
    mocked_page.get_by_role("alertdialog").get_by_role("button", name="略過").click()
    expect(pending).to_contain_text("共 2 筆")
    assert state["skips"] == ["2026-02-15"] and not state["confirms"]

    # 修改當次：改金額與日期，第一次網路中斷，以相同內容重試，冪等鍵不變。
    state["fail_next_confirm"] = True
    pending.get_by_role("button", name="確認 影音 2026-01-15").click()
    dialog = mocked_page.get_by_role("dialog", name="確認「影音」")
    expect(dialog.get_by_label("金額")).to_have_value("100")
    dialog.get_by_label("金額").fill("120")
    dialog.get_by_label("入帳日期").fill("2026-01-17")
    dialog.get_by_role("button", name="確認入帳").click()
    expect(dialog.get_by_role("alert")).to_contain_text("無法確認是否已入帳")
    expect(dialog.get_by_label("金額")).to_be_disabled()
    dialog.get_by_role("button", name="以相同內容重試").click()
    expect(dialog).to_be_hidden()
    expect(pending).to_contain_text("共 1 筆")

    assert [item["failed"] for item in state["confirms"]] == [True, False]
    assert state["confirms"][0]["key"] and state["confirms"][0]["key"] == state["confirms"][1]["key"]
    assert state["confirms"][1]["body"] == {
        "amount": 120, "date": "2026-01-17", "description": "影音", "categoryId": 1, "paymentMethodId": 11, "cardId": None, "notes": "家庭方案",
    }
    # 當次修改不回寫規則。
    expect(mocked_page.get_by_role("region", name="全部規則")).to_contain_text("每月 · NT$ 100")

    mocked_page.get_by_role("link", name="儀表板").first.click()
    expect(mocked_page.get_by_test_id("recurring-pending-card")).to_contain_text("固定收支待確認 1 筆")


def test_confirm_failure_keeps_occurrence_pending(mocked_page: Page) -> None:
    """伺服器明確拒絕（參照失效）時顯示可處理的錯誤，該期仍待確認，鎖定解除可修正後再送。"""
    state = install_recurring_api(mocked_page)
    rejections = {"count": 0}

    def reject_once(route: Route) -> None:
        """第一次確認回 404 類別不存在，之後交回有狀態的假 API。"""
        if route.request.method == "POST" and rejections["count"] == 0:
            rejections["count"] += 1
            route_json(route, {"title": "Financial resource not found", "detail": "分類不存在", "status": 404}, 404)
            return
        route.fallback()

    mocked_page.route("**/api/recurring-transactions/1/occurrences/**", reject_once)
    mocked_page.goto("/recurring")
    pending = mocked_page.get_by_role("region", name=re.compile("待確認"))
    pending.get_by_role("button", name="確認 影音 2026-03-15").click()
    dialog = mocked_page.get_by_role("dialog", name="確認「影音」")
    dialog.get_by_role("button", name="確認入帳").click()

    expect(dialog.get_by_role("alert")).to_contain_text("分類不存在")
    expect(dialog.get_by_label("金額")).to_be_enabled()
    assert not state["confirms"] and len(state["pending"]) == 3
    dialog.get_by_role("button", name="確認入帳").click()
    expect(dialog).to_be_hidden()
    expect(pending).to_contain_text("共 2 筆")
    assert [item["failed"] for item in state["confirms"]] == [False]
