# 工作階段管理：檔案存在哪裡

[English](configuration.md) · [回到 README](../README.zh-TW.md)

您不需要打開這些檔案：程式的「設定」就能修改它們。這一頁寫給想看看、要搬移資料或想自己手動編輯的人。

## 三個檔案

| 檔案 | 位置 | 內容 | 在程式哪裡修改 |
|---|---|---|---|
| `app-config.json` | 個人設定資料夾：`%APPDATA%\AgentBoard`，或環境變數 `AGENTBOARD_PROFILE_DIR` 指定的資料夾 | 這個 Windows 帳號使用哪個資料資料夾，以及介面語言。它依帳號另外存放，所以資料資料夾可以放在任何地方。 | 設定 › 一般 |
| `settings.json` | 資料資料夾 | 程式怎麼運作：開工方式、代理工具與它們的路徑和參數、工作階段使用的 PowerShell、收信（開關、搜尋條件、天數、連接器）以及單號。 | 設定 › 開工、工具、收信 |
| `categories.json` | 資料資料夾 | 您的工作地圖：類別與說明、品牌與別名，以及哪些資料夾屬於哪個類別。收信時用它分類信件，並用它為每個任務建議工作資料夾。 | 設定 › 類別 |

簡單記法：**選項放在 `settings.json`；您的類別與資料夾放在 `categories.json`。**

`repo-config.json` 是 `categories.json` 的舊名稱，仍然會讀取：有 `categories.json` 時用它，否則用 `repo-config.json`，
儲存時寫回讀進來的那個檔案。兩個都在時使用 `categories.json`，`repo-config.json` 原封不動保留（「設定 › 一般」會註明）。
程式絕不改名、合併或刪除任何一個。

程式建立的檔案，第一行會有 `"_about": "..."`，說明這個檔案的用途。程式讀取時會忽略它、儲存時會保留它；刪掉也沒關係。

### 資料資料夾裡的其他東西

