# KiteDocEditor（AI 文件修改工具）

個人用文件修改工具：用文字指令請 AI 提出變更，逐處看 diff 確認後才寫回檔案。
完整需求與定案見 `docs/規劃書.md`。

## 目前進度：階段二（本機驗證完成，待 RD-04 實機）

- ✅ 存取密碼：PBKDF2 雜湊、首次設定引導、登入限速、HttpOnly＋SameSite=Strict cookie
- ✅ HTTPS：Kestrel 直接掛憑證；未設憑證只綁 localhost，不默默對內網開 HTTP
- ✅ 檔案瀏覽：設定允許根目錄（正式 D:\、E:\）、子目錄瀏覽、文字檔白名單、最近開啟
- ✅ 路徑防護：正規化檢查、逐層 reparse point（junction/symlink）阻擋、排除工具與備份目錄
- ✅ LLM share 整合：模型選擇清單（GET /models）、結構化提案、編輯規則提示詞
- ✅ 提案嚴格驗證：未知欄位/Type 白名單/長度上限、模型不得指定路徑
- ✅ 重複目標候選選擇（可選單一處或「全部套用」）、相同提案自動合併、
  previewHash（HMAC）綁定預覽與寫回
- ✅ 寫回安全：Big5 例外回退拒寫、編碼不確定禁止寫入、混合換行拒寫、
  每檔鎖＋暫存檔＋File.Replace 原子替換、備份路徑雜湊隔離每檔 20 份
- ⚠️ 真實 LLM share 未驗證（等 Gavin 填入金鑰）；手機憑證信任行為未驗證

核心原則：**AI 只能提案，不能直接寫檔。** 提案是結構化資料，
由本程式嚴格驗證、定位後產生 diff，使用者逐處確認並預覽，
才由 TextFileService 原子寫回。

## 畫面操作

- 提案/diff 是可拖移的浮動面板，蓋在本文上（最高約 45vh，手機約 50vh，
  面板自己內部捲動）。本文不縮小、不捲動，捲到哪就停在哪；
  提案出現時不自動切換閱讀/原始碼模式，只有按每處提案的
  「跳到變更處」才切到原始碼模式並捲到對應顏色標記。
  面板標題列可拖移（滑鼠/觸控），位置記在瀏覽器 localStorage，
  下次出現維持原位；右上角「收合」可縮成只剩標題列。
  diff 預覽在面板內切換顯示，可回到提案清單。
- 每處提案的新內容可在面板內直接修改（標示「已手動修改」），
  不必重新下指令；刪除型提案沒有新內容、不可編輯，
  定位失敗的提案也不可編輯，候選位置未選的提案可先改文字。
  後端只接受改已接受 add/replace 提案的 newText（長度上限、
  不可為空、換行正規化），目標位置與類型仍以伺服器提案為準，
  previewHash 綁定含修改後文字。
- 「確認寫回檔案」一鍵完成：不用先手動預覽，程式內部自動
  預覽取得 previewHash 再套用；勾選或編輯後直接按確認亦可。
  「預覽 diff」按鈕保留，想仔細檢視時再按。
- 目標原文出現多次時，提案下方列出候選位置單選：可選其中一處，
  或選第一項「全部 N 處都套用」一次改完（原始碼標記與 diff 會顯示全部處）。
  AI 為同一文字逐處開的相同提案會先合併成一筆（理由欄註明合併筆數），
  不必逐筆選位置。不同提案範圍重疊（例如一筆全套用涵蓋另一筆）會擋下寫回，
  訊息會指出哪兩筆重疊，取消勾選其中一筆即可。
- 指令在提案待確認期間保留在輸入框、送出鈕停用（避免重複送出）；
  取消提案後文字還在、送出鈕恢復，改幾個字就能重送；
  確認寫回成功後才清空輸入框。送出失敗保留文字方便重送。
- 左側欄（檔案瀏覽、最近開啟、AI 設定、修改密碼）可用 header 的
  「檔案欄」整體隱藏/開啟，隱藏後文件區變寬，區塊不做獨立收合。
  狀態記在瀏覽器 localStorage，重新整理後維持；
  手機寬度第一次使用側欄預設收起。手機側欄開啟時全屏佔滿
  （文件區與指令輸入列隱藏，頂欄保留可關閉），選檔案開啟成功後
  自動收起回到文件；桌機維持側欄與文件並排。
