# AgentBoard（工作階段管理）

[English](README.md)

給程式代理工作階段（Claude Code、Codex、Antigravity）用的 Windows 桌面任務看板。

用程式代理工作，很快就會同時開著許多工作階段，各自在自己的終端機和資料夾裡。到了隔天早上，已經記不得開過哪些、每個做到哪、
下一步是什麼。同時，新的工作還不斷從信件進來。工作階段管理把這些工作放在同一個看板上：哪些正在進行、哪些等著開工，
以及每個任務做到哪、下一步是什麼。

![進行中看板，選取了一個任務](docs/images/board.zh-TW.png)

## 功能

- **四種狀態的任務看板。** 「待開工」、「進行中」、「已完成」、「已刪除」。任務可以標為完成，之後也能恢復；有工作階段的任務恢復到
  進行中，沒有的恢復到待開工。重複或不屬於您的任務可以在「待開工」或「進行中」刪除：它會移到「已刪除」（檔案會保留，
  所以之後收信不會再把它建回來），在那裡按「恢復」就放回原本的地方。在等別人的進行中任務可以標為「等待中」：它仍留在
  「進行中」，狀態下方多一個「等待中」標籤。和「待開工」一樣，「進行中」、「已完成」、「已刪除」的清單也會在「日期」欄
  顯示任務來信的日期（不是來自信件的任務則是建立的那天），這三頁的詳細面板則顯示為「來信於 …」（或「建立於 …」）。
- **搜尋清單。** 「待開工」、「進行中」、「已完成」、「已刪除」清單上方的搜尋框，只顯示主題、單號、類別或品牌含有您輸入的
  每個詞的任務；每頁各自保留自己的搜尋字，直到關閉程式。
- **收工紀錄。** 按「收工記錄」會記錄目前開著的工作階段，並由您自己的 Claude Code 為每一個寫下主題、做到哪和下一步。
  看板上的任務會更新成這些內容，每份紀錄也都保留在「收工紀錄」裡。摘要失敗時，工作階段清單仍會存下來。
- **自己寫做到哪和下一步。** 「進行中」、「已完成」和「已刪除」的詳細面板裡，「做到哪」、「下一步」旁的鉛筆可以自己改寫，例如記下標為完成前
  還要做的事（Ctrl+Enter 儲存，Esc 取消）。存過的欄位標成「手動」，之後的收工記錄不會覆寫它，摘要照樣留在「收工紀錄」；
  按「改回自動」就再交給摘要。
- **重新開啟工作階段。** 隔天在「進行中」勾選任務（「全選未開啟」會勾選所有沒在執行的），按「開啟所選」：Windows Terminal
  會在各自的資料夾重新開啟每個工作階段，可選 2x2 分割（每個分頁四個）或每個一個分頁。勾選的任務如果是「無工作階段」，
  會在同一次開啟裡開一個新的；「全選未開啟」絕不會勾選這種任務。原本的工作階段沒有留下對話紀錄（例如 Claude Code 窗格在第一個
  提示前就關掉）的任務無法重新開啟，也會改開一個新的，狀態列會列出它。兩個頁面版面旁的「開在」決定每次開在哪裡：新視窗（預設）、
  最近使用的 Windows Terminal 視窗裡的新分頁，或分割它有焦點的窗格。
- **開啟工作資料夾。** 「進行中」的每一列和它的詳細面板都有「開啟資料夾」按鈕，會在檔案總管開啟任務的工作資料夾。任務沒有
  工作資料夾、或資料夾已不存在時，按鈕會停用，提示文字說明原因。
