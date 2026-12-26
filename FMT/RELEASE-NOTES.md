# FeiMaoTecPlanner V1.3.3

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.3/FMTPlanner-V1.3.3.zip) · [下載 SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.3/FMTPlanner-V1.3.3.zip.sha256)

將 ZIP 完整解壓縮到可寫入的資料夾，再執行 `FMTPlanner-V1.3.3.exe`。

## HUD 主晶片型號

- 在「配置／測試 → 軟體設定」頁面下方輸入「主晶片型號」，勾選「顯示」。連上飛控並收到有效資料後，HUD 右上角會以紅字顯示完整型號。長名稱會自動縮小或分行。
- 電腦會自動記住文字與勾選狀態。預設不勾選，取消勾選仍會保留型號。標示文字由使用者填寫，切換機體時請核對內容。
- 斷線、超過 3 秒未收到有效封包或回放 TLOG 時會隱藏文字。即時資料恢復後依原設定顯示。

## 偏航（YAW）PID 輸入

- 修正進階調校與 VTOL 進階調校的偏航增益被限制在手冊上下限，以及較小的 D 值顯示成零的問題。飛控解鎖時仍可用鍵盤輸入較細的小數。
- 修正完整參數列表「範圍／選項」欄在輸入第一個數字後失去焦點的問題。游標還在欄內時按 `Ctrl+S`，確認視窗會採用最新輸入值。若數字不完整，程式會提示修正。
- 編輯欄位時只暫存修改。按「寫入參數」後，進階調校會讀回核對，未確認成功的修改會保留。

## 驗證與文件

本次以模擬通訊檢查 HUD 顯示、斷線與重連、偏航增益輸入和寫入後讀回。尚未使用本版進行實機飛行驗證。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.3/FMT/RELEASE-AUDIT-V1.3.3.md) · [繁體中文操作手冊](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.3/README-FMT.md) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.3/CHANGELOG-FMT.md)