- 多檔案頁籤：頁籤列在右側文件區頂部（左側欄純粹選單，右邊切換/
  編輯/顯示檔案內容），最多同時開 4 個檔案、一次編輯一個；
  檔名小字（0.85rem）＋關閉鈕，目前頁籤底色＋粗體，超長檔名省略號、
  tooltip 顯示完整路徑，手機頁籤列可左右捲動。開已開啟的檔案切到該
  頁籤不重複開；開第 5 個提示先關閉一個，不自動擠掉。切換保留各
  頁籤的閱讀/原始碼模式、捲動位置與摺疊狀態（頁籤快取檔案資料，
  外部變更用重新載入看最新內容）。編輯中有未儲存修改時切換/關閉
  頁籤先自動儲存（含備份），失敗停在原頁籤提示；AI 提案待確認期間
  不能切頁籤、開新檔案或關目前頁籤，先確認寫回或取消提案。
  頁籤清單記在 localStorage，重開/重新整理還原並重新讀取最新內容，
  讀不到的檔案跳過提示；不還原未儲存編輯與提案，登出不清清單。
- 檔名顯示：頂欄只顯示檔名本體（不顯示整條路徑），固定最大寬度、
  單行省略號截斷；最近開啟以檔名為主、上一層資料夾小字輔助分辨同名檔。
  檔案瀏覽清單與路徑列有 tooltip 顯示完整名稱/路徑，最近開啟顯示完整路徑
  （工具列按鈕不顯示 tooltip）。
- 檔案資訊列：編碼/換行正常時不顯示、不佔文件高度；有問題才在
  文件區上方出現緊湊警告列（小字淡黃底），狀態列同步顯示一次，
  警告常駐到問題解決。編碼不確定時警告列附確認選單，確認後消失；
  混合換行顯示無法寫入警告，需先統一換行。
- 原始碼模式可直接編輯：工具列「編輯」把文件區切成全文字編輯區，
  「儲存」走與 AI 寫回相同的安全路徑（寫入前備份每檔 20 份、
  外部修改偵測、原子替換、編碼與換行保留；Big5 表示不了的字元、
  混合換行、編碼未確認都會拒絕儲存且原檔不動），「取消」不寫入。
  AI 提案待確認期間編輯鈕停用，請先確認或取消提案；
  有未儲存修改時切換模式/登出會跳確認提醒；切換/關閉頁籤改為自動儲存。
- 自動換行：工具列「自動換行」勾選框，閱讀與原始碼模式各自
  記住（localStorage 分開存，預設都開啟），切換模式時顯示該
  模式的狀態。原始碼關閉時長行不折、水平捲動，編輯區跟隨
  原始碼設定；閱讀模式關閉時 code 區塊與表格不折行、水平捲動，
  段落維持正常排版。
- 閱讀模式摺疊段落：每個標題左側有箭頭（▾/▸），點標題或箭頭
  摺疊/展開該標題底下內容（到下一個同級或更高級標題為止），
  巢狀標題各自摺疊，摺疊時標題後提示約藏了多少字。工具列的
  全部摺疊/展開合併成一顆按鈕（只在閱讀模式且文件有標題時顯示）：
  全部已摺疊時顯示「全部展開」，否則顯示「全部摺疊」。
  預設全部展開；摺疊狀態不跨檔案記住，同檔案切換模式或
  重新載入（寫回/儲存後）盡量保留。沒有標題的文件不顯示摺疊控制。
- 文件重新載入：工具列「重新載入」重讀目前檔案最新內容
  （外部修改後用），保留目前模式、捲動位置與摺疊狀態。
  AI 提案待確認期間停用，請先確認或取消提案；
  編輯中有未儲存修改時先跳確認；檔案被外部刪除/改名時
  顯示錯誤並保留目前畫面內容。
- 工具列圖示化：桌機圖示＋完整文字；手機（≤800px）只顯示圖示，
  觸控目標至少 40px 高，不顯示 tooltip。閱讀/原始碼合併成一顆
  模式按鈕，顯示目前模式、點擊切換到另一模式。
- 修改密碼：左側欄「修改密碼」區，輸入目前密碼與新密碼（至少 8 字元、
  兩次一致）。修改成功後其他裝置的登入失效，目前裝置保持登入；
  目前密碼錯誤會被拒絕且不變更（並計入登入限速）。

## 架構與資料流向

```
瀏覽器（wwwroot/ 原生 HTML/CSS/JS）
   │  fetch JSON（cookie 驗證＋CSRF 來源檢查）
   ▼
ASP.NET Core Minimal API（Program.cs 路由＋驗證中介軟體）
   ├─ AuthService：密碼雜湊、session、登入限速
   ├─ PathGuard：根目錄瀏覽與路徑防護
   ├─ LlmService：LLM share 呼叫（/models、/chat/completions）
   ├─ ProposalService：提案嚴格驗證、定位、套用
   ├─ DiffService：行級 diff（Myers 演算法，自行實作）
   └─ TextFileService：讀寫、編碼/換行保留、備份、原子替換
   ▼
D:\、E:\ 文字檔（設定 AllowedRoots）＋ backups/（備份）
```

