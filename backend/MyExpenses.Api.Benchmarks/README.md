# 消費查詢量測

`/api/consumption`（`ConsumptionQueryService.QueryAsync`）的手動量測入口。此專案不在 `dotnet test` 範圍內，常規測試不會建立大量資料或執行壓測；效能數字只用於同一台機器上的前後比較，不做共享 CI 的時間斷言。

## 量測內容

- **資料**：`ConsumptionDataSeeder` 以固定種子在隔離的檔案型 SQLite 建立資料，涵蓋 2022–2026 五年分布，普通交易與信用卡分期約 7:3。資料中混入約 5% 收入、約 3% 生活分類（半數為「信用卡帳單」繳款）、約 2% 軟刪除、約 3% 跨期關聯（購買日與普通端相差 ±40 天）及約 0.3% 多重關聯，並包含同日同 ID、中文及大小寫混合的描述。總筆數為交易加分期的合計，預設種子 `20261220`。
- **實作**：`baseline` 是凍結的原版演算法（`BaselineConsumptionQuery`），`candidate` 是目前的正式服務。兩者使用同一個資料庫檔案及程序，並在每一輪交換執行先後。
- **一致性**：暖機時逐次將兩者回應序列化為 JSON 並比對。只要有一個欄位不同，程式就會在工作目錄寫出 `mismatch-*.json`，並以結束碼 2 中止。
- **場景**（頁長 20）：全期首頁、全期尾頁、單月（2026-06）首頁、普通來源、信用卡來源、分類篩選、關鍵字 `coffee`，以及零命中搜尋。
- **指標**：每個場景暖機 5 次、交錯量測 30 次。記錄服務呼叫耗時的中位數與最近秩 P95、每次呼叫的平均 GC 配置量、SQL 次數，以及每條 SQL 的 `EXPLAIN QUERY PLAN`。耗時不含建庫、網路與 JSON 序列化。

## 執行

在 repository 根目錄執行，並使用 Release 組態：

```bash
# 確認相同種子重建後內容逐欄一致（比對 SHA-256）
dotnet run -c Release --project backend/MyExpenses.Api.Benchmarks -- verify-seed --size 10000
dotnet run -c Release --project backend/MyExpenses.Api.Benchmarks -- verify-seed --size 100000

# 建立資料並量測；每種資料量各跑一次
dotnet run -c Release --project backend/MyExpenses.Api.Benchmarks -- run --size 10000
dotnet run -c Release --project backend/MyExpenses.Api.Benchmarks -- run --size 100000
```

可選參數：`--seed <整數>`、`--warmup <次數>`、`--iterations <次數>`、`--work-dir <目錄>`，以及 `--reuse true`（沿用既有資料庫，不重建）。

結果寫入 `artifacts/consumption-benchmark/`（已被 Git 忽略）：

- `results-<筆數>-<時間>.md`：環境、資料雜湊、比較表與查詢計畫。
- `results-<筆數>-<時間>.json`：每一輪的原始耗時、配置量與 SQL 次數。

資料庫檔案同樣放在這個目錄，不要提交。比較前後版本時，需在同一台機器上分別以兩個版本執行；每次執行都會同時量測當下的 `candidate` 與固定的 `baseline`。執行期間避免同時進行建置、測試或其他高負載工作。
