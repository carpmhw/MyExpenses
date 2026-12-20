from __future__ import annotations

import json
from typing import Any
from urllib.parse import parse_qs, urlparse

import pytest
from playwright.sync_api import Locator, Page, Route, expect

from tests.conftest import route_reference_options


PAGE_SIZE = 15
TOTAL = 40
CATEGORIES = [
    {"id": 1, "name": "餐飲", "type": "Expense", "icon": "", "color": "#4F759D", "sortOrder": 1},
    {"id": 2, "name": "薪資", "type": "Income", "icon": "", "color": "#6F8F5E", "sortOrder": 2},
]
CASH = {"id": 11, "name": "現金", "systemCode": "cash", "icon": "", "sortOrder": 1, "color": "#4F759D"}
SUMMARY = {
    "totalAmount": 123456789.5,
    "totalIncome": 98765432.25,
    "totalExpense": 24691357.25,
    "count": TOTAL,
    "dailyAverage": 1234.5,
    "maxAmount": 9876543.21,
}


def route_json(route: Route, payload: Any, status: int = 200) -> None:
    """回傳 JSON API 內容，讓案例精確控制交易資料與狀態碼。"""
    route.fulfill(status=status, content_type="application/json", body=json.dumps(payload))


def make_transaction(index: int, *, long_values: bool = False) -> dict[str, Any]:
    """產生依日期遞減的交易；每 6 筆換一天，讓同一頁跨多日、同日也會跨頁。"""
    day = 28 - index // 6
    income = index % 5 == 4
    description = f"早餐 {index + 1:02d}"
    amount = 85 + index
    if long_values and index == 0:
        description = "家庭聚餐與朋友生日派對的餐廳訂位、蛋糕、飲料與交通費用合併記錄"
        amount = 123456789.25
    return {
        "id": 1000 + index,
        "type": "Income" if income else "Expense",
        "amount": amount,
        "date": f"2026-11-{day:02d}",
        "description": description,
        "notes": "與同事分攤" if index % 3 == 0 else None,
        "categoryId": 2 if income else 1,
        "paymentMethodId": CASH["id"],
        "createdAt": f"2026-11-{day:02d}T04:00:00Z",
        "category": CATEGORIES[1] if income else CATEGORIES[0],
        "paymentMethod": CASH,
    }


def install_transaction_routes(page: Page, *, long_values: bool = False) -> list[dict[str, list[str]]]:
    """依查詢頁碼回傳多日、跨頁交易，並記錄每次列表查詢參數供斷言。"""
    queries: list[dict[str, list[str]]] = []

    def transactions(route: Route) -> None:
        request = route.request
        parsed = urlparse(request.url)
        if request.method != "GET" or not parsed.path.endswith("/transactions"):
            route.fallback()
            return
        query = parse_qs(parsed.query)
        queries.append(query)
        current_page = int(query.get("page", ["1"])[0])
        start = (current_page - 1) * PAGE_SIZE
        items = [make_transaction(index, long_values=long_values) for index in range(start, min(start + PAGE_SIZE, TOTAL))]
        route_json(route, {"items": items, "total": TOTAL, "page": current_page, "pageSize": PAGE_SIZE, "summary": SUMMARY})

    def reference_data(route: Route) -> None:
        """讓行動版交易表單使用與管理頁各自對應的回應格式。"""
        path = urlparse(route.request.url).path
        if path.endswith("/categories"):
            route_reference_options(route, CATEGORIES)
            return
        if path.endswith("/payment-methods"):
            route_reference_options(route, [CASH])
            return
        route.fallback()

    page.route("**/api/transactions**", transactions)
    page.route("**/api/categories**", reference_data)
    page.route("**/api/payment-methods**", reference_data)
    return queries


def assert_inside_viewport(page: Page, locator: Locator) -> None:
    """確認元素完整落在目前視窗內，不需捲動或橫滑即可看見。"""
    box = locator.bounding_box()
    viewport = page.viewport_size
    assert box is not None and viewport is not None
    assert box["x"] >= 0 and box["x"] + box["width"] <= viewport["width"] + 0.5, box
    assert box["y"] >= 0 and box["y"] + box["height"] <= viewport["height"] + 0.5, box


