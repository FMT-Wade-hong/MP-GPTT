# FeiMaoTecPlanner V1.3.6

<p align="center">
  <a href="https://www.feimaotec.com"><img src="FMT/Assets/fmt-logo.png" alt="FMT 飛貓科技" width="420"></a>
</p>

<p align="center">
  <strong>FMT 飛貓科技客製化 Mission Planner 地面站</strong><br>
  適用於多旋翼、定翼機、VTOL／QuadPlane 與車船
</p>

<p align="center">
  <a href="https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip"><strong>下載 FMTPlanner V1.3.6（Windows ZIP）</strong></a>
  ·
  <a href="https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip.sha256">SHA-256 校驗檔</a>
  ·
  <a href="README-FMT.md">繁體中文圖文操作手冊</a>
  ·
  <a href="https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.6">版本發布頁</a>
</p>

![Version](https://img.shields.io/badge/version-V1.3.6-22a9dc)
![Platform](https://img.shields.io/badge/platform-Windows-0078d4)
![Package](https://img.shields.io/badge/package-portable%20ZIP-35a853)
![Language](https://img.shields.io/badge/UI-English%20%7C%20繁體中文-f0ad00)

## V1.3.6 主要更新

**從地面端讀取機載設定。** 在「初始配置 → 硬體設備（選擇性）→ FMT Radio923 設定」選擇機載節點 1～4，按「讀取兩端」即可並排查看及編輯地端與所選機載端。每次處理一個節點，按「寫入兩端並驗證」才會儲存變更。

![Radio923 雙端編輯模擬畫面，已選機載節點 4，琥珀色欄位為待寫入的 PA 等級](FMT/ManualImages/radio923-remote.png)

**無線設定需搭配同套 Radio923 v1.6 韌體。** 本次下載僅提供 FMTPlanner，未附數傳韌體、配對檔或更新工具。舊版模組仍可透過 USB 設定本機。

- **狀態列只占用地圖下方。** 左側儀表保留原有高度，可在「配置／調試 → 軟體設定」取消勾選「顯示 RADIO923 狀態列」。
- **區分數傳與設定回覆。** 設定頁會提示地端不支援遠端指令，或顯示節點數傳在線但設定未回覆。寫入若只完成一端，會分別列出結果。
- **改善地圖穩定性。** 修正多個執行緒同時載入圖示時的衝突，並處理切換頁面或結束定位後才收到的位置更新。

[Radio923 操作說明](README-FMT.md#fmt-radio923-設定) · [發布驗證與限制](FMT/RELEASE-AUDIT-V1.3.6.md) · [完整更新紀錄](CHANGELOG-FMT.md)

## 正式版快速開始

1. 下載 [FMTPlanner-V1.3.6.zip](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip)，將 ZIP **完整解壓縮**到可寫入的資料夾。
2. 在解壓縮後的資料夾執行 **FMTPlanner-V1.3.6.exe**。初次使用請參閱[登入說明](README-FMT.md#下載啟動與登入)並變更預設密碼。
3. 在右上角選擇飛控的 COM 埠與傳輸速率，按 **CONNECT／連線**。
4. 若要同時使用多個 COM 埠，在上方主選單圖示列按右鍵，選 **Connection Options** 加入另一條鏈路。從右上角下拉選單切換機體，核對埠名與系統編號。[多 COM 操作說明](README-FMT.md#多個-com-埠與系統編號)

## 軟體資訊

| 項目 | 內容 |
|---|---|
| 軟體名稱 | **FeiMaoTecPlanner V1.3.6** |
| 執行檔 | 可攜版 `FMTPlanner-V1.3.6.exe`，自行建置時為 `FMTPlanner.exe` |
| 公司／品牌 | **FMT 飛貓科技** |
| 基礎專案 | ArduPilot Mission Planner |
| 支援系統 | Windows |
| 發布形式 | 解壓縮後即可執行的可攜式 ZIP |
| 支援構型 | 多旋翼、定翼機、VTOL／QuadPlane、車／船 |
| 介面語言 | 預設英文，可使用繁體中文 |

<details>
<summary>歷史版本功能與驗證紀錄（V1.3.4 及更早版本）</summary>

## V1.3.4 主要更新

**連上飛控，直接在 HUD 確認主晶片與韌體。** 右上角第一行紅字顯示自動辨識的主晶片型號，第二行顯示韌體名稱與版本。斷線或回放 TLOG 時，兩行都會隱藏。

![模擬連線畫面，HUD 右上角第一行為 STM32H743，第二行為 ArduCopter V4.7.3](FMT/ManualImages/hud-chip-v134.png)

**換機時自動切換型號。** FMTPlanner 依飛控的唯一識別碼（UID）在這台電腦分別記住辨識結果和手動輸入的名稱。若飛控未提供足夠的硬體資訊，可在「配置／測試 → 軟體設定」手動填入型號。清空欄位即可恢復自動辨識。

[顯示設定與舊版草稿](README-FMT.md#在-hud-顯示主晶片型號) · [V1.3.4 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.4) · [V1.3.4 發布驗證與限制](FMT/RELEASE-AUDIT-V1.3.4.md)

## V1.3.3 主要更新

新增[手動設定 HUD 主晶片型號](FMT/ManualImages/hud-chip-v133.png)的功能，修正解鎖後[調整偏航（YAW）PID](README-FMT.md#調整偏航-pid) 時的小數輸入及焦點問題。在完整參數列表按 `Ctrl+S` 時，確認視窗會採用最新輸入值。

[V1.3.3 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.3) · [V1.3.3 發布驗證與限制](FMT/RELEASE-AUDIT-V1.3.3.md)

## V1.3.2 主要更新

[馬達測試頁](README-FMT.md#核對馬達位置與輸出)新增互動機架圖、Servo 輸出交換預覽與低速旋轉值設定。改善切換 COM 埠時的命令處理，韌體安裝可辨識 ARK FMU v6X.x。

[V1.3.2 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.2) · [V1.3.2 發布驗證與限制](FMT/RELEASE-AUDIT-V1.3.2.md)

## V1.3.1 主要更新

改善飛控系統編號寫入、PID 調校、HUD 重繪、3D 地圖、LOG 下載、COM 重連及[3DR／SiK 設定](FMT/SIK-SETTINGS.md)。車船模式中 STEERING 顯示「輔助駕駛」，SMART_RTL 顯示「循跡返航」。

[V1.3.1 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.1) · [V1.3.1 發布驗證與限制](FMT/RELEASE-AUDIT-V1.3.1.md)

## V1.3.0 主要更新

- **HUD 看油量。** 左側空速（AS）與電池之間以油泵圖示、指針及百分比顯示 PCB3 的 `fuel_level_pct`。節點編號可變。收到 0% 會顯示空箱，超過 3 秒沒有有效讀值則收起儀表。
- **查看 DroneCAN 來源。** 在 HUD 按右鍵選「油量遙測（DroneCAN）」，可查看接收狀態，或在自動搜尋、CAN1、CAN2 與僅接收現有遙測之間切換。
- **P400 工程設定。** 整數欄位可直接輸入，手冊選項供參考。新模式或舊手冊未列出的頻率可交由模組判定。頻率表寫入前備份，寫入後逐筆讀回比對。
- **記住帳號和密碼。** 勾選後成功登入一次，下次開啟會自動填好兩欄，再按 **Sign in** 即可。密碼由 Windows 以目前使用者身分加密保存。取消勾選後，下次開啟兩欄會留白。

[V1.3.0 驗證範圍](FMT/RELEASE-AUDIT-V1.3.0.md) · [完整更新紀錄](CHANGELOG-FMT.md)

## V1.2.6 主要更新（歷史版本）

- **舵角指示器**：主頁下方「安全設定」右側開啟小儀表視窗，顯示副翼、FLAP、升降舵及方向舵。以 PWM TRIM 為中立點，使用者輸入兩端角度校正；顯示為 PWM 換算角度，並非舵面感測器實測。
- **4.7.3 與後續參數說明**：補齊五種機型的 4.7.3 資料並修正自動下載。後續版本同名參數可顯示較舊版本的參考說明及來源；不套用未核實的單位或選項。
- **首次參數讀取完整性**：核對總數、索引與唯一名稱，缺漏自動補讀，完整取得後才保存快取並標示成功。
- **任務操作**：「跳轉航點」旁新增「重置任務」；「Write Fast」改為「清除任務」，清除飛控任務後讀回確認，避免重讀又出現。重置允許解鎖／飛行中確認操作，AUTO 中可能立即重新執行開頭指令，不會自動解鎖或切換模式。
- **介面與校正**：飛行記錄工具中文化、未讀取任務狀態文字、移除地圖大範圍避障圈、修正空速計歸零命令。
- **穩定性與上游問題修復**：設定存檔競爭、3D 失效返回 2D、FTP 關閉清理，以及 OSD、ADS-B、INT 任務、DroneCAN、簽署金鑰、電池小數與外掛快取等問題。

相容性變更：內建 HTTP 56781 僅供本機使用，raw WebSocket 僅提供遙測讀取；其他電腦不能直接連入此埠，專用 MQTT／UDP 轉發維持原流程。

驗證包含 92 組功能回歸、125 項 GitHub 問題專項斷言、10 分鐘 GDI／OpenGL 各 8,483 幀，以及並行和單獨各 300 次 3D 縮放／顯示切換。本次未復現先前 Error 170，仍保留追查；尚未實機／實飛驗證。

[V1.2.6 發布驗證與限制](FMT/RELEASE-AUDIT-V1.2.6.md) · [完整更新紀錄](CHANGELOG-FMT.md) · [GitHub 異常查核](FMT/GitHubIssueAudit-20261127.txt)。

## V1.2.5 主要更新（歷史版本）

- **參數修改與寫入**：修正選配參數缺失造成整頁修改不變色、不進入待寫入清單；進階調校寫入後另行讀回，數值一致才清除修改標示。
- **小數與位元遮罩**：`1E-05` 改為 `0.00001` 顯示；修正高位遮罩計算及整數讀回捨入，無法精確傳輸的整數會停止送出並顯示原因。
- **VTOL 兩排一致縮放**：Q 模式與固定翼模式共用六欄，對應按鈕同寬、同高、同字型且對齊，保留無捲軸排列。
- **分離儀表視窗**：切換返回時更新欄位綁定，防止重複分離，主頁釋放時一起關閉，修正殘留視窗的關閉例外。
- **COM／藍牙查詢**：修正埠名稱截斷與無效項目，慢速列舉保留上次有效結果；名稱查詢改為背景執行，不再強制中止 WMI 執行緒。
- 保留 4.6／4.7 參數相容性、雙 GPS、馬達測試防連點、ADS-B 與前版穩定性修復。

[V1.2.5 發布驗證與限制](FMT/RELEASE-AUDIT-V1.2.5.md) · [完整更新紀錄](CHANGELOG-FMT.md)。特定藍牙轉接器與實體飛控尚未驗證。

## V1.2.4 主要更新（歷史版本）

- **4.6／4.7 參數相容性**：內嵌 31 組官方發布版本的完整參數文件，依飛控機型與韌體版本選用；修正 PID、起飛、直升機與 OSD 的名稱／單位及小數精度。實際可用參數仍以飛控回傳為準。
- **穩定性修正**：釋放 HUD 縮放／關閉後的圖像資源，修正縮放時仍被標籤使用的字型遭到釋放；診斷日誌限制容量並保留本機錯誤記錄。
- **ICE 參數操作**：寫入與當頁更新互斥，離頁、斷線或安全條件變更後停止後續重試；保留寫入後讀回確認，修正失敗後通訊卡在忙碌狀態。
- **模式按鈕隨介面縮放**：各分組維持單列，按鈕、字型與標題依可用寬高縮放，不出現水平或垂直捲軸。
- **雙 GPS 顯示**：正常定位時第一組綠色、第二組黃色；兩組各自顯示衛星數與 H／V 精度，未定位紅色警示優先。
- **馬達測試防連點**：等待回覆時阻擋重複啟動，合併停止請求，避免累積命令。
- **ADS-B**：預設改用 adsb.fi、每 2 秒更新，保留台灣識別區及 100 海里範圍限制；顯示數量依來源覆蓋與回傳資料而定。
- **繁體中文檢查**：補齊 185 項共用訊息、18 段參數說明，修正定位、校準與失效保護文字。保留參數代碼、原始數值及未審核選項，不宣稱所有翻譯已逐句完成人工審核。

詳細內容：[完整更新紀錄](CHANGELOG-FMT.md)、[發布驗證](FMT/RELEASE-AUDIT-V1.2.4.md)、[參數核對](FMT/ParameterAudit/ArduPilot-4.6-4.7-audit.html)、[翻譯檢查](FMT/TranslationAudit/translation-audit-v1.2.4.html)。

## V1.2.3 主要更新（歷史版本）

- 姿態儀維持原本預設更新機制，撤回試驗性平滑／快速更新；異常警示採透明紅色漸層呼吸外框。
- 油門與 WP 改為獨立資訊格，數值靠右並預留 GPS2 顯示位置。
- 內建全台 CAA 5,082 筆離線空域底稿，提供「CAA 資料／更新」按鈕及飛行地圖右鍵更新入口；更新失敗保留原資料。
- HOME 空域顯示半徑支援 1～500 公里，預設 5 公里；衛星底圖不包含在離線空域資料內，仍需網路或既有快取。
- HOME 使用透明黃色圓環 H 圖示，修正航線尖角；飛行中重讀任務保留 HOME，落地恢復原流程。
- 改善連線取消等待、分站遙控轉送與任務估算變速航段判定。
- 修正模式按鈕單列縮放、安全設定提示、工作列圖示及 RTK／SIK／P400 子頁位置。
- 隱藏多旋翼防撞距離圈與地圖搖桿按鈕，不停用飛控防撞或搖桿功能。

限制：ELRS MAVLink 與導控來源互斥、完整起降／加減速任務時間估算仍未完成；CAA 資料下載日期不等於公告生效日，飛行前仍須核對官方公告。

## V1.2.1 主要更新（歷史版本）

- 修正 V1.2.0 介面仍顯示 V1.1.9：標題、登入畫面、錯誤回報與更新判斷統一使用 EXE assembly 版本，移除重複寫死的版本字串。
- 復原電源模組 1／2 選單，保留連線、參數讀取與顯示設定條件。
- 頁籤選單使用中文標題並保留設定鍵；地圖相關文字採繁體中文。
- 補強起降、RTL、精準降落、電池保護、解鎖前檢查與電源校正的語意說明。
- 納入全表參數翻譯：58 份公開 metadata、3,934 種功能說明的英文回退為 0，1,571 種雙語選項；保留專有名詞、原始選項與 bit 索引。
- 針對 4.5／4.6／4.7 使用確切版本 metadata，修正 WPNAV／PSC 等來源匹配；需具備對應版本說明檔，未內建所有 patch 版本。
- 整合接力控制關閉清理與先前 ELRS、LOG 下載、參數比對及介面修正。
- 中文覆蓋不等同全表逐條語意複核完成，也不等同實機或群飛驗證；本次測試與限制見 [發布稽核](FMT/RELEASE-AUDIT-V1.2.1.md)。

## V1.1.8 主要更新（前版）

- 起始位置下新增限禁航區顯示開關與 HOME 半徑：整數公里、預設 5 KM，縮放 10～18 級才顯示；航線安全檢查不受影響。
- 改善 WP 拖曳重繪，距離標籤改成 `<-10M->` 並上移避開「＋」。
- 修正接力控制按鈕偶發重疊，切換站號及窄視窗時重新排列。
- 當時尚未內建完整離線限禁航區資料包；V1.2.3 已新增離線底稿與手動更新功能。

保留前版修正：

- 將飛行畫面資料綁定與通訊處理分離，修正 COM 逾時時介面等待收訊鎖的路徑。
- 限制畫面更新排隊及地形查詢工作，改善航點拖曳重繪，保留放開滑鼠的精確位置。
- 內建 H420 預設參數立即顯示，線上清單背景載入，不再因等待 GitHub 而空白。
- 擴充繁體中文參數表；機譯保留待核對標記，不等同人工校訂。
- 詳見 [V1.1.8 更新紀錄](FMT/RELEASE-V1.1.8.md)。須於地面未解鎖狀態完成實機驗證。

## V1.1.6 主要更新

- 新增 P400 DATA／AT 設定與 PicoConfig 備用視窗，提供參數功能、選單及手冊預設值。
- S107 支援遮蔽密碼輸入；S102／S110 可設定鮑率與資料格式，須使用 CONFIG 強制 9600／8N1 AT 模式。
- 主／副頻率表各支援 50 筆讀寫，提供 CSV 匯入匯出、貼上及 10 個可命名保存的本機組合；寫入前備份，寫入後逐筆比對。
- 修正 SIK 頻率讀回及發射功率選單，設定頁改名「SIK 數傳設定」。
- 新增 H420 基礎參數，調整 Throttle Accel 數值輸入及導控控制切換介面。
- 更新五個工具列圖示、圖示大小及電池顯示，修正工具列遮蔽，移除 QNH 按鈕。

已完成 Release 編譯、離線／模擬測試與 ZIP 校驗；尚未完成實機端到端驗證。數傳設定、搖桿及接力控制須先在拆槳或無動力地面狀態驗證。

</details>

## P400 工程設定

1. 從「初始配置 → 硬體設備（選擇性）→ P400 數傳設定」進入，選擇模組的 COM 埠。進入 AT 會中斷該模組的 DATA 傳輸，請先釋放該埠。
2. 可在現有 AT 連線修改 S102（鮑率）與 S110（資料格式）。返回 DATA 後，連接端須配合模組實際採用的設定。
3. 第三分頁可選主表 ATP0 或副表 ATP1，並輸入完整 50 筆頻率。「保存組合」只存於本機。確認寫入模組後，程式先備份原表，再寫入、讀回並逐筆比對。
4. 頻率寫入失敗可能已部分保存，不會自動回復；配對端不會同步變更。S107 遮蔽回覆只能確認指令接受，不能驗證密碼原文。

詳見 [P400 操作說明](FMT/P400-AT-README.md)、[H420 基礎參數說明](FMT/FrameParams/README.md)及[更新紀錄](CHANGELOG-FMT.md)。

## 主要功能

- FMT Logo、天空藍主題、專屬程式圖示及登入畫面。
- TitanPlanner 風格姿態儀與依嚴重程度著色的飛行訊息。
- 工具列快捷操作：解鎖／上鎖、空速計歸零及控制來源切換。
- 工具列 GPS 狀態：衛星數量、定位型態、HDOP 與 VDOP。
- 航點間距離標示，拖曳航點時同步更新點位與航線。
- 台灣民航局限禁航區：禁航區紅色、限航區黃色。
- 高度檢查與限禁航區檢查，涵蓋起飛、航點間及返航路徑。
- 多旋翼、定翼機與 VTOL／QuadPlane 對應的常用模式與參數設定。
- Titan 風格遙控器、馬達與舵機設定頁。
- 地圖飛行器使用定翼機、多旋翼與 VTOL 專用發光圖示。
- 遙測欄位、儀表板名稱、單位及主要操作採繁體中文顯示。

## 操作畫面

以下沿用前版示意圖，圖示及按鈕可能與目前版本不同；QNH 入口已移除。

### 飛行資料與 AUTO 任務控制

![FeiMaoTecPlanner V1.1.6 飛行資料畫面](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.1.6/FMT/ManualImages/v110-flight-data.png)

### 任務規劃

![任務規劃畫面](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.1.6/FMT/ManualImages/v110-mission-planning.png)

### 限禁航區檢查

![限禁航區檢查](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.1.6/FMT/ManualImages/v110-airspace-check.png)

### 飛行高度與地形剖面

![飛行高度與地形剖面](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.1.6/FMT/ManualImages/v110-height-profile.png)

## 三種飛行器常用設定

| 構型 | 常用設定 |
|---|---|
| 多旋翼 | 導航速度、GPS 定位速度、WP 半徑、WP 航向、RTL 航向及 RTL 速度 |
| 定翼機 | 巡航／RTL 空速、最低 GPS 地速及 WP 半徑 |
| VTOL／QuadPlane | 定翼巡航空速、VTOL 導航／返航速度、GPS 速度、WP 半徑及 QRTL 返航模式 |

速度統一以 **m/s** 顯示，WP 半徑以 **m** 顯示；程式會處理 ArduPilot 新舊版參數及單位換算。

## 文件與下載

- [V1.3.6 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.6)
- [Windows 可攜式 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip) · [SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip.sha256)
- [完整繁體中文圖文操作手冊](README-FMT.md)
- [版本變更記錄](CHANGELOG-FMT.md)
- [FMT 飛貓科技官網](https://www.feimaotec.com)

## 安全提醒

FMTPlanner 的高度與限禁航區檢查屬於輔助功能。實際飛行前仍須確認最新法規、公告、任務區域、天候、飛控狀態及現場安全條件。請勿僅依賴軟體提示決定是否可以飛行。

錯誤回報只在本機產生並由使用者手動送出 GitHub Issue；送出前仍須自行檢查並移除任務機密、完整位置、密碼、Token、金鑰與個人資料。

## 授權

本專案基於 Mission Planner，依原專案的 [GPL-3.0 授權](COPYING.txt)散布。FMT 品牌、Logo 與客製素材之權利歸 FMT 飛貓科技所有。
