from __future__ import annotations

import re

from playwright.sync_api import Page, expect

from tests.test_mobile_finance_layout import assert_no_horizontal_overflow, install_transaction_routes


def focused_id(page: Page) -> str:
    """回傳目前焦點元素的 id，用於比對實際鍵盤順序。"""
    return page.evaluate("() => document.activeElement?.id ?? ''")


def tab_sequence(page: Page, count: int) -> list[str]:
    """從目前焦點開始依序按 Tab，收集每一步的焦點 id。"""
    ids = [focused_id(page)]
    for _ in range(count):
        page.keyboard.press("Tab")
        ids.append(focused_id(page))
    return ids


def assert_subsequence(actual: list[str], expected: list[str]) -> None:
    """確認 expected 依序出現在 actual 中；中間可夾捷徑按鈕等其他焦點。"""
    position = 0
    for item in actual:
        if position < len(expected) and item == expected[position]:
            position += 1
    assert position == len(expected), (actual, expected)


def test_new_transaction_form_starts_with_amount_at_375(mocked_page: Page) -> None:
    """375px 新增表單以金額開始，鍵盤依金額、收支、項目、類別、支付、日期前進且無橫向溢位。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 375, "height": 812})
    mocked_page.goto("/transactions")
    mocked_page.get_by_role("button", name="+ 新增").click()

    dialog = mocked_page.get_by_role("dialog", name="新增交易")
    expect(dialog.get_by_label("金額")).to_be_focused()
    for name in ("支出", "收入"):
        target = dialog.get_by_role("radio", name=name).locator("..").bounding_box()
        assert target is not None and target["height"] >= 44, target
    ids = tab_sequence(mocked_page, 14)
    assert_subsequence(ids, [
        "transaction-amount",
        "transaction-type-expense",
        "transaction-description",
        "transaction-category",
        "transaction-payment-method",
        "transaction-date",
    ])
    assert_no_horizontal_overflow(mocked_page)
    for button in (dialog.get_by_role("button", name="取消"), dialog.get_by_role("button", name="建立支出")):
        box = button.bounding_box()
        assert box is not None and box["height"] >= 44, box


def test_edit_transaction_form_starts_with_date(mocked_page: Page) -> None:
    """編輯表單維持日期優先，焦點在原日期。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 375, "height": 812})
    mocked_page.goto("/transactions")
    mocked_page.get_by_role("button", name="編輯 2026-11-28 早餐 01").click()

    dialog = mocked_page.get_by_role("dialog", name="編輯交易")
    date = dialog.get_by_label("交易日期")
    expect(date).to_be_focused()
    expect(date).to_have_value("2026-11-28")
    assert_subsequence(tab_sequence(mocked_page, 6), ["transaction-date", "transaction-type-expense", "transaction-amount"])


