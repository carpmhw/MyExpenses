from __future__ import annotations

import json
import os
import sys
from pathlib import Path
from typing import Any, Iterator
from urllib.parse import parse_qs, urlparse

import pytest
from playwright.sync_api import Page, Route

ROOT = Path(__file__).resolve().parents[2]
FRONTEND = ROOT / "frontend"
if str(ROOT / "browser-tests") not in sys.path:
    sys.path.insert(0, str(ROOT / "browser-tests"))

from server_lifecycle import create_vite_server


VITE_PORT = 5199
VITE_URL = f"http://127.0.0.1:{VITE_PORT}"


# 回傳 JSON API 內容，讓瀏覽器測試可以精確控制狀態碼與資料。
def route_json(route: Route, payload: Any, status: int = 200) -> None:
    route.fulfill(
        status=status,
        content_type="application/json",
        body=json.dumps(payload),
    )


def route_reference_options(route: Route, items: list[dict]) -> None:
    """只有分類與支付方式支援全量陣列；分頁保留百筆上限，避免測試掩蓋選項截斷。"""
    url = urlparse(route.request.url)
    query = parse_qs(url.query)
    if url.path.endswith(("/categories", "/payment-methods")) and query.get("all") == ["true"]:
        route_json(route, items)
        return
    page = int(query.get("page", ["1"])[0])
    size = min(100, int(query.get("pageSize", ["20"])[0]))
    route_json(route, {"items": items[(page - 1) * size:page * size], "total": len(items), "page": page, "pageSize": size})


# 建立認證成功時所有頁面共用的最小 API 回應。
def _default_api_response(route: Route) -> None:
    """提供認證、參考資料與未設定偏好的共用 deterministic API 回應。"""
    request = route.request
    path = urlparse(request.url).path
    if not path.startswith("/api/"):
        route.fallback()
        return

    if path.endswith("/auth/status"):
        route_json(route, {
            "authenticated": True,
            "user": {"id": 1, "email": "e2e@example.test", "displayName": "E2E"},
            "hasUsers": True,
        })
        return
    if path.endswith("/settings/timezone"):
        route_json(route, {"timeZoneId": "Asia/Taipei"})
        return
    if path.endswith("/settings/transaction-defaults"):
        route_json(route, {"defaultBankAccountId": None, "defaultCreditCardId": None})
        return
    if path.endswith(("/categories", "/payment-methods", "/credit-cards")):
        route_reference_options(route, [])
        return
    if path.endswith("/transaction-templates") and request.method == "GET":
        route_json(route, [])
        return
    if path.endswith("/recurring-transactions/pending"):
        route_json(route, {"items": [], "total": 0, "page": 1, "pageSize": 1})
        return
    if path.endswith("/installments/unpaid-groups"):
        route_json(route, {"items": [], "groupCount": 0, "paymentCount": 0, "totalAmount": 0, "recentThrough": "2027-01-31", "recentAmount": 0})
        return
    if path.endswith("/installments/unpaid-items"):
        route_json(route, {"cardId": None, "dueMonth": None, "items": [], "count": 0, "totalAmount": 0})
        return
    if path.endswith("/bank-accounts"):
        route_json(route, {
            "items": [],
            "total": 0,
            "page": 1,
            "pageSize": 15,
            "baseCurrency": "TWD",
            "totalBalanceInBaseCurrency": 0,
            "exchangeRateUpdatedAt": None,
            "exchangeRateIsStale": False,
            "conversionAvailable": True,
        })
        return
    if path.endswith("/withdrawals"):
        route_json(route, {
            "items": [],
            "total": 0,
            "page": 1,
            "pageSize": 50,
            "summary": {
                "totalAmount": 0,
                "count": 0,
                "averageAmount": 0,
                "maxAmount": 0,
                "baseCurrency": "TWD",
                "exchangeRateUpdatedAt": None,
                "exchangeRateIsStale": False,
                "conversionAvailable": True,
                "totalAmountInBaseCurrency": 0,
                "atmAmount": 0,
                "atmCount": 0,
                "cardTransferAmount": 0,
                "cardTransferCount": 0,
            },
        })
        return
    if path.endswith("/transactions"):
        route_json(route, {
            "items": [],
            "total": 0,
            "page": 1,
            "pageSize": 50,
            "summary": {
                "totalAmount": 0,
                "totalIncome": 0,
                "totalExpense": 0,
                "count": 0,
                "dailyAverage": 0,
                "maxAmount": 0,
            },
        })
        return
    if path.endswith("/installments"):
        route_json(route, {
            "items": [],
            "total": 0,
            "page": 1,
            "pageSize": 50,
            "summary": {"totalCount": 0, "activeCount": 0, "dueAmount": 0, "duePaymentCount": 0},
        })
        return
    if path.endswith("/period-summaries/unread"):
        route_json(route, {"unreadCount": 0, "latest": None})
        return
    if path.endswith("/reports/dashboard-summary"):
        route_json(route, {
            "totalWithdrawals": 0,
            "withdrawalCount": 0,
            "totalExpenses": 0,
            "expenseCount": 0,
            "disposableBalance": 0,
            "installmentDueAmount": 0,
            "installmentDuePaymentCount": 0,
            "activeInstallmentCount": 0,
            "previousDisposableBalance": 0,
            "baseCurrency": "TWD",
            "exchangeRateUpdatedAt": None,
            "exchangeRateIsStale": False,
            "conversionAvailable": True,
        })
        return
    if path.startswith("/api/reports/") or path.startswith("/api/snapshots/"):
        route_json(route, [])
        return

    if request.method in {"POST", "PUT", "PATCH", "DELETE"}:
        route_json(route, {})
        return
    route_json(route, {})


EMPTY_UNPAID_GROUPS = {"items": [], "groupCount": 0, "paymentCount": 0, "totalAmount": 0, "recentThrough": "2027-01-31", "recentAmount": 0}


# 讓攔截整個 /api/installments** 的案例仍以空的未繳群組回應彙總查詢；需在該案例的 route 之後註冊才會優先。
def route_empty_unpaid_groups(page: Page) -> None:
    page.route("**/api/installments/unpaid-groups**", lambda route: route_json(route, EMPTY_UNPAID_GROUPS))


# 安裝共用 API mock；個別測試之後註冊的 route 會覆寫這些預設回應。
def install_default_api_routes(page: Page) -> None:
    page.route("**/*", _default_api_response)


# 提供已安裝預設 API mock 的 Playwright page 給 deterministic browser tests。
@pytest.fixture
def mocked_page(page: Page) -> Page:
    install_default_api_routes(page)
    return page


# 啟動 Vite 開發伺服器，並在測試 session 結束時完整回收子程序。
@pytest.fixture(scope="session", autouse=True)
def vite_server() -> Iterator[None]:
    with create_vite_server(FRONTEND, port=VITE_PORT):
        yield


# 只在明確要求 real-stack 時保留 Docker backend smoke test。
def pytest_collection_modifyitems(config: pytest.Config, items: list[pytest.Item]) -> None:
    if os.environ.get("E2E_REAL") == "1":
        return
    skip = pytest.mark.skip(reason="set E2E_REAL=1 to run Docker-backed smoke tests")
    for item in items:
        if item.get_closest_marker("real_stack"):
            item.add_marker(skip)
