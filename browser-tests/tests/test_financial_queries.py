from __future__ import annotations

from urllib.parse import parse_qs, urlparse

from playwright.sync_api import Page, Route, expect

from tests.test_mobile_finance_layout import install_transaction_routes, route_json


CATEGORY_DISTRIBUTION = [
    {"categoryId": 1, "categoryName": "餐飲", "color": "#4F759D", "icon": "", "total": 1200, "percentage": 60},
    {"categoryId": 2, "categoryName": "薪資", "color": "#6F8F5E", "icon": "", "total": 800, "percentage": 40},
]
REPORT_URL = "/reports?tab=category&startDate=2026-03-01&endDate=2026-03-31"


def install_report_routes(page: Page) -> list[dict[str, list[str]]]:
    """回應類別分布並記錄交易列表查詢參數，讓案例核對追查帶入的條件。"""
    queries = install_transaction_routes(page)
    page.route("**/api/reports/category-distribution**", lambda route: route_json(route, CATEGORY_DISTRIBUTION))
    return queries


def assert_drilled_into_food(page: Page, queries: list[dict[str, list[str]]]) -> None:
    """確認進入一般支出第一頁，只帶支出、餐飲與報表起迄日。"""
    expect(page).to_have_url("/transactions?type=Expense&categoryId=1&startDate=2026-03-01&endDate=2026-03-31")
    expect(page.get_by_role("button", name="支出", exact=True)).to_have_attribute("aria-pressed", "true")
    expect(page.locator("#transaction-category")).to_have_value("1")
    expect(page.locator("#transaction-start-date")).to_have_value("2026-03-01")
    expect(page.locator("#transaction-end-date")).to_have_value("2026-03-31")
    expect(page.locator("#transaction-search")).to_have_value("")
    expect(page.get_by_text("1 / 3")).to_be_visible()
    last = queries[-1]
    assert last["type"] == ["Expense"] and last["categoryId"] == ["1"] and last["page"] == ["1"], last
    assert last["startDate"] == ["2026-03-01"] and last["endDate"] == ["2026-03-31"] and "search" not in last, last


def test_category_chart_click_drills_into_expenses_and_back_restores_selection(mocked_page: Page) -> None:
    """點擊圖表扇形選取類別，查看相關交易後返回與重新整理都還原分頁、日期與選取。"""
    queries = install_report_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/transactions?search=舊搜尋字")
    expect(mocked_page.locator("#transaction-search")).to_have_value("舊搜尋字")
    mocked_page.goto(REPORT_URL)

    food = mocked_page.get_by_role("button", name="餐飲 60.0% NT$ 1,200")
    chart = mocked_page.get_by_role("img", name="支出類別分布，詳細數值見下方資料表")
    expect(chart).to_be_visible()
    mocked_page.wait_for_timeout(500)
    box = chart.bounding_box()
    assert box is not None
    # 選取是切換式，只能點一次：點擊後立即讀取屬性可能早於 Vue 重繪，若據此重點會把選取取消。
    # 底部圖例約 32px；點在圓心右方 0.75 半徑處，落在從 12 點鐘順時針佔 60% 的「餐飲」扇形內。
    legend_height = 32
    radius = min(box["width"], box["height"] - legend_height) / 2
    mocked_page.mouse.click(box["x"] + box["width"] / 2 + radius * 0.75, box["y"] + (box["height"] - legend_height) / 2)
    expect(food).to_have_attribute("aria-pressed", "true")

    mocked_page.get_by_role("button", name="查看相關交易").click()
    assert_drilled_into_food(mocked_page, queries)

    mocked_page.go_back()
    expect(mocked_page).to_have_url(REPORT_URL + "&categoryId=1")
    expect(mocked_page.get_by_role("tab", name="類別分布")).to_have_attribute("aria-selected", "true")
    expect(food).to_have_attribute("aria-pressed", "true")
    mocked_page.reload()
    expect(mocked_page.get_by_role("button", name="餐飲 60.0% NT$ 1,200")).to_have_attribute("aria-pressed", "true")
    expect(mocked_page.locator("#report-start-date")).to_have_value("2026-03-01")


def test_category_keyboard_drill_down(mocked_page: Page) -> None:
    """只用鍵盤選取類別並開啟相關交易。"""
    queries = install_report_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto(REPORT_URL)

    food = mocked_page.get_by_role("button", name="餐飲 60.0% NT$ 1,200")
    food.focus()
    mocked_page.keyboard.press("Space")
    expect(food).to_have_attribute("aria-pressed", "true")
    link = mocked_page.get_by_role("button", name="查看相關交易")
    link.focus()
    mocked_page.keyboard.press("Enter")
    assert_drilled_into_food(mocked_page, queries)