## 檔案清單

| 檔案 | 用途 |
|---|---|
| `Program.cs` | 程式進入點、API 路由、驗證/CSRF 中介軟體、HTTPS 設定 |
| `AppSettings.cs` | 本機設定 settings.local.json 讀寫、環境變數覆寫 |
| `AuthService.cs` | PBKDF2 密碼雜湊、session、登入限速 |
| `PathGuard.cs` | 允許根目錄、瀏覽、路徑穿越與 junction/symlink 防護 |
| `LlmService.cs` | LLM share 呼叫、系統提示詞（編輯規則） |
| `MockLlm.cs` | 本機測試假 LLM（Base URL 設 mock:// 才啟用，正式勿用） |
| `ProposalService.cs` | 提案嚴格驗證、定位（原文＋上下文＋候選）、套用 |
| `DiffService.cs` | 行級 diff（Myers 演算法） |
| `TextFileService.cs` | 讀寫、編碼偵測、備份、原子替換、外部修改偵測 |
| `Models.cs` | 資料模型 |
| `wwwroot/` | 前端（登入、瀏覽、設定、提案流程、顏色標記、diff） |
| `settings.example.json` | 設定範本（複製為 settings.local.json 後修改） |
| `docs/規劃書.md` | 需求、定案、複審 P1 驗收清單 |

每個 `.cs` 檔開頭都有中文說明，C# 特有寫法在註解中對照 VB.NET 概念。

## 想改某功能，去哪個檔案？

| 想改的東西 | 去哪裡 |
|---|---|
| 允許根目錄／連接埠／憑證 | `settings.local.json`（見下） |
| 允許的副檔名 | `PathGuard.cs` 的 `AllowedExtensions` |
| AI 編輯規則提示詞 | `LlmService.cs` 的 `SystemPrompt` |
| 提案驗證上限 | `ProposalService.cs` 開頭常數 |
| 備份保留份數 | `TextFileService.cs` 的 `BackupKeepCount`（20） |
| 登入限速／session 效期 | `AuthService.cs` 開頭常數 |
| 畫面版面與顏色 | `wwwroot/index.html`、`wwwroot/style.css` |
| 提案互動流程 | `wwwroot/app.js` |

## 設定（settings.local.json）

第一次啟動若無設定檔，用預設值（根目錄 D:\、E:\，只綁 localhost）。
把 `settings.example.json` 複製為 `settings.local.json` 後修改；
此檔含密碼雜湊與（可選）金鑰，已被 .gitignore 排除，**不要進版控、不要外傳**。

| 欄位 | 說明 |
|---|---|
| `AllowedRoots` | 允許瀏覽的根目錄，例如 `["D:\\", "E:\\"]` |
| `BackupDir` | 備份資料夾（相對路徑以程式目錄為基準） |
| `PasswordHash` | 存取密碼雜湊，首次開啟網頁設定時自動寫入，勿手改 |
| `LlmBaseUrl` | LLM share 位址，預設 `https://llm-share.duotify.com/v1` |
| `LlmModel` | 目前模型，預設 `nemotron-3-super`（NVIDIA，非紅供應鏈候選，價格低），也可在網頁切換 |
| `LlmApiKey` | 金鑰（可選；建議改用環境變數 `LLM_SHARE_API_KEY`） |
| `CertPath` / `CertPassword` | HTTPS 憑證 .pfx 路徑與密碼，設定後對內網開放 HTTPS |
| `HttpsPort` | HTTPS 連接埠，預設 5443 |
| `AllowHttpOnLan` | HTTP 例外模式（明文），預設 false，見下方風險說明 |
| `HttpPort` | HTTP 連接埠，預設 5080（只綁 localhost 時用） |

環境變數覆寫：`KITE_DOC_EDITOR_SETTINGS`（設定檔路徑）、
`KITE_DOC_EDITOR_URLS`（監聽位址，開發測試用）、
`LLM_SHARE_API_KEY`、`LLM_SHARE_BASE_URL`。

金鑰填法二選一：① 網頁「AI 設定」區貼上儲存（寫入本機設定，只寫不顯示）；
② 設定環境變數 `LLM_SHARE_API_KEY` 後啟動。程式不記錄、不回傳金鑰值。

## HTTPS 憑證（私有 CA，一次性信任）

目標：手機經 SSL VPN 連 `https://RD-04:5443` 不跳警告。
作法：自建私有 CA 簽一張伺服器憑證，CA 憑證在電腦與手機各安裝信任一次。

在 RD-04 上用 PowerShell 產生（需 OpenSSL，或用 .NET 內建指令產生自簽後再匯出）：

