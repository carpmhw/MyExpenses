from __future__ import annotations

import json
import re
from urllib.parse import parse_qs, urlparse

from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json, route_reference_options


PERIOD = "startDate=2026-12-01&endDate=2026-12-31"
UNIQUE_TEXT = "987,654.32"
LEAK = re.compile(r"987[,.]?654")
CATEGORIES = [
    {"id": 1, "name": "餐飲", "type": "Expense", "icon": "", "color": "#4F759D", "sortOrder": 1},
    {"id": 2, "name": "交通", "type": "Expense", "icon": "", "color": "#6F8F5E", "sortOrder": 2},
    {"id": 3, "name": "薪資", "type": "Income", "icon": "", "color": "#8F6F5E", "sortOrder": 3},
]
CARD = {"id": 5, "bankName": "測試銀行", "lastFourDigits": "5555"}


class FakeConsumptionApi:
    """以記憶體資料模擬 /api/consumption、補分類與原始紀錄，讓分頁、分類與失敗都依同一份狀態回應。"""

    def __init__(self, ordinary: list[dict], credit: list[dict]) -> None:
        """讓各案例獨立設定可選分類，避免大量選項影響其他案例。"""
        self.categories = CATEGORIES.copy()
        self.ordinary = ordinary
        self.credit = credit
        self.fail_next_consumption = 0
        self.consumption_queries: list[dict[str, list[str]]] = []
        self.category_updates: list[tuple[int, int | None]] = []

    def category_name(self, category_id: int | None) -> str | None:
        """明細與篩選選項須使用同一份分類。"""
        return next((item["name"] for item in self.categories if item["id"] == category_id), None)

    def item(self, source: str, row: dict) -> dict:
        return {
            "sourceType": source, "sourceId": row["id"], "date": row["date"], "amount": row["amount"],
            "description": row["description"], "notes": None, "categoryId": row["categoryId"],
            "categoryName": self.category_name(row["categoryId"]), "categorySystemCode": None,
            "paymentMethodId": None, "paymentMethodName": None,
            "card": CARD if source == "credit_card" else None, "transactionId": None,
        }

    def consumption(self, route: Route, query: dict[str, list[str]]) -> None:
        self.consumption_queries.append(query)
        if self.fail_next_consumption:
            self.fail_next_consumption -= 1
            route_json(route, {"title": "Service unavailable"}, status=503)
            return
        source = query.get("source", ["all"])[0]
        category = int(query["categoryId"][0]) if "categoryId" in query else None
        page = int(query.get("page", ["1"])[0])
        page_size = int(query.get("pageSize", ["20"])[0])
        rows = []
        if source != "credit_card":
            rows += [self.item("ordinary", row) for row in self.ordinary]
        if source != "ordinary":
            rows += [self.item("credit_card", row) for row in self.credit]
        uncategorized = [row for row in rows if row["sourceType"] == "credit_card" and row["categoryId"] is None]
        if category is not None:
            rows = [row for row in rows if row["categoryId"] == category]
        rows.sort(key=lambda row: (row["date"], row["sourceType"], row["sourceId"]), reverse=True)
        ordinary_amount = sum(row["amount"] for row in rows if row["sourceType"] == "ordinary")
        credit_amount = sum(row["amount"] for row in rows if row["sourceType"] == "credit_card")
        route_json(route, {
            "items": rows[(page - 1) * page_size: page * page_size], "total": len(rows), "page": page, "pageSize": page_size,
            "basis": "consumption", "period": {"startDate": query["startDate"][0], "endDate": query["endDate"][0]},
            "timeZoneId": "Asia/Taipei", "filters": {"source": source, "categoryId": category, "search": None},
            "summary": {"totalAmount": ordinary_amount + credit_amount, "ordinaryAmount": ordinary_amount, "creditCardAmount": credit_amount, "count": len(rows)},
            "coverage": {
                "creditCardCategoriesAvailable": True, "categoryNote": "未分類不推測", "recognitionNote": "購買日全額", "completenessNote": "僅已記錄資料",
                "uncategorizedCount": len(uncategorized), "uncategorizedAmount": sum(row["amount"] for row in uncategorized),
            },
            "warnings": [],
        })

    def handle(self, route: Route) -> None:
        """共用篩選與原始紀錄的分類資料，其餘請求交回預設替身。"""
        request = route.request
        path = urlparse(request.url).path
        query = parse_qs(urlparse(request.url).query)
        if path == "/api/consumption":
            self.consumption(route, query)
        elif path == "/api/categories":
            route_reference_options(route, self.categories)
        elif match := re.fullmatch(r"/api/installments/(\d+)/category", path):
            row = next(row for row in self.credit if row["id"] == int(match.group(1)))
            row["categoryId"] = json.loads(request.post_data or "{}")["categoryId"]
            self.category_updates.append((row["id"], row["categoryId"]))
            route_json(route, self.installment(row))
        elif match := re.fullmatch(r"/api/installments/(\d+)", path):
            route_json(route, self.installment(next(row for row in self.credit if row["id"] == int(match.group(1)))))
        elif match := re.fullmatch(r"/api/transactions/(\d+)", path):
            row = next(row for row in self.ordinary if row["id"] == int(match.group(1)))
            category = next(item for item in self.categories if item["id"] == row["categoryId"])
            route_json(route, {"id": row["id"], "type": "Expense", "amount": row["amount"], "date": row["date"], "description": row["description"], "notes": None, "categoryId": row["categoryId"], "paymentMethodId": None, "createdAt": "2026-12-01T00:00:00Z", "category": category, "paymentMethod": None})
        else:
            route.fallback()

    def installment(self, row: dict) -> dict:
        return {
            "id": row["id"], "transactionId": None, "cardId": CARD["id"], "totalAmount": row["amount"], "periods": 1, "perPeriod": row["amount"],
            "remainingPeriods": 1, "status": "Active", "purchaseDate": row["date"], "createdAt": "2026-12-01T00:00:00Z", "description": row["description"],
            "categoryId": row["categoryId"], "categoryName": self.category_name(row["categoryId"]),
            "transaction": None, "card": {**CARD, "cardNetwork": None, "statementDay": 1, "dueDay": 15, "creditLimit": 0, "notes": None, "createdAt": "", "updatedAt": ""}, "payments": [],
        }


