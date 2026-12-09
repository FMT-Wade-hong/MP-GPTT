# FeiMaoTecPlanner V1.3.0

下載 Windows 可攜式 ZIP，完整解壓縮後執行 `FMTPlanner-V1.3.0.exe`。同一發布頁附有 `.zip.sha256` 校驗檔。[下載 FMTPlanner-V1.3.0.zip](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.0/FMTPlanner-V1.3.0.zip)

- **HUD 油量。** 在空速（AS）和電池之間顯示 PCB3 油量百分比。支援不同 DroneCAN 節點編號，0% 顯示空箱，讀值中斷 3 秒後收起。右鍵選「油量遙測（DroneCAN）」可查看接收狀態、指定 CAN1／CAN2，或使用既有轉送。
- **P400 工程設定。** 可直接輸入參數，也可寫入舊手冊未列出的模式、代碼與頻率，由模組回覆結果。主副頻率表寫入前備份，寫入後逐筆讀回核對。
- **記住帳號和密碼。** 升級後勾選並成功登入一次，下次啟動會填好兩欄，按 **Sign in** 即可。密碼使用 Windows 目前使用者的金鑰加密保存。取消勾選後，再次開啟兩欄會留白。

95 組 Windows 離線測試通過。10 分鐘連續運作中，GDI 與 OpenGL 的油量 HUD 各繪製 8,349 幀。實體 PCB3、P400 及飛行器的端到端操作仍待實機驗證。[V1.3.0 發布驗證](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.0/FMT/RELEASE-AUDIT-V1.3.0.md) · [繁體中文操作手冊](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.0/README-FMT.md) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.0/CHANGELOG-FMT.md)
