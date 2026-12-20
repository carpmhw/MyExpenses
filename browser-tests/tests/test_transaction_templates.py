from __future__ import annotations

import re
from datetime import datetime
from typing import Any
from urllib.parse import urlparse
from zoneinfo import ZoneInfo

from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json
from tests.test_mobile_finance_layout import assert_no_horizontal_overflow

FOOD = {"id": 1, "name": "餐飲", "type": "Expense", "icon": "", "color": "", "sortOrder": 1}
TRANSPORT = {"id": 3, "name": "交通", "type": "Expense", "icon": "", "color": "", "sortOrder": 2}
CASH = {"id": 11, "name": "現金", "systemCode": "cash", "icon": "", "sortOrder": 1, "color": ""}
CARD = {"id": 5, "bankName": "甲銀行", "lastFourDigits": "5555", "statementDay": 1, "dueDay": 15, "creditLimit": 50000, "createdAt": "", "updatedAt": ""}
TODAY = datetime.now(ZoneInfo("Asia/Taipei")).date().isoformat()


def card_template() -> dict[str, Any]:
    """預先存在的刷卡範本，用於驗證手機套用流程。"""
    return {
        "id": 1, "name": "手機分期", "kind": "CreditCard", "amount": 24000, "categoryId": 1, "paymentMethodId": None,
        "cardId": 5, "description": "手機", "notes": None, "periods": 12,
        "references": {"category": "Valid", "paymentMethod": "Unset", "card": "Valid"}, "createdAt": "", "updatedAt": "",
    }


def install_template_api(page: Page) -> dict[str, list[Any]]:
    """有狀態的假 API：範本可新增與列出，並記錄每一次交易與刷卡寫入（含冪等鍵）。"""
    state: dict[str, list[Any]] = {"templates": [card_template()], "transactions": [], "installments": [], "template_posts": []}

    def handle(route: Route) -> None:
        request = route.request
        path = urlparse(request.url).path
        if path.endswith("/transaction-templates"):
            if request.method == "POST":
                payload = request.post_data_json
                state["template_posts"].append(payload)
                created = {**payload, "id": len(state["templates"]) + 1, "createdAt": "", "updatedAt": "",
                           "references": {"category": "Valid" if payload["categoryId"] else "Unset", "paymentMethod": "Valid" if payload["paymentMethodId"] else "Unset", "card": "Unset"}}
                state["templates"].append(created)
                route_json(route, created, 201)
                return
            route_json(route, sorted(state["templates"], key=lambda item: (item["name"], item["id"])))
            return
        if path.endswith("/transactions") and request.method == "POST":
            state["transactions"].append({"body": request.post_data_json, "key": request.headers.get("idempotency-key")})
            route_json(route, {**request.post_data_json, "id": 100, "createdAt": ""}, 201)
            return
        if path.endswith("/installments") and request.method == "POST":
            state["installments"].append({"body": request.post_data_json, "key": request.headers.get("idempotency-key")})
            route_json(route, {"installment": {"id": 200}}, 201)
            return
        if path.endswith("/categories"):
            route_json(route, {"items": [FOOD, TRANSPORT], "total": 2, "page": 1, "pageSize": 999})
            return
        if path.endswith("/payment-methods"):
            route_json(route, {"items": [CASH], "total": 1, "page": 1, "pageSize": 999})
            return
        if path.endswith("/credit-cards"):
            route_json(route, {"items": [CARD], "total": 1, "page": 1, "pageSize": 100})
            return
        route.fallback()

    for pattern in ("**/api/transaction-templates**", "**/api/transactions**", "**/api/installments", "**/api/categories**", "**/api/payment-methods**", "**/api/credit-cards**"):
        page.route(pattern, handle)
    return state


