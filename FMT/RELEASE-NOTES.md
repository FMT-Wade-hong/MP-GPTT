# FeiMaoTecPlanner V1.3.2

[下載 Windows 可攜版 ZIP](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.2/FMTPlanner-V1.3.2.zip) · [下載 SHA-256 校驗檔](https://github.com/FMT-Wade-hong/MP-GPTT/releases/download/FMTPlanner-v1.3.2/FMTPlanner-V1.3.2.zip.sha256)

將 ZIP 完整解壓縮到可寫入的資料夾，再執行 `FMTPlanner-V1.3.2.exe`。

## 馬達測試

- 左側清單顯示馬達位置、旋向及 Servo 輸出，右側機架圖同步標出所選馬達。解鎖與飛行最低旋轉值可直接輸入並分別寫入。
- 單顆測試後，點選實際轉動的馬達。若位置不同，先核對畫面列出的兩筆輸出，再按「套用交換」。兩筆參數會依序寫入並核對飛控回覆，若中斷請重新讀取並核對兩個通道。
- 小視窗可完整顯示四軸馬達清單。三旋翼的偏航舵機另行標示，測試順序保持不變。
- 修正等候寫入時切換 COM 可能誤送命令，以及交換期間按停止再切頁可能遺失停止要求的問題。
- 狀態列顯示目前連線、系統編號及命令未送出的原因。若連線確實為唯讀，按「取消此連線唯讀」只會變更該連線，先前的點擊不會自動重送。
- 切換 COM 或機體後更新唯讀勾選和馬達資料。縮小視窗時，設定欄和操作按鈕一起調整寬度。
- 馬達測試觸發解鎖心跳時，查詢返航點改由一般遙測流程接收回覆，減少占用通訊埠的情形。

## 韌體安裝

- 支援 ARK FMU v6X.x 和 ARK BL FMU v6X.x 辨識，顯示相符的 `ARKV6X` 與 `ARKV6X-bdshot` 選項。
- 排除 SLCAN 介面。Windows 提供 USB 位置時，飛控進入 Bootloader 後可以沿用同一插孔追蹤新的 COM 編號。

## 驗證與文件

本次使用離線資料與模擬通訊，核對 75 種內建機架及 1,314 次圖示點選，並通過 404 項穩定性檢查。尚未用本版驅動實體馬達或刷寫飛控。

[發布驗證與限制](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.2/FMT/RELEASE-AUDIT-V1.3.2.md) · [繁體中文操作手冊](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.2/README-FMT.md) · [完整更新紀錄](https://github.com/FMT-Wade-hong/MP-GPTT/blob/FMTPlanner-v1.3.2/CHANGELOG-FMT.md)
