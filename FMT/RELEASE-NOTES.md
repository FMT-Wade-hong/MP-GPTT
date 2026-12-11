# FeiMaoTecPlanner V1.3.1

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.1/FMTPlanner-V1.3.1.zip) · [下載 SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.1/FMTPlanner-V1.3.1.zip.sha256)

將 ZIP 完整解壓縮到可寫入的資料夾，再執行 `FMTPlanner-V1.3.1.exe`。

## 主要更新

- **飛控編號。** 修正變更 `MAV_SYSID` 或 `SYSID_THISMAV` 後誤報失敗的問題。飛控若用新編號回覆，程式會核對參數名稱、型別與數值。變號確認後請重新連線。
- **參數與調校。** 批次寫入會最後處理系統編號，未確認的修改會保留。從快取載入時會恢復參數型別。解鎖狀態下可調整 PID 並核對回傳值。
- **COM 與數傳。** 改善連線掃描、重連與通訊埠交接。3DR／SiK 只寫入已修改的設定，分開顯示本機與遠端的讀回及儲存結果。
- **HUD 與飛行紀錄。** 改善 HUD 重繪、切頁與重連後的資料更新，以及 LOG 下載中斷與同名檔案處理。
- **3D 地圖。** 修正開啟地圖時快速調整視窗大小，偶爾中止繪圖並退回 2D 的問題。
- **車／船模式。** STEERING 顯示「輔助駕駛」，SMART_RTL 顯示「循跡返航」。

## 操作與驗證

操作手冊補充[多個 COM 埠的連線與機體切換方式](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.1/README-FMT.md#多個-com-埠與系統編號)，包括從文字清單載入多條鏈路的範例。

本版驗證採用離線測試及模擬遙測。實體數傳、飛控與實飛操作仍待現場驗證。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.1/FMT/RELEASE-AUDIT-V1.3.1.md) · [繁體中文操作手冊](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.1/README-FMT.md) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.1/CHANGELOG-FMT.md)
