# FeiMaoTecPlanner V1.3.5

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.5/FMTPlanner-V1.3.5.zip) · [下載 SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.5/FMTPlanner-V1.3.5.zip.sha256)

將 ZIP 完整解壓縮到可寫入的新資料夾，再執行 `FMTPlanner-V1.3.5.exe`。參數下載修正包含在隨附的 DLL，升級時請使用整套檔案。

## 在 FMTPlanner 設定 Radio923

開啟 **初始配置 → 硬體設備（選擇性）→ FMT Radio923 設定**。以 USB-C 接上地面端或機載端，選擇 COM 埠後按「讀取設定」。修改時可直接輸入整數，琥珀色標出尚未寫入的項目。

![模擬 Radio923 設定頁，並排顯示讀回值、新值與通訊品質快照](https://raw.githubusercontent.com/FMT-Wade-hong/MP-GPTT/FMTPlanner-v1.3.5/FMT/ManualImages/radio923-v135.png)

「寫入並驗證」會先核對原值，寫入後再回讀比對，確認一致才要求模組重啟。若模組拒絕數值，可直接修正保留的編輯。地面端與機載端需分別設定。設定期間 USB 透傳會暫停，若只查看資料，按「退出並釋放」即可恢復。

## 查看通訊品質

- 在設定頁按「讀取通訊品質」取得快照。自動 PA 的設定值是上限，快照中的 PA 是最近發送等級。
- 恢復飛行連線後，「飛行數據」頁下方會依 Radio923 回報顯示最多四個節點的雙向 RSSI、輪詢成功率、發射等級與重送率。dBm 與 mW 為估值，缺少讀值時顯示「—」。

## 改善 MAVFTP 參數下載

修正延遲或重複封包造成已收齊的區段再次補讀。透過 115200 bps COM 埠使用 MAVLink 2 下載參數時，每塊資料由 110 改為 105 位元組，啟用簽章時為 92 位元組。此調整也適用於符合上述條件的其他數傳裝置。

## 驗證範圍

36 組回歸測試、Radio923 的 223 項通訊檢查與 46 項介面檢查均通過。GDI 與 OpenGL HUD 同時運行 180 秒，各完成 2,248 幀。重播遺失 9 個區塊的資料時，補讀請求從 128 次減至 9 次，重組內容一致。

本版使用模擬通訊與離線測試，尚未以實體飛控或數傳模組驗證本次建置，也未進行實飛測試。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.5/FMT/RELEASE-AUDIT-V1.3.5.md) · [Radio923 操作說明](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.5/README-FMT.md#fmt-radio923-設定) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.5/CHANGELOG-FMT.md)