def test_desktop_save_apply_edit_cancel_and_submit_ordinary_template(mocked_page: Page) -> None:
    """桌面：從新增表單另存範本不記帳；取消草稿不寫入；套用後修改金額，確認才帶冪等鍵寫入一次。"""
    state = install_template_api(mocked_page)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/transactions")
    mocked_page.get_by_role("button", name="+ 新增").click()
    dialog = mocked_page.get_by_role("dialog", name="新增交易")
    dialog.get_by_label("金額").fill("45")
    dialog.get_by_label("項目").fill("捷運")
    dialog.locator("#transaction-category").select_option("3")

    dialog.get_by_role("button", name="另存為範本").click()
    save_dialog = mocked_page.get_by_role("dialog", name="另存為範本")
    expect(save_dialog).to_contain_text("不會建立交易")
    save_dialog.get_by_label("範本名稱").fill("通勤")
    save_dialog.get_by_role("button", name="儲存範本").click()
    expect(save_dialog).to_be_hidden()
    expect(mocked_page.get_by_text("已儲存範本「通勤」，尚未建立交易")).to_be_visible()
    assert state["template_posts"] == [{"name": "通勤", "kind": "Expense", "amount": 45, "categoryId": 3, "paymentMethodId": None,
                                        "cardId": None, "description": "捷運", "notes": None, "periods": None}]
    dialog.get_by_role("button", name="取消").click()
    expect(dialog).to_be_hidden()
    assert state["transactions"] == []

    mocked_page.get_by_role("button", name="快速新增").click()
    menu = mocked_page.get_by_role("menu")
    menu.get_by_role("menuitem", name=re.compile("^通勤")).click()
    dialog = mocked_page.get_by_role("dialog", name="新增交易")
    expect(dialog.get_by_label("金額")).to_have_value("45")
    expect(dialog.get_by_label("交易日期")).to_have_value(TODAY)
    expect(dialog.locator("#transaction-category")).to_have_value("3")
    expect(mocked_page).not_to_have_url(re.compile("45|捷運"))
    dialog.get_by_label("金額").fill("60")
    dialog.get_by_role("button", name="建立支出").click()
    expect(dialog).to_be_hidden()

    assert len(state["transactions"]) == 1
    sent = state["transactions"][0]
    assert sent["body"] == {"type": "Expense", "amount": 60, "date": TODAY, "categoryId": 3, "description": "捷運", "notes": None, "paymentMethodId": None}
    assert sent["key"] and re.fullmatch(r"[0-9a-f-]{36}", sent["key"])


def test_mobile_template_page_and_card_template_apply_cancel_and_submit(mocked_page: Page) -> None:
    """手機：範本頁不溢位；由底部「新增」套用刷卡範本，取消不寫入，再次套用並修改後送出一次。"""
    state = install_template_api(mocked_page)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/templates")
    expect(mocked_page.get_by_role("heading", name="常用範本")).to_be_visible()
    expect(mocked_page.get_by_text("刷卡", exact=True)).to_be_visible()
    assert_no_horizontal_overflow(mocked_page)
    for name in ("套用 手機分期", "編輯 手機分期", "刪除 手機分期"):
        box = mocked_page.get_by_role("button", name=name).bounding_box()
        assert box is not None and box["height"] >= 44, (name, box)

    bottom = mocked_page.get_by_role("navigation", name="底部導覽")
    bottom.get_by_role("button", name="快速新增").click()
    mocked_page.get_by_role("menuitem", name=re.compile("^手機分期")).click()
    dialog = mocked_page.get_by_role("dialog", name="新增信用卡交易")
    expect(dialog.get_by_label("總金額")).to_have_value("24000")
    expect(dialog.get_by_label("期數")).to_have_value("12")
    expect(dialog.get_by_label("信用卡")).to_have_value("5")
    expect(dialog.get_by_label("刷卡日期")).to_have_value(TODAY)
    dialog.get_by_role("button", name="取消").click()
    expect(dialog).to_be_hidden()
    assert state["installments"] == []

    mocked_page.go_back()
    mocked_page.get_by_role("button", name="套用 手機分期").click()
    dialog = mocked_page.get_by_role("dialog", name="新增信用卡交易")
    expect(dialog.get_by_label("期數")).to_have_value("12")
    dialog.get_by_label("期數").fill("6")
    dialog.get_by_role("button", name="儲存").click()
    expect(dialog).to_be_hidden()

    assert len(state["installments"]) == 1
    sent = state["installments"][0]
    assert sent["body"] == {"transactionId": None, "cardId": 5, "totalAmount": 24000, "periods": 6, "purchaseDate": TODAY, "description": "手機", "categoryId": 1}
    assert sent["key"]
    assert state["template_posts"] == []