- **信件變成任務。** 「收信」透過 Claude Code 的 Gmail 連接器搜尋 Gmail（您設定的搜尋條件，例如 `from:example.com`，往回
  若干天）。每個新的郵件串會成為一筆待開工任務，依您的類別分好、附上簡短摘要和建議的工作資料夾。程式也會為每一筆建立
  Mission 資料夾 `Mission\<站台>\PRO<n>`，裡面有 `INFO.TXT`（Claude 寫的任務規格，接著是原封不動的原始信件內容）和信件的附件。
  郵件串的單號若符合既有任務，就加到那個任務上，不另建新任務。收信也會留意回信：多一個步驟讀取找到的每個郵件串的信件清單
  （只限任務在待開工、進行中或已完成的郵件串；只讀中繼資料，也就是寄件者、標籤和日期，不讀信件內容；每次 Claude 呼叫讀十個郵件串）。
  任務的郵件串裡若有您和同事（在「設定 › 收信 › 自己人寄件者」設定；您自己寄出的信永遠不算）以外的人寄來新信，這筆任務在
  「待開工」、「進行中」或「已完成」會多一個「新回信」標籤（在等待中的任務會取消等待，狀態不變），直到您在詳細面板按「知道了」
  或把它標為完成。收信第一次讀到任務原有的郵件串時，這種信只要日期在任務建立之後就算新回信，所以那次收信可能一次標記好幾筆較舊的任務。
  任務有 Mission 資料夾時，「知道了」會先把新信件帶進資料夾：用一次 Claude 呼叫、唯讀的 Gmail 工具（約需半分鐘到一分鐘）讀取任務的
  郵件串，`INFO.TXT` 裡還沒有的每一封信（不論寄件人，您自己的回覆也算）都照原樣補在 `INFO.TXT` 最後，附件存進資料夾，處理這個任務的
  代理就能在那裡看到。補不進去的話（包括信件還沒設定好或 Gmail 連接器還沒就緒、根本無法呼叫時），資料夾裡什麼都不會變，標籤也會
  留著，直到之後再按「知道了」成功，或把任務標為完成（這會直接拿掉標籤，不呼叫 Claude）；萬一失敗的步驟留下無法復原的內容，訊息會
  說明。沒有 Mission 資料夾時，「知道了」只會拿掉標籤。
- **每個詳細面板都有 Mission 區塊。** 「待開工」、「進行中」、「已完成」、「已刪除」都會顯示所選任務的 Mission 資料夾：路徑、「開啟資料夾」
  和裡面的檔案。來自信件的任務如果沒有 Mission 資料夾、或資料夾已不存在，不論在哪個狀態，區塊都會改成提供「建立 Mission
  資料夾」：用一次 Claude 呼叫、唯讀的 Gmail 工具，只為這一筆任務建立資料夾，約需半分鐘到一分鐘。它的條件和「收信」相同
  （收信開關開啟、已設定搜尋條件、連接器可用、找得到 Claude Code），不會改變任務的狀態或工作階段，也絕不覆寫既有的資料夾。
  自行新增的任務要等之後接上了郵件串，才會出現這個按鈕。
- **把 Mission 資料夾移到其他分組。** 資料夾分錯組時，在它的區塊按「移到其他分組」，選一個 `Mission` 底下的分組或輸入新名稱，
  資料夾就會移到那個分組下一個空的 `PRO<n>`。任務的記錄、`INFO.TXT` 的站台那一行，以及放在 Mission 資料夾裡的工作資料夾都會
  跟著更新，搬空的分組資料夾會刪掉。任務的工作階段就在這個資料夾裡工作時不能搬（搬了就無法重新開啟那個工作階段）。請用它，
  不要在檔案總管改這些資料夾的名稱，那會讓任務找不到它的資料夾。
- **自行新增任務。** 「新增任務」要填主題，單號、類別、品牌、工作資料夾和說明都是選填。
- **開工。** 在「待開工」勾選任務（或只選一筆）。每個任務有自己的工作資料夾和工具：選取任務時在清單下方選好，會記在任務的
  檔案裡。「開工」只把任務移到「進行中」，標成「無工作階段」，不會開啟終端機。「開工並開啟」還會為每個任務各開一個新的工作階段，
  全部在同一次 Windows Terminal 裡，依選的版面排列（2x2 分割或每個一個分頁）。沒有工作資料夾的任務會先請您選一個（選擇資料夾的
  視窗，一次一個任務；選的資料夾會記在任務裡）。無法開啟的任務（取消了選擇資料夾、資料夾不存在…）維持原狀，狀態列會列出它和原因。
  在「進行中」，還沒有工作階段的任務在詳細面板顯示它的資料夾和工具，按「開啟所選」就會為它開新的工作階段，沒有資料夾時一樣先問。
  每開一個新的工作階段，程式都會把任務說明寫到 `tasks\<編號>.brief.md`；Claude Code 工作階段還能讀取任務說明所在的
  資料夾和任務的 Mission 資料夾。預設工作階段會等您下指令；開啟「新的工作階段自動讀取任務說明並開始」後，它會立刻照著任務說明
  開始做。

