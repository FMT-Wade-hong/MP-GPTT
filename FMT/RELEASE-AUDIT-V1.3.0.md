# FeiMaoTecPlanner V1.3.0 發布驗證

2026-12-09。Windows 可攜式套件對應標籤 `FMTPlanner-v1.3.0`，檔名為 `FMTPlanner-V1.3.0.zip`。下載頁另附 SHA-256 校驗檔。[GitHub 發布頁](https://github.com/FMT-Wade-hong/MP-GPTT/releases/tag/FMTPlanner-v1.3.0)

## 正式建置

Windows Release 建置以 .NET Framework 4.7.2 為目標，完成時有 1,349 個警告、0 個錯誤。版本來源為 `FMT/VERSION`、`MissionPlanner.csproj` 和 `Properties/AssemblyInfo.cs`。可攜式資料夾的入口為 `FMTPlanner-V1.3.0.exe`。

## 本版功能驗證

- **登入帳密。** 24 個步驟涵蓋舊版帳號升級、成功登入後關閉重開、手動登入、取消勾選、密文損壞，以及設定檔遭鎖或被其他程序寫入的情況。測試使用隔離帳號。
- **HUD 油量。** 使用 GDI 在三種視窗尺寸及 OpenGL 在 480 × 360 視窗驗證空箱、半箱、滿箱、逾時隱藏與 AS／電池之間的間距。另測試來源切換、CRC、漏包和中斷連線。
- **DroneCAN 轉送。** 經模擬序列連線傳送 1,000 筆資料（3,000 個 CAN 幀），測試八次重連與十次手動工具切換。另核對 257 種 CAN FD 負載長度與兩份參考封包。從 CAN2、節點 92 發出的 62.5% 讀值可經 MAVLink 接收並取得正確油量。

## 可攜式套件

候選 ZIP 中 311 個 EXE／DLL 的 SHA-256 均與正式建置相符。排除規則測試通過 16 個案例，涵蓋 13 個簽章、登入或測試檔案與 3 個應隨套件散布的檔案。

## 實機驗證範圍

本次使用隔離的設定與模擬遙測執行離線測試。PCB3 實機經飛控與地面數傳傳回 HUD、P400 配對模組實際寫入與斷電後保存，以及實飛中的長時間操作均待現場驗證。
