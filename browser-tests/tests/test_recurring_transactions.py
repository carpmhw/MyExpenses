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
    """區分提交前斷線與提交後遺失回應，讓瀏覽器能從待辦及紀錄核對回放結果。"""
    state: dict[str, Any] = {
        "pending": [pending_item("2026-01-15", "影音"), pending_item("2026-02-15", "影音"), pending_item("2026-03-15", "影音")],
        "confirms": [], "skips": [], "fail_next_confirm": False, "lose_next_response": False,
    }
    receipts: dict[str, dict[str, Any]] = {}
    history: list[dict[str, Any]] = []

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
        """相同鍵回放原收據，讓重試不會新增第二筆入帳紀錄。"""
        request = route.request
        url = urlparse(request.url)
        path = url.path
        command = re.search(r"/recurring-transactions/1/occurrences/([\d-]+)/(confirm|skip)$", path)
        if command and request.method == "POST":
            due_date, action = command.groups()
            if action == "confirm":
                key = request.headers["idempotency-key"]
                body = request.post_data_json
                state["confirms"].append({
                    "dueDate": due_date, "body": body, "key": key,
                    "failed": state["fail_next_confirm"] or state["lose_next_response"],
                })
                if state["fail_next_confirm"]:
                    state["fail_next_confirm"] = False
                    route.abort("failed")
                    return
                if key in receipts:
                    route_json(route, {**receipts[key], "replayed": True})
                    return
                result = {"ruleId": 1, "dueDate": due_date, "status": "Confirmed",
                          "transactionId": 100 + len(receipts), "installmentId": None, "replayed": False}
                receipts[key] = result
                history.append({**result, "description": body["description"], "sourceAvailable": True,
                                "processedAtUtc": "2026-12-21T00:00:00Z"})
            else:
                state["skips"].append(due_date)
                result = {"ruleId": 1, "dueDate": due_date, "status": "Skipped",
                          "transactionId": None, "installmentId": None, "replayed": False}
            state["pending"] = [item for item in state["pending"] if item["dueDate"] != due_date]
            if action == "confirm" and state["lose_next_response"]:
                state["lose_next_response"] = False
                route.abort("failed")
                return
            route_json(route, result)
            return
        if path.endswith("/recurring-transactions/pending"):
            query = parse_qs(url.query)
            page_number, size = int(query["page"][0]), int(query["pageSize"][0])
            items = state["pending"][(page_number - 1) * size:page_number * size]
            route_json(route, {"items": items, "total": len(state["pending"]), "page": page_number, "pageSize": size})
            return
        if path.endswith("/recurring-transactions/history"):
            route_json(route, {"items": history, "total": len(history), "page": 1, "pageSize": 20})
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


def test_skip_last_occurrence_returns_to_operable_first_page(mocked_page: Page) -> None:
    """略過第 21 筆後自動回到有 20 筆的第一頁，並可直接處理下一筆。"""
    state = install_recurring_api(mocked_page)
    state["pending"] = [pending_item(f"2026-01-{day:02d}", "影音") for day in range(1, 22)]
    mocked_page.goto("/recurring")
    pending = mocked_page.get_by_role("region", name=re.compile("^待確認"))
    expect(pending).to_contain_text("共 21 筆")
    pending.get_by_role("button", name="下一頁").click()
    pending.get_by_role("button", name="略過 影音 2026-01-21").click()
    mocked_page.get_by_role("alertdialog").get_by_role("button", name="略過").click()

    expect(pending).to_contain_text("共 20 筆")
    expect(pending.get_by_role("button", name=re.compile("^確認 影音 "))).to_have_count(20)
    pending.get_by_role("button", name="略過 影音 2026-01-01").click()
    mocked_page.get_by_role("alertdialog").get_by_role("button", name="略過").click()
    expect(pending).to_contain_text("共 19 筆")
    assert state["skips"] == ["2026-01-21", "2026-01-01"]