def install(page: Page, ordinary: list[dict], credit: list[dict]) -> FakeConsumptionApi:
    """在共用預設 mock 之後註冊消費 API，讓本檔路由優先。"""
    fake = FakeConsumptionApi(ordinary, credit)
    page.route("**/api/**", fake.handle)
    return fake


def day(index: int) -> str:
    return f"2026-12-{(index % 28) + 1:02d}"


def test_consumption_filter_after_first_hundred_categories(mocked_page: Page) -> None:
    """同排序值的第 101 個分類必須能實際篩選，摘要也要反映條件。"""
    fake = install(mocked_page, [
        {"id": 1, "date": day(1), "amount": 100, "description": "早餐", "categoryId": 1},
        {"id": 2, "date": day(2), "amount": 300, "description": "車票", "categoryId": 101},
    ], [])
    fake.categories = [{**CATEGORIES[0], "id": i, "name": f"支出{i}"} for i in range(1, 102)]
    mocked_page.goto(f"/consumption?{PERIOD}")
    summary = mocked_page.get_by_test_id("consumption-summary")
    expect(summary).to_contain_text("NT$ 400")
    category = mocked_page.locator("#consumption-category")
    expect(category.get_by_role("option", name="支出101", exact=True)).to_have_count(1)
    category.select_option(label="支出101")
    expect(summary).to_contain_text("NT$ 300")
    assert fake.consumption_queries[-1]["categoryId"] == ["101"]


def test_consumption_trace_same_ids_and_back_restores_conditions_and_page(mocked_page: Page) -> None:
    """兩來源有相同數字 ID：依來源開啟正確紀錄，前往來源頁後返回仍保留條件與頁碼。"""
    ordinary = [{"id": i, "date": day(i), "amount": 100, "description": f"一般{i}", "categoryId": 1} for i in range(1, 26)]
    credit = [{"id": i, "date": day(i), "amount": 300, "description": f"刷卡{i}", "categoryId": None if i % 2 else 1} for i in range(1, 21)]
    fake = install(mocked_page, ordinary, credit)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(f"/consumption?{PERIOD}")

    summary = mocked_page.get_by_test_id("consumption-summary")
    expect(summary).to_contain_text("NT$ 8,500")
    expect(summary).to_contain_text("10 筆，已含在總額")
    mocked_page.locator("#consumption-category").select_option("1")
    expect(summary).to_contain_text("NT$ 5,500")
    expect(summary).to_contain_text("10 筆，不在此分類結果內")
    expect(mocked_page.get_by_text("1 / 2")).to_be_visible()
    mocked_page.get_by_role("button", name="下一頁").click()
    expect(mocked_page).to_have_url(re.compile(r"categoryId=1.*page=2"))

    table = mocked_page.get_by_role("table", name="消費明細")
    credit_row = table.get_by_role("row").filter(has=mocked_page.get_by_role("cell", name="刷卡2", exact=True))
    ordinary_row = table.get_by_role("row").filter(has=mocked_page.get_by_role("cell", name="一般2", exact=True))
    expect(credit_row).to_be_visible()
    expect(ordinary_row).to_be_visible()
    credit_row.get_by_role("button", name=re.compile("原始紀錄")).click()
    dialog = mocked_page.get_by_role("dialog", name="原始紀錄")
    expect(dialog).to_contain_text("刷卡 #2")
    expect(dialog).to_contain_text("餐飲")
    mocked_page.keyboard.press("Escape")
    ordinary_row.get_by_role("button", name=re.compile("原始紀錄")).click()
    expect(dialog).to_contain_text("一般交易 #2")
    dialog.get_by_role("link", name="前往交易明細").click()
    expect(mocked_page).to_have_url(re.compile(r"/transactions\?.*startDate=2026-12-03"))

    mocked_page.go_back()
    expect(mocked_page).to_have_url(re.compile(r"/consumption\?.*categoryId=1.*page=2"))
    expect(mocked_page.get_by_text("2 / 2")).to_be_visible()
    expect(mocked_page.locator("#consumption-category")).to_have_value("1")
    last = fake.consumption_queries[-1]
    assert last["page"] == ["2"] and last["categoryId"] == ["1"], last


