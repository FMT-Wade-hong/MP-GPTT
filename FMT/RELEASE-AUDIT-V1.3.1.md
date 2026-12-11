# FeiMaoTecPlanner V1.3.1 發布驗證

2026-12-11 在 Windows 建置 Release，目標為 .NET Framework 4.7.2。建置完成時有 1,346 個警告、0 個錯誤。可攜版入口為 `FMTPlanner-V1.3.1.exe`。

## 版本核對

Windows 檔案及組件版本皆為 `1.3.1.0`，產品版本為 `V1.3.1`。驗證涵蓋登入畫面、啟動畫面、參數存取視窗、更新檢查與錯誤回報使用的版本來源。測試使用獨立的使用者目錄。

## 第一輪離線回歸

首輪選取的 17 支測試腳本全部通過。測試採用本機 Release 建置的副本。

| 範圍 | 驗證內容 | FMT 目錄中的測試腳本 |
|---|---|---|
| 版本 | 檔案、程式標題及版本來源一致 | `Test-ReleaseVersion` |
| 飛控編號 | 19 項通訊案例與 14 項參數頁批次案例。重播從 1 改為 54 的實際回覆封包，只送出一次寫入，未重複變號 | `Test-SystemIdWrite`、`Test-SystemIdBatch` |
| 參數與 PID | 278 項下載檢查，另測試飛控回覆不同值、重新整理、切換機體與解鎖狀態下的調校 | `Test-ParameterDownload`、`Test-ParameterWriteReadback`、`Test-TuningActivation`、`Test-PageParameterRefresh` |
| 連線與數傳 | COM 掃描與取消、重連、設定工具釋放埠及 3DR／SiK 兩端設定 | `Test-SerialPortRecovery`、`Test-SerialScanRecovery`、`Test-RadioPortHandoff`、`Test-SiKSettings` |
| HUD 與穩定性 | 重繪失敗復原、切頁與重連、原始三軸更新、100 次 OpenGL 縮放與 1,000 幀 GDI 繪製 | `Test-HudRecovery`、`Test-HudBindingRecovery`、`Test-HudDefault`、`Test-CrashGuard124` |
| LOG 下載 | 漏包、逾時、取消、保留部分下載與避免覆寫同名檔案 | `Test-LogDownloadRecovery`、`Test-LogSaveLocation` |

## 實機驗證範圍

測試使用記憶體模擬連線、迴路網路與既有封包重播。未連接實體飛控或數傳。多機實體 COM 鏈路、設備斷電後的設定保存與實飛操作仍待現場驗證。
