from __future__ import annotations

import re
from typing import Any
from urllib.parse import urlparse

from playwright.sync_api import Page, Route, expect

from .conftest import route_json


REPORT = {
    "id": 5,
    "periodType": "Month",
    "year": 2026,
    "month": 11,
    "isBackfilled": False,
}


def _snapshot_point(snapshot_id: int, snapshot_date: str, net_worth: int) -> dict[str, Any]:
    """建立報告淨值端點；銀行與股票固定對半，讓差額與拆解自洽。"""
    return {
        "snapshot": {
            "snapshotId": snapshot_id,
            "snapshotDate": snapshot_date,
            "netWorth": net_worth,
            "netWorthBasis": "AssetsMinusLiabilities",
            "bankBalance": net_worth / 2,
            "stockValue": net_worth / 2,
        },
        "unavailableReason": None,
    }


CONTENT = {
    "schemaVersion": 1,
    "incomeExpense": {"income": 50000, "expense": 32000, "balance": 18000},
    "differenceFromPreviousMonth": None,
    "topCategories": [
        {"categoryId": 1, "name": "餐飲", "amount": 12000, "percentage": 37.5, "previousMonthAmount": None},
    ],
    "creditCard": {"total": 0, "cards": []},
    "installments": {"due": 0, "paid": 0, "unpaid": 0, "nextMonthDue": 0},
    "netWorth": {
        "start": _snapshot_point(1, "2026-10-31", 100000),
        "end": _snapshot_point(2, "2026-11-30", 118000),
        "difference": {"netWorth": 18000, "bankBalance": 9000, "stockValue": 9000},
        "differenceUnavailableReason": None,
    },
    "investment": {"realizedGainLoss": 0, "dividendIncome": 0},
    "annual": None,
}


def _install_report(page: Page) -> None:
    """以有狀態的 mock 保存已讀時間，紅點只有在前端真的呼叫標記已讀後才會消失。"""
    state: dict[str, str | None] = {"readAtUtc": None}

    def handle(route: Route) -> None:
        """回應未讀、列表、單份與標記已讀四個端點，其他路徑交回共用 mock。"""
        path = urlparse(route.request.url).path
        unread = state["readAtUtc"] is None
        if path == "/api/period-summaries/unread":
            latest = {
                **REPORT,
                "income": 50000,
                "expense": 32000,
                "netWorthDifference": 18000,
                "netWorthDifferenceUnavailableReason": None,
                "topExpenseCategory": {"name": "餐飲", "amount": 12000},
            }
            route_json(route, {"unreadCount": int(unread), "latest": latest if unread else None})
        elif path == "/api/period-summaries":
            item = {**REPORT, "generatedAtUtc": "2026-11-30T15:50:00Z", "isRead": not unread, "income": 50000, "expense": 32000}
            route_json(route, {
                "items": [item],
                "total": 1,
                "page": 1,
                "pageSize": 20,
                "nextScheduledAtUtc": "2026-12-31T15:50:00Z",
            })
        elif path == f"/api/period-summaries/{REPORT['id']}":
            route_json(route, {
                **REPORT,
                "generatedAtUtc": "2026-11-30T15:50:00Z",
                "readAtUtc": state["readAtUtc"],
                "schemaVersion": 1,
                "content": CONTENT,
            })
        elif path == f"/api/period-summaries/{REPORT['id']}/read" and route.request.method == "POST":
            state["readAtUtc"] = "2026-12-01T00:00:00Z"
            route.fulfill(status=204)
        else:
            route.fallback()

    page.route("**/api/period-summaries**", handle)


def test_unread_summary_card_opens_report_and_clears_dot(mocked_page: Page) -> None:
    """Dashboard 摘要卡片導向完整報告，標記已讀後紅點不需重新整理即消失。"""
    _install_report(mocked_page)
    mocked_page.goto("/")
    card = mocked_page.get_by_test_id("unread-summary-card")
    expect(card.get_by_role("heading", name="2026 年 11 月總結")).to_be_visible()
    expect(card).to_contain_text("NT$ 50,000")
    expect(card).to_contain_text("+NT$ 18,000")
    expect(card).to_contain_text("餐飲")
    dot = mocked_page.get_by_role("img", name="有未讀報告")
    expect(dot).to_be_visible()

    card.get_by_role("link", name="查看完整報告").click()

    expect(mocked_page).to_have_url(re.compile(rf"/summaries/{REPORT['id']}$"))
    expect(mocked_page.get_by_role("heading", name="2026 年 11 月月報")).to_be_visible()
    expect(mocked_page.get_by_role("heading", name="收支總覽")).to_be_visible()
    expect(mocked_page.get_by_test_id("summary-net-worth")).to_contain_text("NT$ 118,000")
    expect(dot).to_have_count(0)

    mocked_page.get_by_role("link", name="← 返回總結報告").click()
    expect(mocked_page).to_have_url(re.compile(r"/summaries$"))
    expect(mocked_page.get_by_text("2026 年 11 月月報")).to_be_visible()
    expect(mocked_page.get_by_text("未讀", exact=True)).to_have_count(0)
    # 未讀資料回來前卡片與紅點本來就不存在，須等回應後的否定斷言才有意義。
    with mocked_page.expect_response(lambda response: urlparse(response.url).path == "/api/period-summaries/unread"):
        mocked_page.goto("/")
    expect(mocked_page.get_by_role("heading", name="財務總覽")).to_be_visible()
    expect(card).to_have_count(0)
    expect(dot).to_have_count(0)
