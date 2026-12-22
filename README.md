# KiteDocEditor（AI 文件修改工具）

個人用文件修改工具：用文字指令請 AI 提出變更，逐處看 diff 確認後才寫回檔案。
完整需求與定案見規劃書（`~/workspace/your_files/ai-doc-editor/AI文件修改工具規劃書.md`）。

## 目前進度：階段一 PoC

- ✅ 本機測試 Markdown 的唯讀顯示（閱讀模式＋原始碼模式）
- ✅ 示範變更提案（後端寫死，模擬 AI 回傳）：新增／修改／刪除／錯字修正各一處
- ✅ 兩處以上先跳提醒（分列指定變更與連帶影響）
- ✅ 顏色標記、diff 預覽、逐處接受／拒絕、錯字修正一鍵全拒
- ✅ 確認後寫回；寫入前備份（每檔保留最近 20 份）
- ✅ 外部修改偵測（開啟後檔案被改過就拒絕寫入）
- ✅ 編碼保留（UTF-8／UTF-8 BOM／Big5／UTF-16）與換行保留（CRLF／LF）
- ❌ 尚未接 AI／LLM share（階段二）
- ❌ 尚未開放 D、E 碟與存取密碼（階段二；目前只讀寫 `sample/`、只綁 localhost）

## 架構與資料流向

```
瀏覽器（wwwroot/ 原生 HTML/CSS/JS）
   │  fetch JSON
   ▼
ASP.NET Core Minimal API（Program.cs 路由）
   ├─ ProposalService：提案產生（階段一示範資料）／定位驗證／套用
   ├─ DiffService：行級 diff（Myers 演算法，自行實作）
   └─ TextFileService：讀寫檔案、編碼與換行保留、備份、外部修改偵測
   ▼
sample/*.md（階段一）→ D:\、E:\（階段二）
```

核心原則：**AI 只能提案，不能直接寫檔。** 提案是結構化資料
（類型、目標原文、周邊上下文、新內容），由本程式驗證定位後產生 diff，
使用者逐處確認，才由 TextFileService 寫回。階段二接 LLM share 時，
只需要把 `ProposalService.CreateDemoProposals()` 換成呼叫 API 並解析回傳，
定位、diff、寫回邏輯都不用改。

## 檔案清單

| 檔案 | 用途 |
|---|---|
| `Program.cs` | 程式進入點與 API 路由（Minimal API） |
| `Models.cs` | 資料模型：變更提案、檔案資訊、API 請求 |
| `ProposalService.cs` | 示範提案、定位驗證（原文＋上下文）、套用變更 |
| `DiffService.cs` | 行級 diff（Myers 演算法） |
| `TextFileService.cs` | 檔案讀寫、編碼偵測、備份、外部修改偵測 |
| `wwwroot/index.html` | 主畫面結構 |
| `wwwroot/app.js` | 前端邏輯（提案流程、顏色標記、diff 顯示） |
| `wwwroot/style.css` | 樣式（新增綠／刪除紅／修改黃／錯字紫） |
| `sample/範例文件.md` | 階段一測試文件（含錯字與重複段落範例） |
| `sample-original/範例文件.md` | 範例文件原始副本，還原用 |
| `backups/` | 寫入前備份（自動產生，每檔保留最近 20 份） |

每個 `.cs` 檔開頭都有中文說明，C# 特有寫法（lambda、record、屬性、
async/await、LINQ 等）在註解中對照了 VB.NET 概念，邊看邊學。

## 想改某功能，去哪個檔案？

| 想改的東西 | 去哪裡 |
|---|---|
| 示範提案內容 | `ProposalService.cs` 的 `CreateDemoProposals()` |
| 提案定位規則（上下文比對） | `ProposalService.cs` 的 `Locate()` |
| 備份保留份數 | `TextFileService.cs` 的 `CreateBackup()`（目前 20） |
| 允許的副檔名／檔案範圍 | `TextFileService.cs` 開頭的 `AllowedExtensions` 與 `SampleDir` |
| 監聽位址／連接埠 | `Program.cs` 的 `urls`，或環境變數 `KITE_DOC_EDITOR_URLS` |
| 畫面版面與顏色 | `wwwroot/index.html`、`wwwroot/style.css` |
| 提案互動流程 | `wwwroot/app.js` |
| 新增 API 路由 | `Program.cs` 加一行 `app.MapGet/MapPost` |

## 本機執行（開發測試）

需求：.NET SDK 10（LTS）。

```powershell
# 工作目錄切到專案根目錄（KiteDocEditor.csproj 所在處）
cd <專案路徑>\kite-doc-editor
dotnet run
```

啟動後瀏覽器開 <http://localhost:5080>。
（在晴空的 Linux 虛擬電腦上，dotnet 在 `~/workspace/tools/dotnet/dotnet`，
指令為 `~/workspace/tools/dotnet/dotnet run`，工作目錄同上。）

還原範例文件到初始狀態：

```powershell
Copy-Item sample-original\範例文件.md sample\範例文件.md -Force
```

## Windows 發佈單一 exe（階段二在 RD-04 用）

在裝有 .NET SDK 的 Windows 電腦上，於專案根目錄執行：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

- 產出在 `bin\Release\net10.0\win-x64\publish\KiteDocEditor.exe`
- `--self-contained` 表示 exe 內含 .NET 執行環境，RD-04 不需另外安裝 .NET
- 部署時把 `KiteDocEditor.exe` 與 `wwwroot\` 資料夾一起複製過去
  （靜態檔案不包進單一 exe）；`sample\` 階段二改讀 D、E 碟後不需要
- 讓手機經 VPN 連入：設定環境變數 `KITE_DOC_EDITOR_URLS=http://0.0.0.0:5080`
  後再啟動，並在 Windows 防火牆允許該連接埠（階段二配合存取密碼一起做）

## 相依套件與供應鏈

| 套件 | 用途 | 來源 |
|---|---|---|
| Markdig | Markdown 轉 HTML | 作者 Alexandre Mutel（法國），BSD-2，已查證非紅 |
| （.NET 10 內含）System.Text.Encoding.CodePages | Big5 等傳統編碼支援 | 微軟官方，框架內含不需另外下載 |

diff 自行實作，前端不用框架，相依維持最小。

## 已知限制（階段一）

- 只讀寫 `sample/` 內的 `.md`／`.txt`，只綁 localhost，無存取密碼。
- 提案為寫死示範資料，與範例文件內容綁定；換一份文件多數提案會定位失敗
  （這是刻意的，用來驗證定位失敗的處理）。
- 混合換行（CRLF 與 LF 混雜）的檔案，寫回時統一為 CRLF。
- 編碼偵測：無 BOM 且非合法 UTF-8 的檔案一律視為 Big5。
- 提案組存在伺服器記憶體，服務重啟後失效，需重新產生提案。