def test_desktop_quick_entry_menu_cancel_restores_focus_and_choice_opens_income(mocked_page: Page) -> None:
    """展開側欄以鍵盤開啟快速新增：Escape 取消回到觸發鈕且不換頁，選收入則開啟一份收入草稿。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 1280, "height": 900})
    mocked_page.goto("/dashboard")
    trigger = mocked_page.get_by_role("button", name="快速新增")
    trigger.focus()
    mocked_page.keyboard.press("Enter")

    menu = mocked_page.get_by_role("menu")
    # 沒有範本時，常用範本區只剩「管理範本」入口。
    expect(menu.get_by_role("menuitem")).to_have_text(["支出", "收入", "信用卡消費", "提款", "管理範本"])
    mocked_page.keyboard.press("Escape")
    expect(menu).to_be_hidden()
    expect(trigger).to_be_focused()
    expect(mocked_page).to_have_url("/dashboard")

    mocked_page.keyboard.press("Enter")
    mocked_page.get_by_role("menuitem", name="收入").click()
    expect(mocked_page).to_have_url(re.compile(r"/transactions(\?.*)?$"))
    dialog = mocked_page.get_by_role("dialog", name="新增交易")
    expect(dialog.get_by_label("收入")).to_be_checked()
    expect(dialog.get_by_label("金額")).to_be_focused()
    amount = dialog.get_by_label("金額").bounding_box()
    switch = dialog.get_by_role("group", name="交易類型").locator("div").bounding_box()
    assert amount and switch
    assert switch["y"] == amount["y"]
    assert switch["height"] == amount["height"]
    expect(mocked_page.get_by_role("dialog")).to_have_count(1)

    mocked_page.go_back()
    mocked_page.go_forward()
    expect(mocked_page).to_have_url(re.compile(r"/transactions(\?.*)?$"))
    expect(mocked_page.get_by_role("dialog")).to_have_count(0)


def test_compact_sidebar_quick_entry_opens_withdrawal(mocked_page: Page) -> None:
    """平板精簡側欄的快速新增具名且可開啟提款的既有新增流程。"""
    mocked_page.set_viewport_size({"width": 800, "height": 1024})
    mocked_page.goto("/dashboard")
    mocked_page.get_by_role("button", name="快速新增").click()
    mocked_page.get_by_role("menuitem", name="提款").click()

    expect(mocked_page).to_have_url(re.compile(r"/withdrawals(\?.*)?$"))
    expect(mocked_page.get_by_role("dialog", name="新增提款")).to_be_visible()


def test_mobile_bottom_navigation(mocked_page: Page) -> None:
    """手機底部導覽可前往各頁、由「更多」開啟抽屜並回焦，快速新增的表單不被底列遮住。"""
    install_transaction_routes(mocked_page)
    mocked_page.set_viewport_size({"width": 390, "height": 844})
    mocked_page.goto("/dashboard")
    expect(mocked_page.locator('meta[name="viewport"]')).to_have_attribute("content", "width=device-width, initial-scale=1.0, viewport-fit=cover")

    bottom = mocked_page.get_by_role("navigation", name="底部導覽")
    for name in ("總覽", "明細", "快速新增", "帳戶", "更多"):
        target = bottom.get_by_role("link", name=name).or_(bottom.get_by_role("button", name=name))
        box = target.bounding_box()
        assert box is not None and box["height"] >= 44 and box["y"] + box["height"] <= 844, (name, box)

    more = bottom.get_by_role("button", name="更多")
    more.click()
    expect(mocked_page.get_by_role("dialog", name="主選單")).to_be_visible()
    mocked_page.keyboard.press("Escape")
    expect(more).to_be_focused()

    bottom.get_by_role("link", name="明細").click()
    expect(mocked_page).to_have_url(re.compile(r"/transactions(\?.*)?$"))
    expect(bottom.get_by_role("link", name="明細")).to_have_attribute("aria-current", "page")
    next_page = mocked_page.get_by_role("button", name="下一頁")
    next_page.scroll_into_view_if_needed()
    nav_box = bottom.bounding_box()
    page_box = next_page.bounding_box()
    assert nav_box is not None and page_box is not None
    assert page_box["y"] + page_box["height"] <= nav_box["y"], (page_box, nav_box)

    bottom.get_by_role("button", name="快速新增").click()
    mocked_page.get_by_role("menuitem", name="信用卡消費").click()
    expect(mocked_page).to_have_url(re.compile(r"/installments(\?.*)?$"))
    dialog = mocked_page.get_by_role("dialog", name="新增信用卡交易")
    expect(dialog).to_be_visible()
    for button in (dialog.get_by_role("button", name="取消"),):
        box = button.bounding_box()
        assert box is not None
        hit = mocked_page.evaluate(
            "([x, y]) => !!document.elementFromPoint(x, y)?.closest('[role=\"dialog\"]')",
            [box["x"] + box["width"] / 2, box["y"] + box["height"] / 2],
        )
        assert hit