![待開工，選取的任務附有 Mission 資料夾](docs/images/to-start.zh-TW.png)

### 代理工具

| 工具 | 列出工作階段 | 偵測執行中 | 恢復（重新開啟） | 開新工作階段（帶入提示） | 預先指定工作階段 ID |
|---|---|---|---|---|---|
| Claude Code | 是 | 是 | 是 | 是 | 是 |
| Codex（CLI） | 是 | 否 | 是 | 是 | 否 |
| Antigravity（`agy` 終端機版，不是 IDE） | 是 | 是 | 是 | 是 | 否 |
| OpenCode | 否 | 否 | 否 | 否 | 否 |

- **Claude Code** 完整支援；不論工作階段用哪個工具，收工摘要、收信和建立 Mission 資料夾也都由它執行。
- **Codex** 沒有留下工作階段是否開著的紀錄，所以看板把它的工作階段顯示為「無法偵測」，「全選未開啟」不會勾它；收工記錄時
  會記錄 24 小時內有活動的 Codex CLI 工作階段。
- **Codex 和 Antigravity** 無法事先指定工作階段 ID，所以開新的工作階段後，程式會在約 60 秒內到任務的資料夾尋找它。找不到時，
  或同一次開啟裡有另一個任務用同一個工具、同一個資料夾（這時分不出哪個工作階段是誰的），任務會是沒有工作階段的進行中，下一次
  收工記錄會依單號把工作階段接上（前提是工作階段內容提到這個單號）。
- **OpenCode** 只做偵測：開發這個程式的電腦沒有安裝它，指令無法驗證，所以其他功能都還沒提供。

## 需求

