from __future__ import annotations

from urllib.parse import parse_qs, urlparse

import pytest
from playwright.sync_api import Page, Route, expect

from tests.conftest import route_json


VIEWPORTS = {"desktop": {"width": 1280, "height": 900}, "mobile": {"width": 390, "height": 844}}
MONTHS = [("2027-01", 7601), ("2027-02", 6263), ("2027-03", 6263), ("2027-04", 6263), ("2027-05", 6263), ("2027-06", 6264)]


def unpaid_api(route: Route) -> None:
    """以規格範例回應：業務日 2026/12/15，近期截至 2027/01/31，只有 1 月屬近期。"""
    url = urlparse(route.request.url)
    if url.path.endswith("/installments/unpaid-groups"):
        groups = [
            {"cardId": 5, "cardBankName": "跨月銀行", "cardLastFourDigits": "2309", "dueMonth": month, "earliestDueDate": f"{month}-09", "count": 1, "amount": amount}
            for month, amount in MONTHS
        ]
        route_json(route, {"items": groups, "groupCount": 6, "paymentCount": 6, "totalAmount": 38917, "recentThrough": "2027-01-31", "recentAmount": 7601})
        return
    query = parse_qs(url.query)
    month = query["dueMonth"][0]
    amount = dict(MONTHS)[month]
    route_json(route, {
        "cardId": 5,
        "dueMonth": month,
        "count": 1,
        "totalAmount": amount,
        "items": [{"paymentId": 90, "installmentId": 9, "period": 6, "periods": 6, "amount": amount, "dueDate": f"{month}-09", "description": "六期家電", "purchaseDate": "2026-12-08", "transactionId": None, "cardId": 5}],
    })


@pytest.mark.parametrize("viewport", ["desktop", "mobile"])
def test_recent_unpaid_groups_expand_detail_and_collapse(mocked_page: Page, viewport: str) -> None:
    """預設只列近期 1 組，可展開其餘 5 組查看明細再收合，近期 7,601 元與總額 38,917 元始終一致。"""
    mocked_page.route("**/api/installments/unpaid-*", unpaid_api)
    mocked_page.set_viewport_size(VIEWPORTS[viewport])

    mocked_page.goto("/installments")
    section = mocked_page.locator("section[aria-labelledby='unpaid-groups-title']")
    rows = section.locator("tbody tr")
    expect(rows).to_have_count(1)
    expect(rows.first).to_contain_text("2027-01")
    expect(section).to_contain_text("近期應繳（截至 2027/01/31） NT$ 7,601")
    expect(section).to_contain_text("未繳總額 NT$ 38,917")

    toggle = section.get_by_role("button", name="展開其餘 5 組")
    expect(toggle).to_have_attribute("aria-expanded", "false")
    toggle.focus()
    mocked_page.keyboard.press("Enter")
    expect(rows).to_have_count(6)
    collapse = section.get_by_role("button", name="收合為近期")
    expect(collapse).to_have_attribute("aria-expanded", "true")
    expect(collapse).to_be_focused()
    expect(section).to_contain_text("近期應繳（截至 2027/01/31） NT$ 7,601")
    expect(section).to_contain_text("未繳總額 NT$ 38,917")

    section.get_by_role("button", name="查看 跨月銀行 (2309) 2027-06 的應繳明細").click()
    detail = mocked_page.get_by_role("dialog")
    expect(detail).to_contain_text("六期家電")
    expect(detail).to_contain_text("NT$ 6,264")
    mocked_page.keyboard.press("Escape")
    expect(detail).to_be_hidden()

    expect(rows).to_have_count(6)
    collapse.click()
    expect(rows).to_have_count(1)
    expect(section.get_by_role("button", name="展開其餘 5 組")).to_have_attribute("aria-expanded", "false")
    expect(section).to_contain_text("近期應繳（截至 2027/01/31） NT$ 7,601")
    expect(section).to_contain_text("未繳總額 NT$ 38,917")
