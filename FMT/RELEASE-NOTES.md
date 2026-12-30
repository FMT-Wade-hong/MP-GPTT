# FeiMaoTecPlanner V1.3.6

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip) · [SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.6/FMTPlanner-V1.3.6.zip.sha256)

請將 ZIP 完整解壓縮到可寫入的新資料夾，執行 `FMTPlanner-V1.3.6.exe`。本版同時更新地圖元件，請使用整套檔案。

## 從地面端設定 Radio923

1. 釋放地端 COM 埠，開啟「初始配置 → 硬體設備（選擇性）→ FMT Radio923 設定」。
2. 選擇機載節點 1～4 其中一個，按「讀取兩端」。可分別編輯兩端，或用「同步共同參數」將地端頻率、空中速率及網路 ID 複製到機載編輯欄。
3. 按「寫入兩端並驗證」才會儲存變更。若機載端寫入未確認，程式會停止後續地端寫入。若只查看資料，按「退出並釋放」即可恢復 USB 透傳。

**無線設定需兩端搭配同套 Radio923 v1.6 韌體。** 本次只發布 FMTPlanner，未附數傳韌體、配對檔或更新工具。舊版模組仍可用 USB 讀寫本機。設定期間 USB 透傳暫停，儲存後模組會重啟。

## 介面與穩定性

- Radio923 狀態列移至地圖下方，保留左側資訊列高度。可在「配置／調試 → 軟體設定」切換顯示，程式會記住選擇。
- 遠端設定沒回覆時會另查一般通訊品質。若診斷時 USB 連線中斷或逾時，程式會釋放連線並提示重連。
- 修正同時載入地圖標記時的快取衝突，處理頁面切換和停止定位後的延遲回呼。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.6/FMT/RELEASE-AUDIT-V1.3.6.md) · [Radio923 使用說明](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.6/README-FMT.md#fmt-radio923-設定) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.6/CHANGELOG-FMT.md)