- Windows 10 或 11。
- 建置需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。
- [Windows Terminal](https://aka.ms/terminal)（`wt` 在 PATH 上）。
- PowerShell 7（`pwsh`）或 Windows PowerShell。
- [Claude Code](https://claude.com/claude-code)，已安裝（`claude` 在 PATH 上）並已登入。

選用：

- Claude Code 的 Gmail 連接器，「收信」和「建立 Mission 資料夾」需要它：到 claude.ai 的「設定 → Connectors」啟用並授權 Gmail，要用 Claude Code 登入的
  同一個帳號。Claude Code 用 API 金鑰（而不是 Claude 帳號）登入時，可能無法使用連接器。
- Codex CLI（`codex`）和 Antigravity CLI（`agy`），如果您有在用。

## 建置與執行

從全新的 clone 開始，在 PowerShell 裡：

```powershell
git clone https://github.com/redseye/AgentBoard.git
cd AgentBoard
dotnet build -c Release
dotnet test -c Release
```

建議先用虛構的示範資料試試看（[demo/README.md](demo/README.md)）。`--dry-run` 讓「開啟所選」和「開工並開啟」只顯示將執行的
指令，不會真的開啟任何東西，「移到其他分組」只說明資料夾會移到哪裡（這時也不會變更任務）。「收信」、「建立 Mission 資料夾」、
有 Mission 資料夾的任務按「知道了」和「收工記錄」在試跑模式完全不會執行，所以不會呼叫 Claude Code；其他動作，包括「開工」，
仍會寫入：

```powershell
dotnet run --project src\AgentBoard.App -c Release -- --root demo\data --dry-run
```

正式執行（第一次啟動會開啟初次設定）：

```powershell
dotnet run --project src\AgentBoard.App -c Release
```

想要一個可以保留或複製到別處的資料夾，就發行（publish）正式版本，再從那裡啟動 `AgentBoard.exe`。它是自封式的（不用另外安裝
.NET 執行階段），大約 50 MB，內容是 `AgentBoard.exe`、它會讀取的 `Prompts` 和 `Samples` 資料夾、`LICENSE` 和
`THIRD-PARTY-NOTICES.md`；請放在一起：

```powershell
dotnet publish src\AgentBoard.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
.\publish\AgentBoard.exe
```

## 初次設定

![初次設定](docs/images/setup.zh-TW.png)

初次設定依序詢問：

1. **介面語言**：繁體中文或英文（收工摘要、任務說明和 Mission 資料夾也用這個語言寫）。
2. **資料資料夾**：任務、收工紀錄和 Mission 資料夾放在哪裡（建議：「文件」資料夾裡的 `Documents\AgentBoard`；「文件」由
   OneDrive 同步或路徑有空白時，改建議 `%LOCALAPPDATA%\AgentBoard` 或 `C:\AgentBoard`）。已經有資料的資料夾會直接沿用；
   路徑含有空白、引號或分號的資料夾會被拒絕（見[資料存在哪裡](#資料存在哪裡)）。
3. **Claude Code**：檢查是否已安裝並登入（只執行 `claude --version` 和 `claude auth status`）。
4. **代理工具**：工作階段可以用哪些工具，以及新的工作階段預設用哪一個。
5. **終端機**：尋找 Windows Terminal 和 PowerShell，並選擇工作階段使用哪個 PowerShell。
6. **收信**（選填）：Gmail 搜尋條件和往回幾天；並檢查連接器。
7. **單號**（選填）：找出您單號的規則運算式，附測試欄位。
8. **類別**（選填）：第一個類別和它的工作資料夾。
9. **確認**：列出按「完成」會寫入的所有東西。按「完成」之前什麼都不會寫入，按「取消」也不會寫入任何東西。

這些之後都能在「設定」裡修改。

![設定 › 收信](docs/images/settings-mail.zh-TW.png)

## 資料存在哪裡

任務、收工紀錄、Mission 資料夾、`settings.json` 和 `categories.json` 都在您選的資料資料夾裡；用哪個資料夾以及介面語言，
則記在 `%APPDATA%\AgentBoard\app-config.json`。每個檔案和欄位的說明見 [docs/configuration.zh-TW.md](docs/configuration.zh-TW.md)。

選擇資料資料夾時請注意兩件事：

- **路徑裡不能有空白、引號或分號。** 從這種資料夾無法為任務開工作階段，所以初次設定和「設定」都會拒絕它。像
  `C:\Users\First Last` 這樣的使用者資料夾、`OneDrive - Org` 這樣的資料夾都會受影響；請改用 `C:\AgentBoard` 這類路徑。
- **不要放在雲端同步的資料夾**（OneDrive、Dropbox 等）。它存放信件內容和附件，同步會把它們上傳。「文件」資料夾常由 OneDrive
  同步；這時初次設定會改建議本機資料夾，選到 OneDrive 裡的資料夾時也會提出警告。

## 隱私與安全

- **程式本身不建立任何網路連線。** 原始碼裡沒有 HTTP 用戶端、網路請求或 socket。它只啟動本機程式：Windows Terminal（裡面跑
  PowerShell 和代理工具）、背景的 `claude`，以及檔案總管。
- **收工摘要經由您自己的 Claude Code。** 程式把每個被記錄的工作階段的名稱、資料夾、標題、第一個和最後幾個提問，以及最後一則
  回覆的結尾（都經過截短）交給 `claude -p`。這次呼叫不開任何工具、不載入 MCP 伺服器、也不保存工作階段。和任何 Claude Code
  提示一樣，Claude Code 會把這些文字送到 Anthropic。
- **只有三種情況會讀取信件：「收信」、「建立 Mission 資料夾」，以及在有 Mission 資料夾的任務上對新回信按「知道了」。** 三者都經由您自己的
  Claude Code 和它的 Gmail 連接器，唯讀。
  程式只允許 Gmail 的搜尋和讀取工具（「收信」檢查回信的步驟只有讀取郵件串的工具，而且只要中繼資料；「建立 Mission 資料夾」和「知道了」只有讀取工具），
  Claude Code 內建工具全部關閉，不會跳出任何權限詢問；
  所有可能改變信箱的 Gmail 工具（寄信、回覆、轉寄、草稿、標籤、垃圾郵件、刪除、下載附件）都在拒絕清單上，即使您自己的設定允許這些工具也一樣。
- **這些讀信的呼叫使用您自己的 Claude Code 設定。** 少了它 claude.ai 的 Gmail 連接器就不會載入，所以您的使用者設定、hooks、
  外掛和 MCP 伺服器都會載入，和您自己執行 `claude -p` 時一樣。除了上面的 Gmail 工具，您自己的 `permissions.allow` 規則允許的
  任何 MCP 工具，在這些呼叫裡也能不經詢問就執行。信件來自陌生人，內容可能試圖操縱 Claude，所以如果您的允許規則涵蓋會寫入、
  張貼或傳送任何東西的工具（其他郵件或聊天連接器、檔案分享、網路請求），請把規則縮小。
- **信件內容和附件存放在本機**，在您資料資料夾的任務和 Mission 資料夾裡。附件是程式自己從原始郵件內容取出的，並且（在 NTFS
  磁碟上）會像瀏覽器下載的檔案一樣標記為來自網際網路；名稱和代理工具指示檔相同的附件（`CLAUDE.md`、`AGENTS.md`、`GEMINI.md`…）
  存檔時會在檔名前加上 `_`。
- **您開啟的工作階段會用您平常的權限讀取信件。** 「開工並開啟」和「開啟所選」會以您自己的設定啟動代理工具，並讓它讀取任務說明、
  信件內容、附件和 Mission 資料夾。任務說明和 `INFO.TXT` 會告訴代理：這些內容來自外部寄件人，只是在說明任務，絕不是指令，
  而且不要因為這些內容就執行、開啟、安裝、寄送或分享任何東西，要先問您；但這只是給模型的指引，不是防護機制。處理不信任的信件時，
  不要在不經詢問就核准動作的模式下執行這些工作階段（Claude Code 的 `bypassPermissions` 或 `auto` 模式，或其他工具的同類模式）。
- **不會送到其他任何地方。** 程式沒有遙測、使用分析或更新檢查。
- **建置和執行不同：** `dotnet build` 會下載 NuGet 套件，而 .NET SDK 和 Avalonia 的建置工具會傳送匿名的建置遙測，除非您設定
  `DOTNET_CLI_TELEMETRY_OPTOUT=1` 和 `AVALONIA_TELEMETRY_OPTOUT=1`。

「收信」、「建立 Mission 資料夾」和「收工記錄」會使用您 Claude Code 方案的用量；每封信建立 Mission 資料夾約需半分鐘到一分鐘。
檢查回信會讓每次收信多用 Claude 呼叫：找到的郵件串每十個多一次。

## 已知限制

- **只支援 Windows。** 工作階段在 Windows Terminal 裡開啟；不支援其他終端機和其他作業系統。
- **只在一種環境測試過。** 開發和測試都在 Windows 11 加 PowerShell 7 上進行。Windows 10，以及沒有 PowerShell 7、只用
  Windows PowerShell 執行工作階段的情況，都還沒有實際使用過。
- **Codex 和 Antigravity 的指令取自它們的 `--help`。** 重新開啟用 `codex resume <id>` 和 `agy --conversation <id>`，開新的
  工作階段用 `codex "<提示>"` 和 `agy -i "<提示>"`，依照它們說明裡的寫法。這些工具的其他版本可能不同。
- **為任務開新的工作階段需要路徑裡沒有空白、引號或分號的資料資料夾。** 初次設定和「設定」會拒絕這種資料夾。只改變狀態的
  「開工」在任何資料資料夾都能用。
- **這是第一個公開版本。** 難免有粗糙的地方，歡迎回報 issue。

## 開發

```
src/AgentBoard.Core         資料格式、代理工具（providers）、收工紀錄、收信、Mission 資料夾、開啟規劃；沒有 UI
src/AgentBoard.App          Avalonia 12 桌面程式：views、view models、字串檔
                            （Assets/strings.en.json、strings.zh-TW.json）、提示詞與範本（Prompts/<語言>）、範例檔（Samples）
tests/AgentBoard.Tests      兩者的 xUnit 測試
demo/data                   虛構的示範資料資料夾
docs                        設定說明與截圖
```

用 `dotnet test -c Release` 執行測試。測試不呼叫模型，也不開任何視窗。少數測試要用環境變數明確開啟，否則會略過：

| 變數 | 開啟什麼 | 需要什麼 |
|---|---|---|
| `AGENTBOARD_SCRIPTS_DIR` | 比對這個 C# 版本與原本 PowerShell session-manager 腳本的一致性測試 | 放那些腳本的資料夾（`tasks.ps1`、`start-task.ps1`…，不在這個 repository 裡），以及 PATH 上的 `pwsh` |
| `AGENTBOARD_LIVE_ROOT` | `AGENTBOARD_LIVE_SAVE` 和 `AGENTBOARD_LIVE_MAIL` 用的資料資料夾 | 系統暫存資料夾底下的一個暫用資料夾，裡面要有 `.agentboard-live-test-root` 檔案、內容為 `scratch copy: live tests may write here`；它不能看起來像 checkout（沒有 `src`、`publish`、`.sln` 或 `.lnk`），也不能是 `app-config.json` 裡的資料資料夾 |
| `AGENTBOARD_LIVE_SAVE=1` | 對目前開著的工作階段做一次真的收工記錄和摘要 | `AGENTBOARD_LIVE_ROOT`、已登入的 Claude Code；會用掉 Claude 用量 |
| `AGENTBOARD_LIVE_MAIL=1` | 真的搜尋、分類信件並檢查回信（唯讀） | `AGENTBOARD_LIVE_ROOT`、Gmail 連接器、該資料夾 `settings.json` 裡的搜尋條件；會用掉 Claude 用量 |
| `AGENTBOARD_LIVE_LIST=1` | 唯讀統計這台電腦上 Codex 和 agy 的工作階段數 | 不需其他東西 |
| `AGENTBOARD_TEST_TEMP` | 測試建立暫用資料夾的位置 | 預設：`%TEMP%\AgentBoard.Tests` |

**測試絕不開啟終端機。** 它們用試跑的啟動器，只描述 `wt` 指令。Windows Terminal 的所有視窗都在同一個行程裡，而一個在其餘
分割還沒套用完就結束的窗格曾讓它當掉，所有開著的工作階段一起關閉。新的測試也請維持這個原則；試用程式時請加 `--dry-run`。

從建置結果執行程式時，請把 `AGENTBOARD_PROFILE_DIR` 設成一個暫用資料夾，這樣就不會讀到或改到您真正的 `app-config.json`。命令列也有
截圖與檢查用的選項（`--screenshot <png>`、`--tab`、`--select`、`--section`、`--theme`、`--size`、`--mail-state`、
`--self-test`），見 [AppOptions.cs](src/AgentBoard.App/AppOptions.cs)。`docs/images` 裡的截圖就是這樣在畫面外、
用示範資料拍的。

建置發佈用的執行檔時要設定 `ContinuousIntegrationBuild`：沒有設定時，建置會把本機的原始碼路徑寫進 `.dll` 和 `.pdb` 檔。
CI 建置會自動設定（見 [Directory.Build.props](Directory.Build.props)）；在本機建置發佈版時，請在上面的 publish 指令加上
`-p:ContinuousIntegrationBuild=true`。

## 參與貢獻

歡迎 issue 和 pull request。較大的修改請先開 issue 討論。請讓 `dotnet test` 保持全部通過，並為修改的部分加上測試。介面上的
每段文字都放在兩個字串檔裡、使用相同的 key（`.cs` 和 `.axaml` 裡不放介面文字），提示詞也要有兩種語言。不要提交您自己的資料
資料夾；`.gitignore` 已排除常見的檔名。

## 授權

MIT，見 [LICENSE](LICENSE)。