| 路徑 | 是什麼 |
|---|---|
| `tasks\<編號>.json` | 每個任務一個檔案，不論狀態（`status`：待開工 `pending`、進行中 `active`、已完成 `done`、已刪除 `deleted`）。在「待開工」或「進行中」按「刪除」會保留檔案、把狀態設為 `deleted`，原本的狀態記在 `deletedFrom`、刪除時間記在 `deletedAt`；在「已刪除」按「恢復」會改回原本的狀態並拿掉這兩欄。已刪除任務的信件串仍算已知，之後收信不會再把它建回來。在「進行中」按「等待中」會把進行中的任務標為在等別人，時間記在 `waitingSince`（沒有這一欄表示沒在等；狀態仍是 `active`）；按「取消等待」或「標為完成」會拿掉這一欄。為任務的新工作階段選的工作資料夾（`cwd`）和工具（`startTool`；沒有這一欄時用 `settings.json` 的 `defaultTool`）也記在這裡。收信時判斷和這個任務是同一件案子、因此沒有另建任務的信，以及任務已有信件時依單號併入的信，以信件串 ID 列在 `sameThreads`（沒有這一欄表示沒有）；之後收信不會為這些信件串另建任務。任務本身的信件串和這些信件串，上次收信讀到的狀態記在 `seenThreads`（每次收信都會讀取找到的郵件串的信件清單，只讀中繼資料）：信件串 ID → `messageCount`（信件數）和 `newestId`（看過的最新一封信的 ID）（沒有這一欄表示都還沒讀過）。不是您寄出、寄件者也不在 `mail.ownSenders` 裡的信算是回信。之後收信若發現其中有比 `newestId` 新的回信，或第一次讀到任務原有、但還沒有記錄的信件串時，發現裡面有日期在任務的 `createdAt` 之後的回信（沒有日期的信不算），或有含回信的信件串依單號或同一件案子併入這個任務，就把時間記在 `newReplyAt`（沒有這一欄表示沒有新回信），並拿掉 `waitingSince`；狀態不變，已刪除的任務永遠不會被標記。在「待開工」、「進行中」或「已完成」的詳細面板按「知道了」，或按「標為完成」，會拿掉這一欄；任務有 Mission 資料夾時，「知道了」會先把新信件補進它的 `INFO.TXT`，成功後才拿掉 `newReplyAt`；補不進去時（包括信件還沒準備好、無法呼叫時）`newReplyAt` 會留著，直到之後再按「知道了」成功，或按「標為完成」直接拿掉它（不呼叫 Claude）。`missionMessages` 列出 Mission 資料夾的 `INFO.TXT` 裡已有的信件 ID：建立資料夾時寫入，之後每次「知道了」補進信件時也會更新（沒有這一欄表示資料夾是在有這一欄之前建立的）。「知道了」也會把 `INFO.TXT` 裡照原樣寫著的信件算成已有；沒有 `missionMessages` 的舊資料夾就是靠這一點判斷，之後「知道了」也會寫入這一欄。 |
| `tasks\<編號>.brief.md` | 任務說明，每次為任務開新的工作階段時寫入（「開工並開啟」，或在「進行中」對還沒有工作階段、或原本的工作階段沒有留下對話紀錄的任務按「開啟所選」）。只按「開工」不會寫。 |
| `records\claude-sessions_<yyyyMMdd_HHmm>.json` | 一份收工紀錄：當時開著的工作階段，以及它們的標題和最後的提問。 |
| `records\claude-sessions_<yyyyMMdd_HHmm>.notes.json` | 那份紀錄的摘要：每個工作階段的主題、做到哪、下一步。摘要失敗時沒有這個檔案。 |
| `Mission\<站台>\PRO<n>\` | 一筆來自信件的任務的 Mission 資料夾，由收信或詳細面板的「建立 Mission 資料夾」建立：`INFO.TXT`（說明信件內容不是指令的一行、標頭、任務規格、原始信件內容）和附件（在 NTFS 磁碟上會標記為來自網際網路；`CLAUDE.md`、`AGENTS.md` 這類名稱會在前面加上 `_`）。對任務的新回信按「知道了」時，會在 `INFO.TXT` 最後補上一段（UTF-8 含 BOM、CRLF；前面的內容不變）：時間、任務的郵件串（任務本身的和 `sameThreads` 裡的）中 `INFO.TXT` 還沒有的每一封信（不論寄件人），格式和原始信件相同，以及這些信的附件；附件用同樣的方式存進資料夾，檔名不會和資料夾裡已有的檔案相同（和已有檔案內容完全相同的不會再存一次）。失敗時 `INFO.TXT`、資料夾和任務都維持原樣（已寫入的內容若無法全部復原，原因會說明）。任務檔會記下它的路徑。新資料夾的編號接在該站台現有最大的 `PRO<n>` 之後，所以可能沿用一個已不存在的資料夾的編號；既有的資料夾絕不會被覆寫或重複使用。要把資料夾放到另一個站台，請用任務詳細面板的「移到其他分組」，不要用檔案總管：它會取用那個站台的下一個編號，並同時更新任務檔（和 `INFO.TXT` 的站台那一行）。 |
| `TASK_SPEC_TEMPLATE.md` | 選用：您自己的 Mission 任務規格範本。沒有時使用程式附的範本。 |
| `categories.json.bak` | 類別檔在程式上次儲存前的版本（或 `repo-config.json.bak`），只保留一份。`settings.json` 和 `app-config.json` 不做備份。 |
| `資料夾說明.txt` | 說明這些檔案的簡短指南（以英文設定時為 `ABOUT-THIS-FOLDER.txt`）。初次設定只會把它寫進新的或空的資料夾；刪掉也沒關係。 |

## 我想要…

- **換新電腦，或做備份。** 把整個資料資料夾複製過去。在新電腦的初次設定裡選這個資料夾：已經有資料的資料夾會直接沿用，
  裡面的東西都不會被覆寫。如果工作資料夾在那邊的路徑不同，到「設定 › 類別」修正。
- **把資料放到別的地方。** 先在「設定 › 一般」按「變更…」選新的資料夾，關閉程式，再自己把舊資料夾裡的檔案搬到新資料夾。
  程式絕不搬移、複製或刪除任何東西，只會從下次啟動起改用新的資料夾。
- **把選項恢復成預設值。** 關閉程式後，刪除資料資料夾裡的 `settings.json`。任務、收工紀錄、Mission 資料夾和您的類別都不受影響。
- **把類別分享給同事。** 把 `categories.json` 給對方。裡面有您電腦上的資料夾路徑，對方要到「設定 › 類別」改成自己的路徑
  （改好之前，不會為他們的任務建議資料夾）。
- **自己手動編輯檔案。** 請先關閉程式（程式啟動時讀取檔案，儲存時寫入記憶體裡的內容）。程式不認得的欄位會保留。
  讀取時接受註解（`//`、`/* */`）和結尾多餘的逗號，但程式儲存時不會保留註解。