def test_consumption_mobile_lists_items_without_horizontal_overflow(mocked_page: Page) -> None:
    """手機逐筆列出來源與分類，篩選收合，頁面沒有水平捲動。"""
    install(mocked_page, [{"id": 1, "date": "2026-12-05", "amount": 150, "description": "午餐", "categoryId": 1}],
            [{"id": 1, "date": "2026-12-06", "amount": 500, "description": "很長很長的刷卡聚餐描述用來檢查手機換行", "categoryId": None}])
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto(f"/consumption?{PERIOD}")

    items = mocked_page.get_by_role("region", name="消費明細").get_by_role("listitem")
    expect(items).to_have_count(2)
    expect(items.first).to_contain_text("刷卡 · 測試銀行 (5555) · 未分類")
    expect(mocked_page.get_by_role("button", name="篩選條件")).to_have_attribute("aria-expanded", "false")
    expect(mocked_page.locator("#consumption-source")).to_be_hidden()
    overflow = mocked_page.evaluate("() => document.documentElement.scrollWidth - document.documentElement.clientWidth")
    assert overflow <= 0, overflow
    button = items.first.get_by_role("button", name=re.compile("設定 .* 的分類"))
    box = button.bounding_box()
    assert box is not None and box["height"] >= 44 and box["width"] >= 44, box


def test_consumption_privacy_masks_list_and_summary(mocked_page: Page) -> None:
    """金額隱私遮蔽清單、摘要與可存取名稱中的金額。"""
    install(mocked_page, [{"id": 1, "date": "2026-12-05", "amount": 987654.32, "description": "隱私一般", "categoryId": 1}],
            [{"id": 2, "date": "2026-12-06", "amount": 987654.32, "description": "隱私刷卡", "categoryId": None}])
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(f"/consumption?{PERIOD}")
    expect(mocked_page.locator("body")).to_contain_text(UNIQUE_TEXT)

    mocked_page.get_by_role("button", name="隱藏金額").click()
    expect(mocked_page.locator("body")).not_to_contain_text(LEAK)
    snapshot = mocked_page.locator("body").aria_snapshot()
    assert not LEAK.search(snapshot), snapshot


def test_consumption_failure_shows_retry_without_previous_or_zero_results(mocked_page: Page) -> None:
    """換條件後載入失敗：不顯示前次條件的資料或假零，重試後才顯示新結果。"""
    fake = install(mocked_page, [{"id": 1, "date": "2026-12-05", "amount": 150, "description": "午餐", "categoryId": 1}],
                   [{"id": 2, "date": "2026-12-06", "amount": 500, "description": "高鐵", "categoryId": 2}])
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(f"/consumption?{PERIOD}")
    summary = mocked_page.get_by_test_id("consumption-summary")
    expect(summary).to_contain_text("NT$ 650")

    fake.fail_next_consumption = 1
    mocked_page.locator("#consumption-source").select_option("credit_card")
    table = mocked_page.get_by_role("table", name="消費明細")
    expect(table.get_by_role("alert")).to_be_visible()
    expect(table).not_to_contain_text("午餐")
    expect(summary).not_to_contain_text("NT$")
    expect(summary).not_to_contain_text("0 筆")

    table.get_by_role("button", name="重試").click()
    expect(summary).to_contain_text("NT$ 500")
    expect(table).to_contain_text("高鐵")
    expect(table).not_to_contain_text("午餐")


def test_consumption_recategorize_last_item_on_last_page_returns_to_valid_page(mocked_page: Page) -> None:
    """分類篩選下的末頁只剩一筆刷卡，改成其他分類後回到仍有資料的頁面。"""
    credit = [{"id": i, "date": day(i), "amount": 10, "description": f"餐{i}", "categoryId": 1} for i in range(1, 22)]
    fake = install(mocked_page, [], credit)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(f"/consumption?{PERIOD}&categoryId=1&page=2")
    table = mocked_page.get_by_role("table", name="消費明細")
    expect(mocked_page.get_by_text("2 / 2")).to_be_visible()
    rows = table.get_by_role("row").filter(has_text="餐")
    expect(rows).to_have_count(1)

    rows.first.get_by_role("button", name=re.compile("設定 .* 的分類")).click()
    dialog = mocked_page.get_by_role("dialog", name="設定刷卡分類")
    dialog.get_by_label("支出分類").select_option("2")
    dialog.get_by_role("button", name="儲存分類").click()

    expect(dialog).to_be_hidden()
    expect(mocked_page.get_by_text("1 / 1")).to_be_visible()
    expect(mocked_page).not_to_have_url(re.compile(r"page=2"))
    expect(table.get_by_role("row").filter(has_text="餐")).to_have_count(20)
    assert len(fake.category_updates) == 1 and fake.category_updates[0][1] == 2, fake.category_updates