```powershell
# 1. 產生私有 CA
openssl req -x509 -newkey rsa:2048 -keyout ca-key.pem -out ca.pem -days 3650 -nodes -subj "/CN=KiteDocEditor CA"
# 2. 產生伺服器憑證請求（SAN 換成 RD-04 的主機名稱與內網 IP）
openssl req -newkey rsa:2048 -keyout server-key.pem -out server.csr -nodes -subj "/CN=RD-04"
# 3. 用 CA 簽發（san.cnf 內容：subjectAltName=DNS:RD-04,IP:<RD-04內網IP>）
openssl x509 -req -in server.csr -CA ca.pem -CAkey ca-key.pem -CAcreateserial -out server.pem -days 825 -extfile san.cnf
# 4. 打包成 Kestrel 用的 .pfx（密碼自定，填入設定 CertPassword）
openssl pkcs12 -export -out server.pfx -inkey server-key.pem -in server.pem
```

設定 `CertPath` 指向 server.pfx、`CertPassword` 填打包密碼，重啟後即走 HTTPS。
信任安裝：Windows 把 ca.pem 匯入「受信任的根憑證授權單位」；
Android 設定 → 安全性 → 加密與憑證 → 安裝 CA 憑證，選 ca.pem。
（Android 使用者 CA 信任行為依版本與裝置政策而異，需實機驗證；
CA 私鑰 ca-key.pem 請妥善保管，不要放在工具目錄或分享出去。）

### HTTP 例外模式（測不通 HTTPS 才用）

`AllowHttpOnLan: true` 後對內網開放 HTTP。**剩餘風險**：密碼、cookie、
文件內容在內網同網段為明文，可能被竊聽或重放；登入後等於 D/E 碟寫入權。
啟用前務必用 Windows 防火牆把該連接埠的來源限制在最少必要範圍
（例如只允許 SSL VPN 網段），並確認符合公司政策。

## 本機執行（開發測試）

需求：.NET SDK 10（LTS）。

```powershell
cd <專案路徑>\kite-doc-editor
dotnet run
# 瀏覽器開 http://localhost:5080，第一次會引導設定存取密碼
```

沒有真實金鑰想先試流程：`$env:LLM_SHARE_BASE_URL="mock://local"`、
`$env:LLM_SHARE_API_KEY="test"` 後啟動，AI 設定區會顯示 mock 位址，
提案為寫死的示範內容（對應 sample/範例文件.md）。正式使用務必移除。

## Windows 發佈與 RD-04 部署

在裝有 .NET SDK 的 Windows 電腦上，於專案根目錄執行：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:OutputType=WinExe
```

- `-p:OutputType=WinExe`：發佈版 exe 不顯示終端機視窗，排程啟動完全隱藏；要看啟動 log 請用 `dotnet run`。日常更新直接跑 repo 的 `update.ps1` 即可。

- 產出在 `bin\Release\net10.0\win-x64\publish\KiteDocEditor.exe`
- `--self-contained` 表示 exe 內含 .NET 執行環境，RD-04 不需另外安裝 .NET
- 部署：把 `KiteDocEditor.exe`、`wwwroot\` 資料夾、`settings.local.json`
  （先照範本改好根目錄與憑證路徑）一起複製到 RD-04 固定資料夾
- 雙擊 exe 啟動；開機自動啟動可用工作排程器（登入時執行）或捷徑放啟動資料夾
- 防火牆：允許該 exe 或 HTTPS 連接埠（5443）入站，來源盡量限縮
- 手機經 SSL VPN 連 `https://RD-04:5443`（名稱解析不到就用內網 IP，
  但憑證 SAN 要含該 IP）

## 相依套件與供應鏈

| 套件 | 用途 | 來源 |
|---|---|---|
| Markdig | Markdown 轉 HTML | 作者 Alexandre Mutel（法國），BSD-2，已查證非紅 |
| （.NET 10 內含）System.Text.Encoding.CodePages | Big5 等傳統編碼 | 微軟官方，框架內含 |

diff 自行實作，前端不用框架，相依維持最小。

## 已知限制

- 真實 LLM share 尚未驗證（等金鑰填入後實測模型回傳格式與提案品質）。
- 手機 CA 憑證信任行為未驗證（依 Android 版本與裝置政策）。
- 提案組與 session 存記憶體，服務重啟後需重新登入、重新產生提案。
- 原子替換（File.Replace）會換掉檔案身分：Windows ACL/擁有者可能變為
  執行服務帳號的預設繼承；一般個人文件無影響，特殊權限檔案請留意。
- 原子替換前外部程式並發修改的極短競態窗口仍存在（已接受，見規劃書）。
- 編碼偵測：UTF-8/Big5 雙重有效需人工確認；其他傳統編碼（如 GBK）不支援，
  會被判為無法辨識而拒開。
- 混合換行檔案拒絕寫入，需先統一換行。
- 文件送 AI 上限 200,000 字元。
