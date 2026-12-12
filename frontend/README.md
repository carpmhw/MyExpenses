# MyExpenses Frontend

Vue 3、TypeScript、Vite 與 Tailwind CSS 4 建置的 MyExpenses 前端。安裝、啟動與驗證指令見根目錄 [`README.md`](../README.md) 的「開發與驗證」；開發代理規範見 [`AGENTS.md`](../AGENTS.md)。

## 非同步資料可靠性

核心頁面使用 `useAsyncQuery` 管理以 `normalizeQueryKey` 產生的查詢身份。查詢函式必須接收 `AbortSignal` 並傳給 `api`，查詢身份改變時會清除舊資料，同身份 `refresh()` 則保留舊資料並呈現 refreshing/stale 狀態。

使用 `useAsyncMutation` 執行需要伺服器確認的寫入。按鈕流程應等待 `submit()` 完成，再使用 canonical response 或呼叫受影響 query 的 `refresh()`；refresh 失敗不可把已確認的 mutation 改報為失敗。金融 create command 的 retry key 由 `createIdempotencyKeyState` 依 canonical payload 管理，未變更的 uncertain retry 會重用原 key。

查詢內容應以 `QueryState` 或帶有 `error`、`refreshing`、`retry` 的 `DataTable` 呈現。取消或被較新 query 取代的 request 不應顯示錯誤；真正的 error、empty、stale 與 last-success 時間則必須保持可見。

## 快速記帳入口與連續新增

- **入口**：桌面與平板側欄的「快速新增」選單（精簡側欄只顯示圖示），手機則由底部導覽「總覽／明細／新增／帳戶／更多」的「新增」開啟，可選支出、收入、信用卡消費或提款。「更多」開啟既有的完整選單抽屜。
- **一次性意圖**：`composables/useQuickEntry.ts` 只在記憶體保存待開啟的類型，不寫入網址或瀏覽歷史。目的頁以 `useQuickEntryTarget` 在掛載時（跨頁）或意圖變更時（同頁）消費並清除，再呼叫該頁原有的 `openCreate`；導覽被取消或被導向他處時意圖即清除。因此取消表單後重新整理、返回或前進都不會重播新增，也不會自動送出或改動列表篩選。
- **沿用原流程**：信用卡消費與提款入口只是捷徑，仍由各頁的 `useFormDefault` 讀取伺服器固定預設、保護手動選擇，需冪等鍵的命令在結果不明時以原鍵與原 payload 重試。
- **一般交易表單**：`TransactionForm` 依模式產生 DOM 順序——新增（含快速、複製、連續新增）為金額、收支、項目、類別、支付、日期、備註、摘要並聚焦金額；編輯維持日期優先。常用類別與支付捷徑取本次工作階段最近成功使用的相容選項，不足時以選單前四筆補滿；空白備註預設收合。
- **複製**：交易列的「複製」以白名單建立新增草稿，日期改為系統時區今天；失效的類別或信用卡支付會清空並提示重選，只會呼叫 `transactions.create`。
- **儲存並繼續**：僅一般新增提供，與「建立」共用驗證及送出鎖。確認寫入成功後才開啟同收支類型的乾淨草稿並聚焦金額；之後列表重新整理失敗只標示過期並可重試讀取，不會重送。驗證失敗、確認拒絕或結果不明時保留草稿，不前進也不自動重送。一般交易不使用冪等鍵。
