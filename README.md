<div align="center">
  <img src="frontend/public/favicon.svg" width="96" alt="MyExpenses logo">

# MyExpenses

**單一 owner、自架式的個人財務管理系統**

[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![SQLite](https://img.shields.io/badge/SQLite-003B57?logo=sqlite&logoColor=white)](https://www.sqlite.org/)
[![Vue](https://img.shields.io/badge/Vue-3.5-4FC08D?logo=vuedotjs&logoColor=white)](https://vuejs.org/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://docs.docker.com/compose/)
[![MCP](https://img.shields.io/badge/MCP-Server-000000?logo=modelcontextprotocol&logoColor=white)](https://modelcontextprotocol.io/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

[核心功能](#核心功能) · [快速開始](#快速開始) · [部署設定](#部署設定) · [MCP Server](#mcp-server) · [開發與驗證](#開發與驗證)
</div>

MyExpenses 集中管理日常收支、信用卡交易、多幣別帳戶、股票投資與財務快照，並可透過 MCP 讓已授權的 AI agent 安全查詢及記帳。

## 核心功能

- **收支與帳戶**：管理收入、支出、分類、付款方式，以及 TWD、USD、JPY、CNY、HKD 帳戶與 TWD 換算。
- **提款與轉帳**：ATM 提款與網路匯款繳卡費會依帳戶原幣同步扣款；匯款依實付扣款、按勾選期款全額結清並保存正負差額，刪除時一併還原。沒有逐筆刷卡資料時可不勾選期款，只記錄實付卡費：紀錄標示「未關聯期款」，計入資金流出但不計入消費，也不改變任何期款；日後補登刷卡只計該筆消費，不會自動結清。匯款建立後只能修改說明，更新 API 若帶有期款清單（含 null 或空陣列）會整筆回 `409 transfer_locked`；要更正請刪除後重新登記。匯款送出後若無法確認結果，請用「重試原匯款」以原內容重試，不會重複扣款；登出或重新載入頁面後無法再重試，請先核對紀錄。升級前既有提款標為未同步歷史紀錄，不追溯扣款。
- **信用卡交易**：建立一次付清或分期消費，追蹤每期應繳與付款狀態；未繳應付款由付款時程按卡片與截止月份彙總（系統估算，非銀行正式帳單），預設列出逾期、本月及下月群組，並列近期應繳與未繳總額，其餘月份可展開查看。
- **消費明細**：在「消費明細」（`/consumption`）合併檢視一般支出與刷卡消費，可依期間、來源、分類與關鍵字篩選，並追查原始紀錄或為刷卡補分類。
- **財務快照**：保存資產負債、換算匯率與歷史明細，並比較不同時間點的淨資產。
- **股票投資台帳**：記錄期初部位、買賣、費稅、現金股利與股票股利，支援台灣上市／上櫃行情。
- **分析報表**：檢視收支、分類、淨資產、信用卡應繳預測、持股結構、市場風險、TWR 與 XIRR。
- **自動化排程**：執行財務快照、即時股價更新與歷史行情同步，並保留執行狀態。
- **月結與年度總結**：月底自動產生月報與年報並定格保存，以站內摘要卡片與未讀紅點提示。
- **MCP 整合**：以具 scopes 的 API token 授權 AI agent 查詢資料、建立交易及復原交易。

每期預計截止日依刷卡日與卡片設定推算：刷卡日在結帳日當天或之前以當月結帳，之後以次月結帳；繳款日小於結帳日時，首期在結帳次月到期，否則在結帳當月到期。之後逐期加一個月，以設定的繳款日為準，該月沒有這一天才取月底。例如每月 23 日結帳、9 日繳款，2026/12/08 刷卡分六期時為 2027/01/09 至 2027/06/09；新增時的預覽、建立與重建時程使用相同規則。推算不考慮假日與銀行入帳延遲。

信用卡交易新建與付款時程重建的期數限制為 1 至 60 期。變更前已存在的超過 60 期分期仍可查詢及標記既有付款，但不可重建超限時程。舊版 composite 命令建立的 `Transaction` 與 `Installment` 是獨立的歷史紀錄；兩者可分別編輯、刪除或還原，`TransactionId` 僅保留為歷史關聯，不會觸發同步或級聯生命週期。

### 刷卡分類與消費查詢

- **分類類型（Breaking）**：一般交易（含可還原的軟刪除交易）或信用卡消費已使用的分類，仍可改名或換圖示。若 `PUT /api/categories/{id}` 或 `POST /api/categories/restore-defaults` 會改變其收支類型，整次操作回 409（`code: category_type_in_use`），不儲存任何修改。只有範本引用時可變更類型，不相容的範本參照會標示失效。
- **新增 ID（Breaking）**：`POST /api/categories`、`POST /api/payment-methods` 與 `POST /api/credit-cards` 忽略請求中的 `id`。請省略此欄位，改用 201 回應中的 `id` 與 `Location`。刪除後即使同名重建，舊範本仍保留失效的參照，須重新選擇或清除選填欄位。
- **分類新增範圍**：新增分類僅保存分類本身的欄位，忽略 `transactions` 關聯內容。請透過交易 API 另行記帳。
- **選填分類**：信用卡交易可指定一個支出類別，`POST /api/installments` 與 `PUT /api/installments/{id}` 接受選填的 `categoryId`；收入或不存在的類別回 400。新增時省略分類會維持原本的冪等雜湊，舊收據可照常回放；同一 `Idempotency-Key` 改帶不同分類回 409。一般 PUT 省略 `categoryId` 時保留原分類。
- **補分類**：`PUT /api/installments/{id}/category` 的 body 必須包含 `categoryId`，整數代表設定、`null` 代表清除。這個路由只改分類，不重建時程、不動已繳期款或匯款結清關聯，超過 60 期的歷史刷卡也可使用。它只開放瀏覽器 owner，API token 即使有全部交易權限也會收到 403。
- **歷史資料**：升級 migration（`AddInstallmentCategory`）只新增可為空的欄位，既有刷卡全部維持未分類。系統不會依描述或舊 composite 的關聯普通交易推測分類；已使用的類別不能刪除。
- **消費查詢（Breaking）**：`/api/consumption` 指定 `categoryId` 時，會同時納入符合的普通支出與已分類刷卡；`source=credit_card` 搭配有效分類改為正常查詢（原本回 400），分類 ID 為 0 或負數仍回 400。只想查一般支出的舊客戶端請明確帶 `source=ordinary`，例如 `/api/consumption?startDate=2026-09-01&endDate=2026-09-30&categoryId=7&source=ordinary`。
- **未分類涵蓋**：回應的 `coverage.creditCardCategoriesAvailable` 改為 `true`，並新增 `uncategorizedCount`／`uncategorizedAmount`。兩者依相同的日期、來源與搜尋條件，在去除歷史關聯重複及排除卡費之後、套用分類篩選與分頁之前統計。指定分類時，未分類刷卡不在結果內；未指定分類時已含在總額。例如一般餐飲 150、已分類餐飲刷卡 500、未分類刷卡 200，查餐飲得到總額 650（一般 150、刷卡 500），並揭露未分類 1 筆 200。
- **報告不變**：已保存的月結、年度報告與財務快照不會因補分類而重算；報告的信用卡消費仍按卡片彙總。
- **網頁操作**：新增信用卡交易時可選填「支出分類」，留空即為未分類；分類選項載入失敗時仍可儲存未分類的刷卡。既有刷卡在「信用卡交易」列表或「消費明細」按「設定分類」逐筆設定或清除，編輯表單不改分類。
- **消費明細頁**：預設為系統時區的本月，摘要顯示完整篩選結果的總額、一般與刷卡小計及未分類刷卡，不以當頁加總。每筆標示來源與分類，「原始紀錄」依來源開啟一般交易或刷卡，可再前往原頁面；返回時保留條件與頁碼。在分類篩選下補分類使最後一頁沒有資料時，會回到最後一個有效頁。查詢失敗時顯示重試，不顯示前次條件的結果或假的零；金額隱私模式同樣遮蔽清單與摘要。

### 月結與年度總結報告

- **產生時間**：每月最後一天 23:50（系統時區）產生當月月報；12 月同一次再產生年度年報。報告可在「總結報告」（`/summaries`）瀏覽，同一期間只會有一份。
- **月報內容**：收支總覽（含與上月差額）、支出分類 Top 5、信用卡消費（依購買日，不含卡費繳款）、分期與帳單、淨值變化、投資（已實現損益與股息）。金額以 TWD 表示。
- **年報內容**：產生時重新查詢整年資料，包含 12 個月拆解與年度 TWR／XIRR；全年 12 份月報齊全且收支加總不一致時標示差額（月報產生後有帳目異動）。
- **定格**：報告保存產生當時的數值，之後補登、修改、刪除帳目或快照，以及行情變動，都不會改寫既有報告。
- **月結快照**：月底當天在股價更新完成後已有快照就直接共用（週末不受股價更新時間限制），否則建立一張新快照；兩者都在快照列表與明細標示「月結」。自動快照時間設在 23:45–23:59 會提示可能與月結同時執行，建議改為 23:00–23:44（不阻擋儲存）。
- **錯過時補產生**：停機或失敗而未產生時，服務下次檢查會依月份順序補產生；保存時系統時區日期已晚於期末日的報告才標示「補產生」（月底時間窗內失敗後於同日成功者不標示）。淨值改用期末當天或之前、當月內最近的既有快照並標示日期；沒有快照則顯示缺資料，不以當下行情推估。開啟自動快照可提高補產生時的淨值準確度。
- **起點**：從功能啟用的當月開始，不補產生更早的月份或年度。
- **失敗重試**：各期間獨立產生；某期間持續失敗時依序間隔 1、2、4、8、16 小時，之後每 24 小時重試，不設次數上限。服務重啟後的第一次檢查會立即重試。執行紀錄可在 `/schedules` 查看。
- **站內提示**：有未讀報告時，Dashboard 顯示最新一份的摘要卡片，側邊欄「總結報告」顯示紅點。開啟報告或關閉卡片即標記已讀，狀態跨裝置一致。API token 具 `reports:read` 可讀取報告，但不能標記已讀。

### 固定預設帳戶與信用卡

- 在「銀行帳戶管理」與「信用卡管理」列表點選空心星星（設為預設），可各自指定一個固定預設；實心星星表示目前預設，改設其他項目會取代原預設。
- 設定保存於伺服器並跨裝置共用，每次開啟「新增提款」或「新增信用卡交易」時重新讀取；已開啟的表單不會被其他裝置的變更強制切換。
- 當次仍可改選，且不會改寫固定預設；編輯既有紀錄保留原帳戶／卡片。
- 初始未設定或預設項目成功刪除後，欄位留空並要求手動選擇；讀取失敗會顯示提示，不會偷偷選清單第一筆。既有金融資料的刪除限制不變。
- 第一版提供設定與替換，不另提供取消預設操作。此偏好只用於上述新增表單，不套用至卡費繳款、其他交易或 MCP／API 的隱含 ID 選擇。

## 技術架構

- **Backend**：.NET 10、ASP.NET Core Minimal APIs、EF Core 10、SQLite
- **Frontend**：Vue 3.5、TypeScript 6、Vite 8、Tailwind CSS 4、Chart.js
- **Authentication**：Session cookie、JWT、TOTP 2FA、recovery codes、API token scopes
- **MCP Server**：Node.js、TypeScript、Model Context Protocol SDK
- **Deployment**：Docker Compose、nginx reverse proxy
- **Testing**：xUnit、Node.js test runner、Vitest、pytest、Playwright Firefox

> [!IMPORTANT]
> Production 只能經 nginx 入口存取。Backend `5000` port 僅供容器或 process network 使用，不應發布到 host。

## 快速開始

需要 Docker Engine、Docker Compose v2 與 OpenSSL。先產生兩個不同且至少 32 字元的 secret：

```bash
umask 077
export MYEXPENSES_JWT_SECRET="$(openssl rand -hex 32)"
export MYEXPENSES_BOOTSTRAP_SECRET="$(openssl rand -hex 32)"
```

啟動雙容器版本：

```bash
docker compose up -d
```

或啟動 single-image 版本：

```bash
docker compose -f docker-compose.single.yml up -d
```

開啟 `http://localhost`，並確認服務狀態：

```bash
curl --fail http://localhost/health/live
curl --fail http://localhost/health/ready
```

### 首次 Owner Setup

1. 等待 `/health/ready` 成功後開啟網站。
2. 輸入 email、display name、password 與 bootstrap secret 建立唯一 owner。
3. 確認能重新登入後設定 2FA，並離線保存 recovery codes。
4. 從 runtime configuration、secret manager 與 shell 移除 bootstrap secret。

> [!WARNING]
> Owner 建立後 registration 會永久關閉。若既有資料庫包含多個 User，請先停機並建立 verified backup，再人工 reconciliation；系統不會自動刪除或選擇 User。

## 部署設定

| 變數 | 說明 |
| --- | --- |
| `MYEXPENSES_JWT_SECRET` | Production 必填，至少 32 字元且每個 deployment 獨立。 |
| `MYEXPENSES_BOOTSTRAP_SECRET` | 空資料庫首次建立 owner 時必填；完成後移除。 |
| `MYEXPENSES_DEPLOYMENT_MODE` | `Local`、`Lan` 或 `Remote`；預設 `Local`。 |
| `MYEXPENSES_BIND_ADDRESS` | nginx host bind；預設 `127.0.0.1`。 |
| `MYEXPENSES_PUBLIC_ORIGIN` | Canonical browser origin，不可包含 path 或 `/api`。 |
| `MYEXPENSES_COOKIE_SECURE` | HTTP 為 `false`；Remote HTTPS 必須為 `true`。 |
| `MYEXPENSES_HTTP_PORT` | nginx host port；預設 `80`。 |
| `MYEXPENSES_TRUSTED_EDGE_NETWORKS` | nginx 信任的 external edge 明確 CIDR/IP。 |
| `Deployment__TrustedProxies__0` | Backend 信任的直接上游 nginx 明確 IP。 |
| `Deployment__TrustedNetworks__0` | Backend 信任的直接上游 nginx 明確 CIDR。 |
| `TZ` | 初始時區；預設 `Asia/Taipei`，之後以資料庫中的系統時區為準。 |

| Mode | 入口與限制 |
| --- | --- |
| `Local` | 預設綁定 `127.0.0.1`，通常使用 `http://localhost`。 |
| `Lan` | 綁定明確 LAN address。Plain HTTP 只適合可信 home network，不可直接暴露到 internet。 |
| `Remote` | 必須使用 HTTPS、Secure cookie 及明確的 proxy/network 信任範圍；HTTP 必須 redirect 到 HTTPS 或被拒絕。 |

Remote 範例：

```bash
export MYEXPENSES_DEPLOYMENT_MODE=Remote
export MYEXPENSES_BIND_ADDRESS=127.0.0.1
export MYEXPENSES_PUBLIC_ORIGIN=https://expenses.example.com
export MYEXPENSES_COOKIE_SECURE=true
export MYEXPENSES_TRUSTED_EDGE_NETWORKS=192.0.2.10/32
export Deployment__TrustedNetworks__0=172.20.0.0/16
```

> [!WARNING]
> 上例 CIDR 僅為示意。部署前須換成實際且最小的信任範圍，不得使用 `0.0.0.0/0` 或 `::/0`。TLS、DNS、firewall、HTTP-to-HTTPS policy 與 forwarded headers sanitization 由 external edge 負責。

`MYEXPENSES_TRUSTED_EDGE_NETWORKS` 控制 external edge 到 nginx；`Deployment__TrustedProxies__0`／`Deployment__TrustedNetworks__0` 控制 nginx 到 backend。Single-image 版本透過 loopback 通訊，不需加入 Docker network。

Data Protection keys、SQLite database 與 backups 都使用 persistent volumes。遺失 keys 會讓既有 browser sessions 失效，但不會刪除財務資料。

映像來源驗證與警告排查流程見 [映像來源與 Query 10103 診斷](docs/image-provenance-query-10103.md)。

### 容器健康檢查

正式映像與 Compose 使用相同的就緒探測，穩定運行時每 30 秒檢查一次 `/health/ready`，Docker 逾時 5 秒，連續 4 次失敗判定 `unhealthy`。

| 服務 | 探測目標 | 啟動寬限期 |
| --- | --- | --- |
| 雙容器 `backend` | `http://127.0.0.1:5000/health/ready`，curl 須回應 HTTP 200 | 15 秒 |
| 雙容器 `frontend` | 經本機 nginx 的 `/health/ready`，wget 成功 | 5 秒 |
| 單容器 `app` | 經本機 nginx 的 `/health/ready`，curl 須回應 HTTP 200 | 20 秒 |

三者都帶 `X-Forwarded-Proto: https`，檢查的是 SQLite 就緒狀態而非程序存活。

- **啟動**：雙容器的 `frontend` 等 `backend` 健康後才啟動；寬限期結束後的探測間隔為 30 秒，首次回報 `healthy` 可能比過去晚。單容器在啟動 nginx 前每秒輪詢後端，不受探測週期影響。
- **故障與恢復**：持續立即失敗時，約 90–120 秒（另加各次探測耗時）轉為 `unhealthy`；恢復後最多約 30 秒再加一次探測時間回到 `healthy`，並清除失敗計數。`unhealthy` 不會自動重啟容器。
- **手動檢查**：不必等待探測週期，直接查詢入口或容器狀態：

  ```bash
  curl --fail http://localhost/health/ready
  docker inspect --format '{{json .State.Health}}' <container>
  ```

- **開發環境**：`docker-compose.development.yml` 明確覆寫為 10 秒／12 次，維持快速回饋。
- **套用**：重新建置映像後，以原 Compose 專案及資料卷重新建立容器，再用 `docker inspect --format '{{json .Config.Healthcheck}}' <container>` 確認實際設定。只更新 Compose 就能套用新週期；直接使用映像的部署須更新映像才有新預設。
- **回退**：還原原設定與映像並重新建立容器，保留資料、備份及 Data Protection keys 的 volumes。

## MCP Server

透過 stdio 讓 AI agent 查詢帳目與消費、建立及復原交易。需要 Node.js 20 以上，以及在 MyExpenses UI 建立的 API token。

```bash
cd backend/myexpenses-mcp-server
npm ci
npm run build

export MYEXPENSES_API_URL=http://localhost
export MYEXPENSES_API_TOKEN=TOKEN_CREATED_IN_MYEXPENSES
npm start
```

- **連線**：`MYEXPENSES_API_URL` 使用 reverse-proxy origin，不加 `/api`；Remote 使用 HTTPS。
- **授權**：依所需工具授予最小 scopes，純查帳不需寫入權限。Token 僅在建立時顯示，不可提交至 repository 或公開 log。
- **Client 設定**：由 stdio client 執行 `node <專案絕對路徑>/backend/myexpenses-mcp-server/dist/index.js`，並注入上述兩個環境變數。

完整 scopes、記帳流程、查詢規則與驗證方式見 [MCP 使用文件](backend/myexpenses-mcp-server/README.md)。

## 備份與還原

Production database 預設位於 `/app/data/MyExpenses.db`，verified backups 位於 `/app/data/backups`。啟動時若有 pending migrations，application 會先建立 recovery point；備份失敗時不會套用 migration。

Compose 使用 named volumes；操作前須將 volumes 掛載到具備 repository scripts 與 `sqlite3` 的受控環境，並將以下路徑換成實際 mount path。

建立 verified backup：

```bash
MIGRATION_ID="$(sqlite3 /app/data/MyExpenses.db \
  'SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;')"

sh scripts/backup-sqlite.sh \
  /app/data/MyExpenses.db \
  /app/data/backups \
  "$MIGRATION_ID" \
  7
```

還原前先停止 application，再執行：

```bash
sh scripts/restore-sqlite.sh <active-database> <verified-backup>
```

Restore script 會驗證 metadata 與 integrity、建立 rollback copy，再 atomic replacement active database。重新啟動後確認 health、Owner 登入、registration 狀態、代表性財務資料及 Browser/MCP 讀寫；確認完成前不要刪除 rollback copy。

> [!IMPORTANT]
> SQLite database、verified backups 與 Data Protection keys 都是敏感資料；off-host 保存前應加密並限制存取權限。

### 舊信用卡帳單退役（`RetireCreditCardBills`）

未繳應付款改由付款時程（`/api/installments/unpaid-groups`、`unpaid-items`）產生，`/api/credit-card-bills` 全部端點已移除，最後一個 migration 會刪除 `CreditCardBills` 表。舊帳單與期款沒有可靠對應，系統不會由舊帳單推造付款，也不會改寫既有財務快照或定格報告。

1. **停寫**：升級前停止 application 與任何會寫入的外部呼叫端，確認沒有 client、腳本或 MCP 設定仍呼叫 `/api/credit-card-bills`；此 API 只開放 browser owner，API token 原本即無權呼叫。
2. **空表**：啟動時照常先建立 pre-migration verified backup，再自動套用 migration，不需額外確認。
3. **非空表**：啟動 preflight 會把全部欄位逐列匯出至 backup 目錄（預設 `/app/data/backups/credit-card-bills-<雜湊前 16 碼>.json`，位於版本庫外），讀回逐欄核對後**中止啟動且不套用任何 migration**，錯誤訊息列出筆數、匯出路徑與 SHA-256。匯出核對失敗或未設定匯出目錄時同樣中止。
4. **核對**：另用上方 `scripts/backup-sqlite.sh` 建立 verified backup，在隔離環境以 `scripts/restore-sqlite.sh` 還原副本，逐欄比對副本中的 `CreditCardBills` 與匯出檔的筆數、金額、日期、付款狀態及 `CardId` 對應的卡片；不要只比對筆數，也不要以空白測試庫推斷正式資料。無法完成核對就停止升級。
5. **確認**：核對無誤後設定 `MYEXPENSES_LEGACY_BILLS_EXPORT_SHA256=<錯誤訊息中的 SHA-256>`（對應 `LegacyCreditCardBills__ConfirmedExportSha256`）並重新啟動。若匯出後資料又有變動，雜湊不符，preflight 會重新匯出並再次阻擋。
6. **驗收與回復**：驗收完成前保持停寫。失敗時以升級前 verified backup 搭配對應的舊版 image 還原；`Down` 只會重建空表，不能用來找回資料。若已恢復寫入，先保存並核對新增異動再還原，避免覆蓋正式資料。

### 跨月卡截止日校正（`CorrectCrossMonthInstallmentDueDates`）

舊版把結帳月當成首期繳款月，繳款日小於結帳日的卡片（例如每月 23 日結帳、9 日繳款）會提前一個月顯示逾期。此 migration 只處理未繳期款：當截止日與「以目前卡片設定、刷卡日及原始期序推算的舊日期」完全相符時，原位改成新規則日期。期款 ID、金額、付款狀態、匯款關聯、財務快照及定格報告都不會變動。已繳、缺截止日、未綁卡、已有匯款關聯、同月卡或日期不符的期款會保留原值，不猜測日期也不重複順延。

1. **停寫**：升級前停止 application 與會寫入的 client、腳本或 MCP 呼叫，避免舊版在升級期間寫入舊規則日期。啟動時照常先建立 pre-migration verified backup，migration 在單一交易內執行，失敗會整批回滾並中止啟動。
2. **核對**：升級後以 `sqlite3` 列出仍不符新規則的跨月卡未繳期款，這些是卡片設定在刷卡後改過，或曾手動調整過日期的資料，需逐筆對照銀行帳單後人工處理：

   ```bash
   sqlite3 -header -column /app/data/MyExpenses.db "
   WITH base AS (
     SELECT p.Id, p.InstallmentId, p.Period, p.Amount, p.DueDate, i.PurchaseDate, c.StatementDay, c.DueDay,
            date(substr(i.PurchaseDate, 1, 8) || '01', '+' || (
              (CASE WHEN CAST(substr(i.PurchaseDate, 9, 2) AS INTEGER) > c.StatementDay THEN 1 ELSE 0 END)
              + 1 + p.Period - 1) || ' months') AS DueMonth
     FROM InstallmentPayments p
     JOIN Installments i ON i.Id = p.InstallmentId
     JOIN CreditCards c ON c.Id = i.CardId
     WHERE p.IsPaid = 0 AND p.DueDate IS NOT NULL AND c.DueDay < c.StatementDay)
   SELECT Id, InstallmentId, Period, Amount, PurchaseDate, StatementDay, DueDay, DueDate,
          date(DueMonth, '+' || (min(DueDay, CAST(strftime('%d', date(DueMonth, '+1 months', '-1 days')) AS INTEGER)) - 1) || ' days') AS ExpectedDueDate
   FROM base WHERE DueDate <> ExpectedDueDate ORDER BY InstallmentId, Period;"
   ```

   同時確認信用卡交易頁的未繳總額與升級前相同、各月明細可查到，且有匯款結清的月份仍顯示原匯款。
3. **回復**：`Down` 刻意不做任何反向調整，不能對全表減一個月。若需回退，停寫後以上方 `scripts/restore-sqlite.sh` 還原升級前的 verified backup，並搭配舊版 image；若升級後已有新增異動，先保存並核對差異再還原。

## 開發與驗證

本機開發需要 .NET 10 SDK、Node.js 24 與 OpenSSL。Backend 必須使用 Vite proxy 預期的 `5000` port：

```bash
cd backend/MyExpenses.Api
export Bootstrap__Secret="$(openssl rand -hex 32)"
dotnet run --urls http://localhost:5000
```

另一個 terminal 啟動 frontend：

```bash
cd frontend
npm ci
npm run dev
```

開啟 `http://localhost:5173`。執行核心驗證：

```bash
dotnet test backend/MyExpenses.Api.Tests/MyExpenses.Api.Tests.csproj

npm --prefix frontend ci
npm --prefix frontend run typecheck
npm --prefix frontend test
npm --prefix frontend run build

uv sync --project browser-tests
uv run --directory browser-tests --project . playwright install firefox
npm --prefix frontend run test:e2e

sh scripts/test-deployment-config.sh
sh scripts/test-smoke-deployment.sh
```

完整部署 smoke test 可執行 `scripts/smoke-deployment.sh local`、`lan` 或 `remote`；已有 images 時可設定 `SMOKE_SKIP_BUILD=1`。
