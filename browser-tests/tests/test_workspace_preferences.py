from __future__ import annotations

import re

import pytest
from playwright.sync_api import Browser, Page, expect

from tests.test_mobile_finance_layout import CONTRAST_SCRIPT, install_transaction_routes


def html_is_dark_at_first_paint(page: Page) -> bool:
    """在 DOMContentLoaded 前讀取根元素，確認防閃爍 script 已套用主題。"""
    return page.evaluate("() => document.documentElement.classList.contains('dark')")


def test_fixed_and_system_theme_on_first_paint(browser: Browser, base_url: str) -> None:
    """固定淺色在系統為深色時首屏仍為淺色；跟隨系統時首屏依系統。"""
    context = browser.new_context(base_url=base_url, color_scheme="dark")
    page = context.new_page()
    page.goto("/login")
    page.evaluate("localStorage.setItem('darkMode', 'false')")
    page.add_init_script("window.__firstPaintDark = null; document.addEventListener('readystatechange', () => { if (window.__firstPaintDark === null) window.__firstPaintDark = document.documentElement.classList.contains('dark') })")
    page.reload()
    assert page.evaluate("window.__firstPaintDark") is False
    assert not html_is_dark_at_first_paint(page)

    page.evaluate("localStorage.removeItem('darkMode')")
    page.reload()
    assert page.evaluate("window.__firstPaintDark") is True
    context.close()


def test_settings_theme_choice_follows_system_again(mocked_page: Page) -> None:
    """設定頁固定深色後改回跟隨系統，會移除本機覆寫並立即跟隨系統。"""
    mocked_page.emulate_media(color_scheme="light")
    mocked_page.goto("/settings")
    mocked_page.get_by_label("深色", exact=True).check()
    expect(mocked_page.locator("html")).to_have_class("dark")
    assert mocked_page.evaluate("localStorage.getItem('darkMode')") == "true"

    mocked_page.get_by_label("跟隨系統").check()
    assert mocked_page.evaluate("localStorage.getItem('darkMode')") is None
    expect(mocked_page.locator("html")).not_to_have_class("dark")
    mocked_page.emulate_media(color_scheme="dark")
    expect(mocked_page.locator("html")).to_have_class("dark")


def open_with_preferences(page: Page, path: str, preferences: dict, *, dark: bool = False, width: int = 1280) -> None:
    """在 App 初始化前寫入本機偏好與主題，再開啟頁面。"""
    page.goto("/login")
    page.evaluate(
        "([prefs, dark]) => { localStorage.setItem('myexpenses.preferences', JSON.stringify({ version: 1, ...prefs })); localStorage.setItem('darkMode', String(dark)); }",
        [preferences, dark],
    )
    page.set_viewport_size({"width": width, "height": 900})
    page.goto(path)


@pytest.mark.parametrize("dark", [False, True])
def test_compact_density_keeps_touch_targets_and_aligned_amounts(mocked_page: Page, dark: bool) -> None:
    """緊湊密度縮減卡片與列表留白，但操作仍有 44px 觸控區；金額右對齊、等寬數字，明暗對比足夠。"""
    install_transaction_routes(mocked_page)
    open_with_preferences(mocked_page, "/transactions", {"density": "compact"}, dark=dark)
    expect(mocked_page.locator("html")).to_have_attribute("data-density", "compact")

    row = mocked_page.get_by_role("row").filter(has_text="早餐 01")
    cell = row.get_by_role("cell").first
    assert cell.evaluate("el => getComputedStyle(el).paddingTop") == "6px"
    amount_cell = row.get_by_role("cell", name="NT$ 85")
    assert amount_cell.evaluate("el => getComputedStyle(el).textAlign") == "right"
    assert amount_cell.evaluate("el => getComputedStyle(el).fontVariantNumeric") == "tabular-nums"
    edit = row.get_by_role("button", name="編輯 2026-11-28 早餐 01")
    box = edit.bounding_box()
    assert box is not None and box["height"] >= 44 and box["width"] >= 44
    card_padding = mocked_page.get_by_text("總金額", exact=True).evaluate("el => getComputedStyle(el.closest('.rounded-2xl')).paddingTop")
    assert card_padding == "16px"
    result = mocked_page.evaluate(CONTRAST_SCRIPT, ["#transaction-search", "::placeholder"])
    assert result["ratio"] >= 4.5, result


