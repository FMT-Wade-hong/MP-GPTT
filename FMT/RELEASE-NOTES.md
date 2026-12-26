# FeiMaoTecPlanner V1.3.4

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.4/FMTPlanner-V1.3.4.zip) · [下載 SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.4/FMTPlanner-V1.3.4.zip.sha256)

將 ZIP 完整解壓縮到可寫入的資料夾，再執行 `FMTPlanner-V1.3.4.exe`。

## 連線後在 HUD 確認飛控資訊

HUD 右上角以兩行紅字顯示主晶片型號及韌體版本。切換飛控時，程式依 UID 讀取這台電腦上對應的型號。斷線、超過 3 秒沒有有效封包或播放 TLOG 時，兩行都會隱藏。

![模擬飛控連線的 HUD 顯示](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.3.4/FMT/ManualImages/hud-chip-v134.png)

## 從 V1.3.3 升級

在 **配置／測試 → 軟體設定 → 主晶片型號** 勾選 **顯示**。新版沿用舊版的勾選狀態，首次使用預設開啟。

- 將輸入框留空即可自動辨識。若手動輸入名稱，該名稱會優先顯示。清空欄位即可恢復自動辨識。
- 舊版名稱保留為離線草稿。連上對應飛控後，在輸入框按右鍵選 **套用離線草稿**。
- 沒有有效 UID 時，手動設定只用於這次連線。若稍後收到 UID，程式會將名稱存入對應的本機紀錄。

自動辨識依據飛控回報的 STM32 型號或韌體內的硬體定義，無法確認完整封裝料號。無法取得型號時仍可手動輸入。

## 驗證範圍

本次使用模擬 MAVLink 通訊與離線畫面測試，涵蓋相同系統編號換機、版本查詢重試、設定保存、HUD 縮放及連續更新。尚未使用此版進行實機或飛行驗證。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.4/FMT/RELEASE-AUDIT-V1.3.4.md) · [繁體中文操作手冊](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.4/README-FMT.md) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.4/CHANGELOG-FMT.md)