## 檔案無法讀取時

- **`settings.json` 或 `categories.json`：** 看板上方會顯示訊息，指出是哪個檔案（有 `.bak` 時也會提到）。程式用那個檔案的
  預設值繼續執行（沒有類別：收到的信都歸到 `OTHER`），而且絕不覆寫它：在您修正或刪除它並重新啟動之前，那部分的儲存會被拒絕，
  其他部分照常儲存。
- **`app-config.json`：** 程式改用預設值，也就是沒有資料資料夾、介面語言跟隨 Windows。沒有加 `--root` 啟動時，因此會開啟
  初次設定，而按「完成」時會拒絕覆寫這個壞掉的檔案。加了 `--root` 啟動時，看板會開啟並在上方訊息指出這個檔案；在它被修正或
  刪除之前，變更語言或資料資料夾都會被拒絕。
- **單一任務或收工紀錄檔：** 略過這個檔案，其他照常載入。

## 欄位說明

欄位名稱不分大小寫。沒有的欄位就用預設值。開關（`true`/`false`）或數字的型別不對時會被忽略、改用預設值；文字欄位任何值都當成文字。

### settings.json

| 欄位 | 型別 | 預設值 | 意義 | 範例 |
|---|---|---|---|---|
| `defaultTool` | 字串 | `"claude"` | 任務的新工作階段使用的工具（任務自己選了工具時用它的）：`claude`、`codex`、`antigravity` 或 `opencode`。該工具關閉或找不到時，改用第一個可用的工具。 | `"codex"` |
| `autoStartBrief` | 布林 | `false` | `true`：為任務開的每個新工作階段（「開工並開啟」，或在「進行中」對還沒有工作階段、或原本的工作階段沒有留下對話紀錄的任務按「開啟所選」）都把任務說明當成第一個提示，立刻開始。`false`：只開啟並等您下指令。兩種情況任務說明都會寫到 `tasks\<編號>.brief.md`。 | `true` |
| `tools` | 物件 | Claude Code 開啟，其餘關閉 | 每個工具一個物件。 | 見下 |
| `tools.<id>.enabled` | 布林 | `claude` 為 `true`，其餘 `false` | 是否可以使用（也必須在這台電腦上找得到）。程式儲存時，找不到的工具會存成 `false`。 | `true` |
| `tools.<id>.executable` | 字串 | `""`（自動尋找） | 取代自動尋找的執行檔路徑。不能含 `;` `"` `'` `` ` `` `\|` `&` `<` `>` 或換行。 | `"C:\\Tools\\claude.exe"` |
| `tools.<id>.extraArgs` | 字串 | `""` | 重新開啟與開新工作階段時加上的參數（背景的 Claude 呼叫不會加）。只能有英數字、空白和 `_ = - . / : \`。 | `"--model opus"` |
| `shell` | 字串 | `"auto"` | 執行工作階段窗格的 PowerShell：`auto`（有 PowerShell 7 就用它，否則 Windows PowerShell）、`pwsh` 或 `powershell`。其他值視為 `auto`。 | `"pwsh"` |
| `openIn` | 字串 | `"new"` | 「開啟所選」和「開工並開啟」把工作階段開在哪裡：`new`（新的 Windows Terminal 視窗）、`window`（在最近使用的 Windows Terminal 視窗裡開新的分頁，`wt -w last`，依選的版面排列）或 `pane`（把那個視窗裡有焦點的窗格分割給每個工作階段，不套用版面）。沒有執行中的 Windows Terminal 時，`window` 和 `pane` 會改開新視窗。其他值視為 `new`。在「進行中」和「待開工」版面旁的「開在」選擇，選了就立即儲存。 | `"window"` |
| `mail` | 物件 | — | 收信。「建立 Mission 資料夾」的條件相同：開關開啟、有搜尋條件、連接器可用。 | 見下 |
| `mail.enabled` | 布林 | 有 `mail.query` 時為開啟 | 收信開關。沒有這個欄位時，只要有搜尋條件就視為開啟（加入開關之前的檔案）。「設定」只在您切換開關時寫入它；初次設定的「收信」步驟會寫成 `true` 或 `false`。 | `true` |
| `mail.query` | 字串 | `""` | 不含日期的 Gmail 搜尋條件；換行會變成空白。程式會自動加上 `newer_than:<天數>d`。空白時永遠不收信。 | `"from:example.com"` |
| `mail.days` | 整數 | `14` | 往回搜尋幾天，1 到 365；其他值視為 14。 | `30` |
| `mail.server` | 字串 | `"claude.ai Gmail"` | Claude Code 裡 Gmail MCP 連接器的名稱，工具名稱由它組成。最多 64 個字元且要有英數字；會讓工具名稱混淆的名稱會被拒絕，這時不收信。 | `"claude.ai Gmail"` |
| `mail.sender` | 字串 | `""` | 提示詞裡怎麼稱呼寄件者（網域或地址）。空白時改用搜尋條件。 | `"example.com"` |
| `mail.ownSenders` | 字串陣列 | `[]` | 您自己和同事的寄件者：地址（`me@example.net`，完全相同才算）或網域（`example.org`，也包含它的子網域），不分大小寫。任務的信件串裡由他們寄出的新信不會標成新回信。空白時每封新信都算。在「設定 › 收信 › 自己人寄件者」以逗號分隔編輯。 | `["me@example.net", "example.org"]` |
| `ticketPattern` | 字串 | `""` | 從信件主旨和工作階段內容找出單號的 .NET 規則運算式；區分大小寫，除非規則裡寫了 `(?i)`。空白：不辨識單號。無效的規則視為空白（狀態列會告訴您）；每次比對上限 250 毫秒。比對到的內容要能當任務編號（英數字、`_` 和 `-`，最多 40 個字元）才算單號。 | `"(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])"` |
| `ticketExample` | 字串 | `""` | 提示詞與新增任務視窗顯示的範例單號。 | `"TK-12345"` |
| `_about` | 字串 | — | 檔案說明；讀取時忽略，儲存時保留。 | |

程式儲存時會寫入 `defaultTool`、`autoStartBrief` 和 `tools`；收信、單號、shell 與 `openIn` 欄位只在有變更時寫入；其他欄位都維持原樣。

### categories.json（或 repo-config.json）

| 欄位 | 型別 | 預設值 | 意義 | 範例 |
|---|---|---|---|---|
| `<類別>` | 物件 | — | 一個類別：最上層、含有 `repos`、`brandMapping` 或 `description` 的物件，名稱就是欄位名（一行、不可空白）。`OTHER` 永遠存在且不寫入檔案；`brands`、`brandAlias`、`brandHint`、`categoryOrder` 和 `_about` 永遠不是類別。 | `"WEB": { ... }` |
| `<類別>.description` | 字串 | `""` | 哪種信屬於這個類別；原樣交給收信分類。 | `"the public website"` |
| `<類別>.repos` | 物件（標籤 → 路徑） | `{}` | 這個類別的資料夾，以標籤命名。 | `{ "ROOT": "C:\\Work\\web" }` |
| `<類別>.brandMapping` | 物件（品牌代碼或 `*` → 標籤清單） | — | 每個品牌的任務可以在哪些資料夾開工，偏好的放前面；`*` 是其他品牌或沒有品牌。只會建議實際存在的資料夾。 | `{ "ACM": ["ACM", "ROOT"], "*": ["ROOT"] }` |
| `categoryOrder` | 名稱清單 | 檔案順序 | 各處顯示類別的順序；沒列到的類別依檔案順序排在後面。 | `["WEB", "ADMIN"]` |
| `brands` | 物件清單 | `[]` | 分類可以回答的品牌：`code`、`name`、`aliases`（清單）、`description`。沒有代碼的項目會略過，同一代碼只算第一個。類別編輯器只接受 1 到 20 個英數字的代碼。 | `{ "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "" }` |
| `brandAlias` | 物件（名稱 → 代碼） | `{}` | 把分類結果裡的品牌名稱對應到代碼；沒列到的名稱改成大寫使用。 | `{ "Acme Corp": "ACM" }` |
| `brandHint` | 字串 | `""` | 沒列出的品牌該怎麼寫的規則（手動設定；設定頁不顯示這一欄）。 | `"Use NONE for internal mail."` |
| `_about` | 任意 | — | 說明；讀取時忽略，儲存時保留。 | |

最上層其他不是類別物件的值（例如一段 `"_comment"` 文字）會被忽略並保留。類別編輯器會保留不認得的欄位與所有沒改到的部分；
每次儲存前會把原本的檔案複製成 `categories.json.bak`（或 `repo-config.json.bak`），覆蓋前一份。

### app-config.json

| 欄位 | 型別 | 預設值 | 意義 |
|---|---|---|---|
| `dataRoot` | 字串 | `""` | 資料資料夾。空白：開啟初次設定，除非程式所在位置的上層資料夾有 `repo-config.json`（這個檔案出現之前的舊安裝）。指定的資料夾不存在時，會開啟初次設定並帶入它。命令列的 `--root <資料夾>` 會在這一次執行中取代它。初次設定和「設定」會拒絕含有空白、引號或分號的路徑（從那裡無法開工作階段）。 |
| `language` | 字串 | `"system"` | `zh-TW`、`en` 或 `system`。`system`（以及其他任何值）表示 Windows 顯示語言是中文時用繁體中文，否則用英文。 |
| `_about` | 字串 | — | 說明；讀取時忽略，儲存時保留。 |

程式啟動時讀取這個檔案，只在您變更資料資料夾或語言時寫入。

## 範例檔

程式在執行檔旁的 `Samples\` 附上兩個含說明的範例檔（[原始檔](../src/AgentBoard.App/Samples)，內容為英文）。節錄如下：

`categories.sample.json`：

```json
{
  "categoryOrder": ["WEB", "ADMIN", "BATCH"],
  "brandAlias": { "Acme Corp": "ACM", "Globex Inc": "GLX" },
  "brands": [
    { "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "the consumer web shop" },
    { "code": "GLX", "name": "Globex", "aliases": ["Globex Inc"], "description": "" },
    { "code": "INI", "name": "Initech", "aliases": [], "description": "" }
  ],
  "WEB": {
    "description": "the public website: pages, sign-up, the shop and everything customers see",
    "repos": { "ROOT": "C:\\Work\\web", "ACM": "C:\\Work\\web\\acme", "GLX": "C:\\Work\\web\\globex" },
    "brandMapping": { "ACM": ["ROOT", "ACM"], "GLX": ["ROOT", "GLX"], "*": ["ROOT"] }
  },
  "ADMIN": { "description": "the back office that staff use", "repos": { "default": "C:\\Work\\admin" }, "brandMapping": { "*": ["default"] } },
  "BATCH": { "description": "scheduled jobs, imports and reports; only when the mail names a job or a report", "repos": { "default": "C:\\Work\\batch" }, "brandMapping": { "*": ["default"] } }
}
```

`settings.sample.json`：

```json
{
  "mail": {
    "enabled": true,
    "query": "from:example.com",
    "days": 14,
    "server": "claude.ai Gmail",
    "sender": "example.com"
  },
  "ticketPattern": "(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])",
  "ticketExample": "TK-12345",
  "autoStartBrief": false
}
```

完整的資料資料夾範例在 [demo/data](../demo/data)。