def test_comfortable_density_is_the_default(mocked_page: Page) -> None:
    """未設定時維持一般密度與原本的卡片留白。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/transactions")
    expect(mocked_page.locator("html")).to_have_attribute("data-density", "comfortable")
    card_padding = mocked_page.get_by_text("總金額", exact=True).evaluate("el => getComputedStyle(el.closest('.rounded-2xl')).paddingTop")
    assert card_padding == "24px"


def test_tablet_text_menu_and_compact_focus_hints(mocked_page: Page) -> None:
    """平板精簡列可用鍵盤開啟具名文字選單，Escape 還原焦點，側欄維持 64px；圖示聚焦時顯示名稱提示。"""
    mocked_page.set_viewport_size({"width": 800, "height": 1024})
    mocked_page.goto("/dashboard")
    aside = mocked_page.locator("aside")
    assert aside.evaluate("el => el.getBoundingClientRect().width") == 64

    trigger = mocked_page.get_by_role("button", name="開啟文字導覽")
    trigger.focus()
    mocked_page.keyboard.press("Enter")
    menu = mocked_page.get_by_role("menu")
    expect(menu.get_by_role("menuitem", name="信用卡交易")).to_be_visible()
    expect(menu.get_by_role("menuitem", name="信用卡管理")).to_be_visible()
    expect(menu.get_by_text("資產管理")).to_be_visible()
    mocked_page.keyboard.press("Escape")
    expect(menu).to_be_hidden()
    expect(trigger).to_be_focused()

    mocked_page.keyboard.press("Enter")
    mocked_page.get_by_role("menuitem", name="信用卡管理").click()
    expect(mocked_page).to_have_url("/credit-cards")
    assert aside.evaluate("el => el.getBoundingClientRect().width") == 64

    mocked_page.get_by_role("link", name="報表分析").focus()
    expect(mocked_page.get_by_test_id("compact-nav-hint")).to_have_text("報表分析")


def test_desktop_group_collapse_is_remembered(mocked_page: Page) -> None:
    """桌面收合分組後重新載入仍保持收合，且不影響側欄寬度偏好。"""
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/dashboard")
    group = mocked_page.get_by_role("button", name="系統管理")
    group.click()
    expect(group).to_have_attribute("aria-expanded", "false")
    expect(mocked_page.get_by_role("link", name="分類管理")).to_be_hidden()
    mocked_page.reload()
    expect(mocked_page.get_by_role("button", name="系統管理")).to_have_attribute("aria-expanded", "false")
    assert mocked_page.evaluate("localStorage.getItem('myexpenses.sidebar.collapsed')") is None
    expect(mocked_page.locator("aside")).to_have_class(re.compile(r"\bw-60\b"))


@pytest.mark.parametrize("dark", [False, True])
@pytest.mark.parametrize("density", ["comfortable", "compact"])
def test_core_flows_in_each_theme_and_density(mocked_page: Page, dark: bool, density: str) -> None:
    """四期核心流程（總覽自訂、查詢期間、快速新增金額優先表單、報表分組）在明暗與兩種密度下皆可操作。"""
    install_transaction_routes(mocked_page)
    open_with_preferences(mocked_page, "/dashboard", {"density": density, "defaultPeriod": "last30Days"}, dark=dark)
    expect(mocked_page.locator("html")).to_have_attribute("data-density", density)
    mocked_page.get_by_role("button", name="自訂總覽").click()
    expect(mocked_page.get_by_role("button", name="上移 近期活動")).to_be_enabled()

    mocked_page.get_by_role("link", name="交易明細").click()
    expect(mocked_page.locator("#transaction-preset")).to_have_value("last30Days")
    mocked_page.get_by_role("button", name="快速新增").click()
    mocked_page.get_by_role("menuitem", name="支出").click()
    expect(mocked_page.get_by_role("dialog", name="新增交易").get_by_label("金額")).to_be_focused()
    mocked_page.keyboard.press("Escape")

    mocked_page.get_by_role("link", name="報表分析").click()
    expect(mocked_page.get_by_role("tab", name="類別分布")).to_be_visible()
    assert_no_horizontal_overflow_in_main(mocked_page)


def assert_no_horizontal_overflow_in_main(page: Page) -> None:
    """主內容沒有超出視窗的橫向溢位（分頁列等刻意可捲動的區域除外）。"""
    overflow = page.evaluate("""() => [...document.querySelectorAll('main *')]
        .filter(el => !el.closest('[role="tablist"]') && el.getClientRects().length > 0)
        .some(el => el.getBoundingClientRect().right > document.documentElement.clientWidth + 0.5)""")
    assert overflow is False