def test_lost_response_can_replay_after_pending_empties(mocked_page: Page) -> None:
    """已入帳但回應遺失時，待辦清空後仍須由使用者手動以原鍵及原內容核對。"""
    state = install_recurring_api(mocked_page)
    state["pending"] = [pending_item("2026-01-15", "影音")]
    state["lose_next_response"] = True
    mocked_page.goto("/recurring")
    pending = mocked_page.get_by_role("region", name=re.compile("^待確認"))
    expect(pending).to_contain_text("共 1 筆")
    pending.get_by_role("button", name="確認 影音 2026-01-15").click()
    dialog = mocked_page.get_by_role("dialog", name="確認「影音」")
    dialog.get_by_label("金額").fill("135")
    dialog.get_by_label("入帳日期").fill("2026-01-18")
    dialog.get_by_role("button", name="確認入帳").click()
    expect(dialog.get_by_role("alert")).to_contain_text("無法確認是否已入帳")
    close = dialog.get_by_role("button", name="暫時關閉")
    expect(close).to_be_visible()
    close.click()
    expect(dialog).to_be_hidden()
    expect(pending).to_contain_text("共 0 筆")
    expect(pending).to_contain_text("目前沒有待確認的項目")
    history = mocked_page.get_by_role("region", name="最近處理紀錄")
    expect(history.get_by_text("已確認", exact=True)).to_have_count(1)

    unresolved = mocked_page.get_by_role("region", name="入帳結果待確認")
    for action in ("Escape", "背景", "圖示"):
        unresolved.get_by_role("button", name="核對 影音 2026-01-15").click()
        expect(dialog).to_be_visible()
        if action == "Escape":
            mocked_page.keyboard.press("Escape")
        elif action == "背景":
            mocked_page.mouse.click(5, 5)
        else:
            dialog.get_by_role("button", name="關閉", exact=True).click()
        expect(dialog).to_be_hidden()
        assert len(state["confirms"]) == 1
    unresolved.get_by_role("button", name="核對 影音 2026-01-15").click()
    expect(dialog.get_by_label("金額")).to_have_value("135")
    expect(dialog.get_by_label("金額")).to_be_disabled()
    expect(dialog.get_by_label("入帳日期")).to_have_value("2026-01-18")
    expect(dialog.get_by_label("入帳日期")).to_be_disabled()
    assert len(state["confirms"]) == 1
    first = state["confirms"][0]
    assert first["key"] and first["dueDate"] == "2026-01-15"
    assert first["body"] == {
        "amount": 135, "date": "2026-01-18", "description": "影音", "categoryId": 1,
        "paymentMethodId": 11, "cardId": None, "notes": "家庭方案",
    }
    with mocked_page.expect_response("**/api/recurring-transactions/history*"):
        dialog.get_by_role("button", name="以相同內容重試").click()
    expect(dialog).to_be_hidden()
    expect(unresolved).to_be_hidden()
    assert state["confirms"] == [first, {**first, "failed": False}]
    expect(pending).to_contain_text("共 0 筆")
    expect(history.get_by_text("已確認", exact=True)).to_have_count(1)


def test_pending_occurrences_cancel_skip_edit_retry_and_count(mocked_page: Page) -> None:
    """首頁入口到逐期處理：取消不寫入、略過不記帳、修改當次後網路中斷以同鍵重試，成功後首頁筆數更新。"""
    state = install_recurring_api(mocked_page)
    mocked_page.goto("/dashboard")
    card = mocked_page.get_by_test_id("recurring-pending-card")
    expect(card).to_contain_text("固定收支待確認 3 筆")
    card.get_by_role("link", name="前往處理").click()
    expect(mocked_page).to_have_url(re.compile(r"/recurring$"))
    pending = mocked_page.get_by_role("region", name=re.compile("^待確認"))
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
    pending = mocked_page.get_by_role("region", name=re.compile("^待確認"))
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