def assert_no_horizontal_overflow(page: Page) -> None:
    """確認頁面與所有可見元素都沒有超出視窗寬度的橫向內容；刻意可橫向捲動的分頁列除外。"""
    overflow = page.evaluate("""() => {
        const width = document.documentElement.clientWidth;
        return [...document.querySelectorAll('body *')]
          .filter(el => el.getClientRects().length > 0)
          .filter(el => !el.closest('[role="tablist"]'))
          .filter(el => el.getBoundingClientRect().right > width + 0.5)
          .map(el => `${el.tagName}.${el.className}`)
          .slice(0, 5);
    }""")
    assert overflow == []


def test_mobile_first_transaction_fits_first_screen(mocked_page: Page) -> None:
    """390 × 844 首屏需完整呈現第一筆交易的內容、方向、金額與操作入口。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/transactions")

    first = mocked_page.get_by_role("listitem").filter(has_text="早餐 01")
    expect(first).to_be_visible()
    assert_inside_viewport(mocked_page, first.get_by_text("早餐 01", exact=True))
    assert_inside_viewport(mocked_page, first.get_by_text("餐飲", exact=True))
    assert_inside_viewport(mocked_page, first.get_by_text("現金", exact=True))
    assert_inside_viewport(mocked_page, first.get_by_text("支出", exact=True))
    assert_inside_viewport(mocked_page, first.get_by_text("NT$ 85", exact=True))
    assert_inside_viewport(mocked_page, first.get_by_role("button", name="編輯 2026-11-28 早餐 01"))
    assert_inside_viewport(mocked_page, first.get_by_role("button", name="刪除 2026-11-28 早餐 01"))
    assert_no_horizontal_overflow(mocked_page)


def test_mobile_long_values_wrap_without_horizontal_scroll(mocked_page: Page) -> None:
    """長項目與大額金額需在手機寬度內換行，不得靠橫向捲動或裁切隱藏。"""
    install_transaction_routes(mocked_page, long_values=True)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/transactions")

    first = mocked_page.get_by_role("listitem").filter(has_text="家庭聚餐")
    expect(first.get_by_text("NT$ 123,456,789.25", exact=True)).to_be_visible()
    expect(mocked_page.get_by_text("NT$ 123,456,789.5", exact=True)).to_be_visible()
    assert_no_horizontal_overflow(mocked_page)


def test_mobile_row_actions_open_edit_and_delete_confirmation(mocked_page: Page) -> None:
    """手機列操作需可開啟編輯表單與刪除確認，且確認前不送出刪除。"""
    install_transaction_routes(mocked_page)
    deletes: list[str] = []
    mocked_page.on("request", lambda request: deletes.append(request.url) if request.method == "DELETE" else None)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/transactions")

    mocked_page.get_by_role("button", name="編輯 2026-11-28 早餐 01").click()
    dialog = mocked_page.get_by_role("dialog", name="編輯交易")
    expect(dialog.get_by_label("項目")).to_have_value("早餐 01")
    dialog.get_by_role("button", name="關閉").click()

    mocked_page.get_by_role("button", name="刪除 2026-11-28 早餐 01").click()
    expect(mocked_page.get_by_role("alertdialog").or_(mocked_page.get_by_role("dialog"))).to_contain_text("確定要刪除此交易記錄嗎")
    assert deletes == []


def test_desktop_keeps_named_transaction_table(mocked_page: Page) -> None:
    """桌面仍使用具 caption 的完整表格，手機清單不同時暴露給讀屏。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 1440, "height": 900})
    mocked_page.goto("/transactions")

    table = mocked_page.get_by_role("table", name="交易明細")
    expect(table).to_be_visible()
    expect(table.get_by_role("columnheader")).to_have_text(["序號", "日期", "類別", "類型", "項目", "金額", "支付方式", "備註", "操作"])
    expect(mocked_page.get_by_role("listitem").filter(has_text="早餐 01")).to_have_count(0)
    expect(table.get_by_role("button", name="編輯 2026-11-28 早餐 01")).to_be_visible()


def test_tablet_expands_secondary_columns(mocked_page: Page) -> None:
    """平板只保留主要欄位，支付方式與備註可逐列展開。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 800, "height": 1024})
    mocked_page.goto("/transactions")

    table = mocked_page.get_by_role("table", name="交易明細")
    expect(table.get_by_role("columnheader")).to_have_text(["日期", "類別", "類型", "項目", "金額", "操作"])
    toggle = table.get_by_role("button", name="展開 2026-11-28 早餐 01 的支付方式與備註")
    toggle.click()
    expect(table.get_by_role("button", name="收合 2026-11-28 早餐 01 的支付方式與備註")).to_have_attribute("aria-expanded", "true")
    expect(mocked_page.locator("#transaction-detail-1000")).to_contain_text("與同事分攤")
    assert_no_horizontal_overflow(mocked_page)


CATEGORY_DISTRIBUTION = [
    {"categoryId": 1, "categoryName": "餐飲", "color": "#4F759D", "icon": "", "total": 123456789.25, "percentage": 61.2},
    {"categoryId": 3, "categoryName": "交通與長途旅遊住宿費用", "color": "#8D6A88", "icon": "", "total": 52345.5, "percentage": 25.9},
    {"categoryId": 4, "categoryName": "娛樂", "color": "#6F8F5E", "icon": "", "total": 26000, "percentage": 12.9},
]


@pytest.mark.parametrize("width", [375, 390, 768, 1440])
def test_category_report_reflows_within_width(mocked_page: Page, width: int) -> None:
    """類別分布在各寬度下日期可操作、金額與比例不需橫滑，窄版圖表與清單上下排列。"""
    mocked_page.route("**/api/reports/category-distribution**", lambda route: route_json(route, CATEGORY_DISTRIBUTION))
    mocked_page.set_viewport_size({"width": width, "height": 900})
    mocked_page.goto("/reports")
    mocked_page.get_by_role("tab", name="類別分布").click()

    panel = mocked_page.get_by_role("tabpanel", name="類別分布")
    start = mocked_page.get_by_label("起日")
    end = mocked_page.get_by_label("迄日")
    for date_input in (start, end):
        expect(date_input).to_be_visible()
        assert_inside_viewport(mocked_page, date_input)
    start.fill("2026-01-01")
    expect(start).to_have_value("2026-01-01")

    list_item = panel.get_by_role("button").filter(has_text="交通與長途旅遊住宿費用")
    for text in ("NT$ 123,456,789.25", "61.2%", "NT$ 52,345.5", "25.9%"):
        target = panel.get_by_text(text, exact=True).first
        target.scroll_into_view_if_needed()
        box = target.bounding_box()
        assert box is not None and box["x"] >= 0 and box["x"] + box["width"] <= width + 0.5, (text, box)
    chart = panel.get_by_role("img", name="支出類別分布，詳細數值見下方資料表")
    chart_box = chart.bounding_box()
    item_box = list_item.bounding_box()
    assert chart_box is not None and item_box is not None
    if width < 768:
        assert item_box["y"] >= chart_box["y"] + chart_box["height"], (chart_box, item_box)

    panel.get_by_text("檢視資料表").click()
    table = panel.get_by_role("table", name="支出類別分布")
    expect(table.get_by_role("row")).to_have_count(4)
    cell = table.get_by_role("cell", name="NT$ 123,456,789.25")
    cell.scroll_into_view_if_needed()
    cell_box = cell.bounding_box()
    assert cell_box is not None and cell_box["x"] + cell_box["width"] <= width + 0.5, cell_box
    assert_no_horizontal_overflow(mocked_page)


CONTRAST_SCRIPT = """([selector, pseudo]) => {
    const el = document.querySelector(selector);
    const parse = value => value.match(/[\\d.]+/g).slice(0, 3).map(Number);
    const luminance = rgb => {
        const [r, g, b] = rgb.map(v => v / 255).map(v => v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    };
    let bgElement = el;
    let background = getComputedStyle(bgElement).backgroundColor;
    while (background === 'rgba(0, 0, 0, 0)' || background === 'transparent') {
        bgElement = bgElement.parentElement;
        background = getComputedStyle(bgElement).backgroundColor;
    }
    const foreground = getComputedStyle(el, pseudo).color;
    const [l1, l2] = [luminance(parse(foreground)), luminance(parse(background))].sort((a, b) => b - a);
    return { ratio: (l1 + 0.05) / (l2 + 0.05), foreground, background };
}"""


def open_with_theme(page: Page, path: str, *, dark: bool, width: int = 390, height: int = 844) -> None:
    """在 App 初始化前寫入主題偏好，避免沿用上一輪的明暗狀態。"""
    page.goto("/login")
    page.evaluate("dark => localStorage.setItem('darkMode', dark ? 'true' : 'false')", dark)
    page.set_viewport_size({"width": width, "height": height})
    page.goto(path)


@pytest.mark.parametrize("dark", [False, True])
def test_transaction_controls_are_labelled_with_readable_hints(mocked_page: Page, dark: bool) -> None:
    """交易篩選欄位皆有標籤，搜尋提示與日期提示在明暗模式對比至少 4.5:1。"""
    install_transaction_routes(mocked_page)
    open_with_theme(mocked_page, "/transactions", dark=dark)
    expect(mocked_page.locator("html")).to_have_class("dark" if dark else "")

    mocked_page.get_by_role("button", name="篩選條件").click()
    for name in ("起日", "迄日", "類別", "搜尋"):
        expect(mocked_page.get_by_label(name, exact=True)).to_be_visible()
    for selector, pseudo in (("#transaction-search", "::placeholder"), ("#transaction-date-hint", None)):
        result = mocked_page.evaluate(CONTRAST_SCRIPT, [selector, pseudo])
        assert result["ratio"] >= 4.5, (selector, result)


def test_row_actions_and_month_controls_have_touch_targets(mocked_page: Page) -> None:
    """交易列操作與總覽月份按鈕的觸控區至少 44 × 44 CSS px。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/transactions")
    targets = [
        mocked_page.get_by_role("button", name="編輯 2026-11-28 早餐 01"),
        mocked_page.get_by_role("button", name="刪除 2026-11-28 早餐 01"),
    ]
    for target in targets:
        box = target.bounding_box()
        assert box is not None and box["width"] >= 44 and box["height"] >= 44, box

    mocked_page.goto("/dashboard")
    for name in ("上一個月", "回到當月", "下一個月"):
        box = mocked_page.get_by_role("button", name=name).bounding_box()
        assert box is not None and box["width"] >= 44 and box["height"] >= 44, (name, box)


def test_mobile_drawer_keyboard_focus(mocked_page: Page) -> None:
    """以鍵盤開啟抽屜時焦點進入抽屜並循環，Escape 關閉後回到觸發鈕，切到桌面時解除背景隔離。"""
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/dashboard")
    menu = mocked_page.get_by_role("button", name="開啟選單")
    expect(mocked_page.get_by_role("button", name="切換為深色模式")).to_be_visible()
    menu.focus()
    mocked_page.keyboard.press("Enter")

    drawer = mocked_page.get_by_role("dialog", name="主選單")
    close = drawer.get_by_role("button", name="關閉選單")
    expect(close).to_be_focused()
    mocked_page.keyboard.press("Shift+Tab")
    expect(drawer.get_by_role("button").last).to_be_focused()
    mocked_page.keyboard.press("Tab")
    expect(close).to_be_focused()
    expect(mocked_page.locator("[inert]")).to_have_count(2)

    mocked_page.keyboard.press("Escape")
    expect(drawer).to_be_hidden()
    expect(menu).to_be_focused()
    expect(mocked_page.locator("[inert]")).to_have_count(0)

    menu.click()
    expect(close).to_be_focused()
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    expect(mocked_page.locator("[inert]")).to_have_count(0)
    expect(mocked_page.get_by_role("link", name="交易明細")).to_be_visible()
