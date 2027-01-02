using System;
using System.Globalization;
using System.Collections.Generic;

namespace PetitPlanetFpsUnlocker
{
    // Display strings only. Never rewrite user input, path fields or log records.
    internal static class Localization
    {
        private delegate void AddEntry(string key, params string[] translations);
        private static readonly Lazy<Dictionary<string,string[]>> Texts =
            new Lazy<Dictionary<string,string[]>>(BuildTable);
        internal static bool UsesSourceLanguage { get { return index == 1; } }
        internal static readonly string[] Tags = { "", "zh-CN", "en", "zh-TW", "ja", "ko" };
        internal static readonly string[] Names = { "跟随系统", "简体中文", "English", "繁體中文", "日本語", "한국어" };
        private static int index = Resolve("", CultureInfo.CurrentUICulture.Name);

        internal static int Resolve(string preference, string system)
        {
            int selected = Array.IndexOf(Tags, preference);
            if (selected > 0) return selected;
            var tag = (system ?? "").ToLowerInvariant().Split('-');
            if (tag[0] == "zh")
            {
                if (Array.IndexOf(tag, "hans") >= 0) return 1;
                if (Array.IndexOf(tag, "hant") >= 0 || Array.IndexOf(tag, "tw") >= 0 ||
                    Array.IndexOf(tag, "hk") >= 0 || Array.IndexOf(tag, "mo") >= 0) return 3;
                return 1;
            }
            if (tag[0] == "ja") return 4;
            if (tag[0] == "ko") return 5;
            return 2;
        }

        internal static void Use(AppConfig config)
        {
            index = Resolve(config.MainLanguage, CultureInfo.CurrentUICulture.Name);
        }

        private static Dictionary<string,string[]> BuildTable()
        {
            var table = new Dictionary<string,string[]>(StringComparer.Ordinal);
            AddEntry Add = table.Add;
            Add("配置损坏。选择“是”恢复已验证备份，选择“否”查看其他选项。", "Settings are damaged. Select Yes to restore a validated backup or No for more options.", "設定損毀。選擇「是」還原已驗證的備份，或選擇「否」查看其他選項。", "設定が破損しています。「はい」で確認済みのバックアップを復元し、「いいえ」で他の選択肢を表示します。", "설정이 손상되었습니다. 예를 선택하면 검증된 백업을 복원하고 아니요를 선택하면 다른 옵션을 표시합니다.");
            Add("保留损坏原件并以默认配置启动？选择“否”安全退出。", "Keep the damaged original and start with defaults? Select No to exit safely.", "保留損毀的原檔並以預設值啟動？選擇「否」安全結束。", "破損した元のファイルを残して既定値で起動しますか？「いいえ」で安全に終了します。", "손상된 원본을 보관하고 기본값으로 시작할까요? 아니요를 선택하면 안전하게 종료합니다.");
            Add("配置损坏，未找到可读取且通过校验的备份。保留原件并以默认配置启动？选择“否”安全退出。", "Settings are damaged. No readable backup passed validation. Keep the original and start with defaults? Select No to exit safely.", "設定損毀，沒有可讀且通過驗證的備份。保留原檔並以預設值啟動？選擇「否」安全結束。", "設定が破損し、有効なバックアップがありません。元のファイルを残して既定値で起動しますか？「いいえ」で安全に終了します。", "설정이 손상되었고 검증된 백업이 없습니다. 원본을 보관하고 기본값으로 시작할까요? 아니요를 선택하면 안전하게 종료합니다.");
            Add("原件已另存为 .damaged 文件。", "The original was saved as a .damaged file.", "原檔已另存為 .damaged 檔案。", "元のファイルは .damaged として保存されました。", "원본을 .damaged 파일로 저장했습니다.");
            Add("配置在恢复期间发生变化，已停止操作。", "Settings changed during recovery. Recovery stopped.", "還原時設定已變更，已停止操作。", "復元中に設定が変更されたため停止しました。", "복원 중 설정이 변경되어 중지했습니다.");
            Add("配置超限或无法重读，原件未更改，编辑已保留为草稿。", "Settings exceed the limit or cannot be read back. Original unchanged. Draft saved.", "設定過大或無法讀回，原件未變更，已保留草稿。", "設定が大きすぎるか再読込できません。元の設定を変更せず下書きを保存しました。", "설정이 너무 크거나 다시 읽을 수 없습니다. 원본을 유지하고 초안을 저장했습니다.");
            Add("配置超限或无法重读，原件未更改，草稿未能写入。", "Settings exceed the limit or cannot be read back. Original unchanged. Draft could not be saved.", "設定過大或無法讀回，原件未變更，無法保留草稿。", "設定が大きすぎるか再読込できません。元の設定は保持され、下書きの保存に失敗しました。", "설정이 너무 크거나 다시 읽을 수 없습니다. 원본은 유지되었고 초안을 저장할 수 없습니다.");
            Add("配置暂存核验失败，原件未更改。", "Staged settings failed verification. The original is unchanged.", "暫存設定未通過驗證，原檔未變更。", "一時設定の確認に失敗しました。元の設定は保持されます。", "임시 설정 검증에 실패했습니다. 원본은 유지됩니다.");
            Add("可见性监控启动失败，已保留前台目标。", "Visibility tracking failed to start. The foreground target is unchanged.", "可見度監控啟動失敗，已保留前景目標。", "表示状態の監視を開始できず、前面の目標値を維持しました。", "표시 상태 추적을 시작하지 못해 전경 목표를 유지합니다.");
            Add("路径超出缓冲区容量。", "The path exceeds the buffer capacity.", "路徑超過緩衝區容量。", "パスがバッファ容量を超えています。", "경로가 버퍼 용량을 초과합니다.");
            Add("关闭全部实例", "Close all instances", "關閉全部實例", "すべてのインスタンスを終了", "모든 인스턴스 닫기");
            Add("已取消强制结束", "Force quit cancelled", "已取消強制結束", "強制終了をキャンセルしました", "강제 종료 취소됨");
            Add("关闭未送达或未完成", "Close request undelivered or incomplete", "關閉請求未送達或未完成", "終了要求が未達または未完了です", "종료 요청 미전달 또는 미완료");
            Add("状态待确认", "Status unconfirmed", "狀態待確認", "状態未確認", "상태 미확인");
            Add("保留运行", "Kept running", "保留執行", "実行を継続", "계속 실행");
            Add("启动或接管时访问被拒，请核对文件来源和实际权限。", "Access denied during startup or attachment. Check the file source and permissions.", "啟動或接管時存取被拒，請核對檔案來源和實際權限。", "起動または接続時にアクセスが拒否されました。ファイルの入手元と権限を確認してください。", "시작 또는 연결 시 액세스가 거부되었습니다. 파일 출처와 권한을 확인하세요.");
            Add("运行时访问被拒。游戏仍在运行，监控和调帧已停止，无法重试本次会话。", "Access denied while running. The game is still running. Monitoring and FPS control stopped. This session cannot be retried.", "執行時存取被拒。遊戲仍在執行，監控和幀率調整已停止，無法重試本次工作階段。", "実行中にアクセスが拒否されました。ゲームは実行中ですが、監視と FPS 調整は停止しました。再試行できません。", "실행 중 액세스가 거부되었습니다. 게임은 실행 중이며 모니터링과 FPS 조정이 중지되었습니다. 재시도할 수 없습니다.");
            Add("运行时访问被拒。进程状态未知，监控和调帧已停止，无法重试本次会话。", "Access denied while running. Process state unknown. Monitoring and FPS control stopped. This session cannot be retried.", "執行時存取被拒。處理程序狀態未知，監控和幀率調整已停止，無法重試本次工作階段。", "実行中にアクセスが拒否されました。プロセスの状態は不明です。監視と FPS 調整を停止しました。再試行できません。", "실행 중 액세스가 거부되었습니다. 프로세스 상태를 알 수 없습니다. 모니터링과 FPS 조정이 중지되었으며 재시도할 수 없습니다.");
            Add("当前上限无法确认，请检查游戏内帧率设置。", "Current cap unknown. Check the in-game FPS settings.", "目前上限無法確認，請檢查遊戲內幀率設定。", "現在の上限は不明です。ゲーム内の FPS 設定を確認してください。", "현재 제한을 알 수 없습니다. 게임 내 FPS 설정을 확인하세요.");
            Add("上次核验的后台上限为 {0} FPS，返回前台后可能仍受限。", "The last verified background cap was {0} FPS. It may persist in the foreground.", "上次核驗的背景上限為 {0} FPS，返回前景後可能仍受限。", "最後に確認したバックグラウンドの上限は {0} FPS です。復帰後も制限が残る可能性があります。", "마지막으로 확인된 백그라운드 제한은 {0} FPS입니다. 복귀 후에도 제한될 수 있습니다.");
            Add("自行退出","Exited independently","自行退出","自動的に終了","자체 종료");
            Add("已保存，尚未应用。请重试应用。","Saved but not applied. Try Apply again.","已儲存，尚未套用。請重試套用。","保存済みです。もう一度適用してください。","저장되었습니다. 적용을 다시 시도하세요.");
            Add("已回收", "Exited and cleaned up", "已回收", "終了、解放済み", "종료 및 정리 완료");
            Add("未完成核验", "Verification incomplete", "驗證尚未完成", "確認未完了", "검증 미완료");
            Add("未完成核验，回收待确认", "Verification incomplete, cleanup pending", "尚未完成驗證，回收待確認", "確認未完了、終了を確認中", "검증 미완료, 정리 확인 대기 중");
            Add("未尝试", "Not attempted", "未嘗試", "未試行", "시도하지 않음");
            Add("已取消", "Cancelled", "已取消", "キャンセル済み", "취소됨");
            Add("已停止管理", "Management stopped", "已停止管理", "管理を停止しました", "관리 중지됨");
            Add("仍在清理", "Cleaning up", "正在清理", "終了処理中", "정리 중");
            Add("前台目标已核验", "Foreground target verified", "前景目標已驗證", "前面の目標値を確認済み", "전경 목표 확인 완료");
            Add("无法安全恢复帧率", "Could not safely restore FPS", "無法安全還原幀率", "FPS を安全に復元できません", "FPS를 안전하게 복원할 수 없음");
            Add("帧率未核验", "FPS unverified", "幀率未驗證", "FPS 未確認", "FPS 미확인");
            Add("显示恢复待确认", "Display recovery pending", "顯示還原待確認", "画面の復元を確認中", "화면 복원 대기 중");
            Add("无待处理显示恢复", "No pending display recovery", "沒有待處理的顯示還原", "保留中の画面復元なし", "대기 중인 화면 복원 없음");
            Add("显示恢复未完成", "Display recovery incomplete", "顯示還原未完成", "画面の復元が未完了", "화면 복원 미완료");

            Add("已停止管理，游戏将继续运行。", "Management stopped. The game will continue running.", "已停止管理，遊戲將繼續執行。", "管理を停止しました。ゲームは続行されます。", "관리를 중지했습니다. 게임은 계속 실행됩니다.");
            Add("帧率上限已核对为 {0} FPS", "FPS limit verified at {0} FPS", "影格速率上限已驗證為 {0} FPS", "FPS 上限を {0} FPS で確認しました", "FPS 상한이 {0} FPS로 확인되었습니다");
            Add("后台上限已核对为 {0} FPS", "Background FPS limit verified at {0} FPS", "背景上限已驗證為 {0} FPS", "バックグラウンド上限を {0} FPS で確認しました", "백그라운드 상한이 {0} FPS로 확인되었습니다");
            Add("正在核验游戏 PID {0}", "Verifying game PID {0}", "正在驗證遊戲 PID {0}", "ゲーム PID {0} を確認中", "게임 PID {0} 확인 중");
            Add("发现游戏 PID {0}，即将验证并接管。可取消自动接管。", "Found game PID {0}; verifying and attaching soon. You can cancel auto attach.", "偵測到遊戲 PID {0}，即將驗證並接管。可取消自動接管。", "ゲーム PID {0} を検出しました。確認後に接続します。自動接続をキャンセルできます。", "게임 PID {0}을(를) 감지했습니다. 확인 후 연결합니다. 자동 연결을 취소할 수 있습니다.");
            Add("正在等待 PID {0} 加载 UnityPlayer.dll…", "Waiting for PID {0} to load UnityPlayer.dll…", "正在等待 PID {0} 載入 UnityPlayer.dll…", "PID {0} が UnityPlayer.dll を読み込むのを待機中…", "PID {0}의 UnityPlayer.dll 로드를 기다리는 중…");
            Add("配置已保存，但清理临时备份失败：", "Settings saved, but cleaning up the temp backup failed: ", "設定已儲存，但清理暫存備份失敗：", "設定を保存しましたが一時バックアップの削除に失敗しました: ", "설정은 저장되었지만 임시 백업 정리에 실패했습니다: ");
            Add("[已隐藏]", "[Hidden]", "[已隱藏]", "[非表示]", "[숨김]");
            Add("共享配置发生并发冲突，已停止自动写入，请核对后重新打开。", "Concurrent conflict in shared settings. Auto-save stopped; review copies and reopen.", "共用設定發生並行衝突，已停止自動寫入，請確認後重新開啟。", "共有設定で競合が発生しました。自動保存を停止しました。コピーを確認して開き直してください。", "공유 설정에서 동시 편집 충돌이 발생했습니다. 자동 저장이 중지되었으니 사본을 확인하고 다시 여세요.");
            Add("替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：", "External change detected during replace; external version restored without overwrite. Active: ", "取代時偵測到外部變更，已還原外部版本為使用中設定，未覆寫。目前值：", "置換中に外部変更を検出したため外部版を復元し上書きしませんでした。現在値: ", "교체 중 외부 변경이 감지되어 덮어쓰지 않고 외부 버전을 복원했습니다. 현재 값: ");
            Add("替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：", "External change detected during replace; active file changed again after restore. Active: ", "取代時偵測到外部變更，還原後檔案再次變更。目前值：", "置換中に外部変更を検出しましたが復元後にファイルが再変更されました。現在値: ", "교체 중 외부 변경이 감지되었으나 복원 후 파일이 다시 변경되었습니다. 현재 값: ");
            Add("替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：", "External change detected during replace; active file was modified again by another writer and not overwritten. Active: ", "取代時偵測到外部變更，且檔案已被第三方再次修改，未回寫覆寫。目前值：", "置換中に外部変更を検出し、別の書き込みで再変更されたため上書きしませんでした。現在値: ", "교체 중 외부 변경이 감지되었고 다른 작성자가 파일을 다시 수정해 덮어쓰지 않았습니다. 현재 값: ");
            Add("替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：", "External change detected during replace; a third concurrent write occurred during restore. Not overwritten. Active: ", "取代時偵測到外部變更，還原期間出現第三次並行寫入，未再次回寫。目前值：", "置換中に外部変更を検出し復元中に3回目の競合書き込みが発生したため再書き込みしませんでした。現在値: ", "교체 중 외부 변경이 감지되었고 복원 중 세 번째 동시 쓰기가 발생해 다시 쓰지 않았습니다. 현재 값: ");
            Add("替换时检测到外部更改，但无法安全恢复外部版本（", "External change detected during replace; could not safely restore external version (", "取代時偵測到外部變更，但無法安全還原外部版本（", "置換中に外部変更を検出しましたが外部版を安全に復元できませんでした (", "교체 중 외부 변경이 감지되었으나 외부 버전을 안전하게 복원할 수 없습니다 (");
            Add("配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：", "Config file creation ran, but post-write verification could not confirm the active file. Outcome pending. Active: ", "已執行設定檔建立，但儲存後無法驗證使用中檔案，結果待確認。目前值：", "設定ファイルの作成を実行しましたが保存後の確認ができませんでした。結果は未確認です。現在値: ", "설정 파일 생성을 실행했으나 저장 후 활성 파일을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("配置替换已执行，但无法核验原备份，结果待核实。当前活动值：", "Config replacement ran, but the prior backup could not be verified. Outcome pending. Active: ", "已執行設定檔取代，但無法驗證原備份，結果待確認。目前值：", "設定の置換を実行しましたが元バックアップを確認できませんでした。結果は未確認です。現在値: ", "설정 교체를 실행했으나 이전 백업을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：", "Config replacement ran, but the active file could not be verified afterward. Outcome pending. Active: ", "已執行設定檔取代，但儲存後無法驗證使用中檔案，結果待確認。目前值：", "設定の置換を実行しましたが保存後にファイルを確認できませんでした。結果は未確認です。現在値: ", "설정 교체를 실행했으나 저장 후 활성 파일을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：", "Config replacement ran, but the current active file could not be verified. Outcome pending. Active: ", "已執行設定檔取代，但無法驗證目前使用中檔案，結果待確認。目前值：", "設定の置換を実行しましたが現在のファイルを確認できませんでした。結果は未確認です。現在値: ", "설정 교체를 실행했으나 현재 활성 파일을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：", "Config replacement ran, but the restore backup copy could not be verified. Outcome pending. Active: ", "已執行設定檔取代，但還原後無法驗證備份副本，結果待確認。目前值：", "設定の置換を実行しましたが復元後にバックアップを確認できませんでした。結果は未確認です。現在値: ", "설정 교체를 실행했으나 복원 후 백업 사본을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值：", "Config replacement ran, but the active file could not be verified after restore. Outcome pending. Active: ", "已執行設定檔取代，但還原後無法驗證使用中檔案，結果待確認。目前值：", "設定の置換を実行しましたが復元後にファイルを確認できませんでした。結果は未確認です。現在値: ", "설정 교체를 실행했으나 복원 후 활성 파일을 확인하지 못했습니다. 결과 확인 필요. 현재 값: ");
            Add("）。当前活动值：", "). Active: ", "）。目前值：", ")。現在値: ", "). 현재 값: ");
            Add("；原外部版本保存在 ", "; prior external copy: ", "；原外部版本儲存於 ", "。元の外部版: ", "; 이전 외부 버전: ");
            Add("；第三次写入保存在 ", "; third write copy: ", "；第三次寫入儲存於 ", "。3回目の書き込み: ", "; 세 번째 쓰기 사본: ");
            Add("；被替换的备份副本保存在 ", "; displaced backup copy: ", "；被取代的備份副本儲存於 ", "。置換されたバックアップ: ", "; 교체된 백업 사본: ");
            Add("；本次编辑保存在 ", "; your edit copy: ", "；本次編輯儲存於 ", "。今回の編集: ", "; 이번 편집 사본: ");
            Add("；本次编辑副本写入失败", "; failed to save your edit copy", "；本次編輯副本寫入失敗", "。今回の編集コピーの保存に失敗", "; 이번 편집 사본 저장 실패");
            Add("。已停止自动写入，请核对后重新打开。", ". Auto-save stopped; review copies and reopen.", "。已停止自動寫入，請確認後重新開啟。", "。自動保存を停止しました。コピーを確認して開き直してください。", ". 자동 저장이 중지되었으니 사본을 확인하고 다시 여세요.");
            Add("条目过多，已截断", "Too many entries; truncated", "項目過多，已截斷", "件数が多すぎるため切り詰めました", "항목이 너무 많아 잘렸습니다");
            Add("超长行已隐藏", "Oversized line hidden", "過長行已隱藏", "長すぎる行を非表示にしました", "너무 긴 줄을 숨겼습니다");
            Add("编码异常，已隐藏", "Invalid encoding; hidden", "編碼異常，已隱藏", "文字コード異常のため非表示にしました", "잘못된 인코딩으로 숨겼습니다");
            Add("格式异常，已隐藏", "Malformed line; hidden", "格式異常，已隱藏", "形式不正のため非表示にしました", "잘못된 형식의 줄을 숨겼습니다");
            Add("文件过大或已变化，请刷新", "File too large or changed; refresh", "檔案過大或已變更，請重新整理", "ファイルが大きすぎるか変更されました。更新してください", "파일이 너무 크거나 변경되었습니다. 새로 고치세요");
            Add("无法读取，请检查占用或访问权限", "Cannot read log; check locks or permissions", "無法讀取，請檢查佔用或存取權限", "読み込めません。使用状況または権限を確認してください", "읽을 수 없습니다. 잠금 또는 권한을 확인하세요");
            Add("已结束本次管理，游戏是否退出尚未确认。", "Management ended. Game exit is unconfirmed.", "已結束本次管理，遊戲是否退出尚未確認。", "管理を終了しました。ゲームの終了は未確認です。", "관리를 종료했습니다. 게임 종료 여부는 확인되지 않았습니다.");
            Add("正在停止管理…", "Stopping management…", "正在停止管理…", "管理を停止中…", "관리 중지 중…");
            Add("已请求取消，等待当前操作结束。", "Cancellation requested. Waiting for the current operation.", "已要求取消，正在等待目前操作結束。", "キャンセルを要求しました。処理完了を待っています。", "취소를 요청했습니다. 현재 작업이 끝날 때까지 기다리세요.");
            Add("已取消接管。", "Attach cancelled.", "已取消接管。", "接続をキャンセルしました。", "연결이 취소되었습니다.");
            Add("未找到运行中的游戏。", "No running game found.", "找不到正在執行的遊戲。", "実行中のゲームが見つかりません。", "실행 중인 게임이 없습니다.");
            Add("游戏已经在运行中，可以实时修改目标帧率。", "The game is running. You can adjust the FPS target now.", "遊戲正在執行，可即時調整目標影格速率。", "ゲームの実行中に目標 FPS を変更できます。", "게임 실행 중 목표 FPS를 변경할 수 있습니다.");
            Add("接管不支持独占全屏，请先在显示设置中更改模式。", "Change the display mode before attaching. Exclusive fullscreen is unsupported.", "接管不支援獨佔全螢幕，請先在顯示設定變更模式。", "排他フルスクリーンでは接続できません。表示モードを変更してください。", "독점 전체 화면에서는 연결할 수 없습니다. 표시 모드를 변경하세요.");
            Add("等待游戏模块超时或权限不足，请手动接管。", "Game module timed out or access was denied. Attach manually.", "等待遊戲模組逾時或權限不足，請手動接管。", "モジュール待機がタイムアウトしたか権限が不足しています。手動で接続してください。", "모듈 대기 시간 초과 또는 권한 부족입니다. 수동으로 연결하세요.");
            Add("自动检查正在进行，请稍后操作。", "An automatic check is in progress. Try again shortly.", "自動檢查中，請稍後再試。", "自動確認中です。しばらくお待ちください。", "자동 확인 중입니다. 잠시 후 다시 시도하세요.");
            Add("正在核验安装路径或进程，请稍后再试。", "Verifying installation path or process. Try again later.", "正在驗證路徑或程序，請稍後再試。", "パスまたはプロセスの確認中です。後でもう一度お試しください。", "경로 또는 프로세스 확인 중입니다. 잠시 후 다시 시도하세요.");
            Add("会话尚未完成清理，请稍后重试。", "Session cleanup is still running. Try again later.", "工作階段仍在清理，請稍後再試。", "セッションの後処理中です。後でお試しください。", "세션 정리 중입니다. 잠시 후 다시 시도하세요.");
            Add("停止超时，请等待现有会话清理。", "Stop timed out. Wait for session cleanup.", "停止逾時，請等待工作階段清理。", "停止がタイムアウトしました。後処理をお待ちください。", "중지 시간이 초과되었습니다. 세션 정리를 기다리세요.");
            Add("停止超时，后台清理尚未完成。请稍后再次退出。", "Stop timed out. Background cleanup continues. Try exiting later.", "停止逾時，背景仍在清理。請稍後再結束。", "停止がタイムアウトしました。後処理中です。後で再度終了してください。", "중지 시간이 초과되었습니다. 정리가 끝난 후 다시 종료하세요.");
            Add("取消操作超时，仍在等待清理。请稍后再次退出。", "Cancellation timed out. Wait for cleanup before exiting again.", "取消逾時，請等待清理後再結束。", "キャンセルがタイムアウトしました。後処理を待って再度終了してください。", "취소 시간이 초과되었습니다. 정리가 끝난 후 다시 종료하세요.");
            Add("另存副本", "Save a copy", "另存複本", "コピーを保存", "사본 저장");
            Add("另存本次设置并退出？选择“否”返回编辑。", "Save a copy and quit? Choose No to keep editing.", "另存設定並結束？選「否」繼續編輯。", "設定のコピーを保存して終了しますか？「いいえ」で編集に戻ります。", "사본을 저장하고 종료할까요? 아니요를 선택하면 편집을 계속합니다.");
            Add("接管游戏", "Attach to game", "接管遊戲", "ゲームに接続", "게임 연결");
            Add("游戏已启动，是否接管？ PID ", "Attach to the running game? PID ", "遊戲已啟動，要接管嗎？ PID ", "起動中のゲームに接続しますか？ PID ", "실행 중인 게임에 연결할까요? PID ");
            Add("核实签名", "Verify signatures", "驗證簽章", "署名を確認", "서명 확인");
            Add("仅在信任这两个文件时确认接管。", "Confirm only if you trust both files.", "僅在信任兩個檔案時確認接管。", "両方のファイルを信頼できる場合のみ接続してください。", "두 파일 모두 신뢰할 수 있을 때만 확인하세요.");
            Add("数字签名状态确认", "Confirm digital signature status", "確認數位簽章狀態", "デジタル署名の確認", "디지털 서명 확인");
            Add("已取消启动未确认数字签名状态的程序。", "Launch cancelled because the signature was not confirmed.", "未確認數位簽章，已取消啟動。", "署名が未確認のため起動をキャンセルしました。", "서명이 확인되지 않아 실행을 취소했습니다.");
            Add("config.ini 中包含异常项，已保留有效配置并对异常项恢复默认值。", "Invalid settings in config.ini were reset. Valid settings were kept.", "config.ini 的無效項目已還原預設值，有效設定已保留。", "config.ini の無効な項目のみ初期値に戻しました。", "config.ini에서 잘못된 항목만 기본값으로 복원했습니다.");
            Add(" 已保留原配置备份。", " Original settings backed up.", " 已保留原設定備份。", " 元の設定はバックアップ済みです。", " 원래 설정을 백업했습니다.");
            Add("保存共享配置失败：", "Could not save shared settings. ", "共用設定儲存失敗：", "共有設定を保存できません：", "공유 설정을 저장하지 못했습니다. ");
            Add("窗口调整失败：", "Window adjustment failed. ", "視窗調整失敗。", "ウィンドウの調整に失敗しました。", "창 조정에 실패했습니다. ");
            Add("显示设置未应用：", "Display settings were not applied. ", "未套用顯示設定。", "表示設定が適用されませんでした。", "디스플레이 설정이 적용되지 않았습니다. ");
            Add("未找到可管理的游戏窗口。", "No manageable game window found.", "找不到可管理的遊戲視窗。", "管理可能なゲームウィンドウが見つかりません。", "관리할 게임 창이 없습니다.");
            Add("无法打开 GitHub，请检查默认浏览器。", "Cannot open GitHub. Check your default browser.", "無法開啟 GitHub，請檢查預設瀏覽器。", "GitHub を開けません。既定のブラウザーをご確認ください。", "GitHub를 열 수 없습니다. 기본 브라우저를 확인하세요.");
            Add("说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。", "Choose Yes only if both PetitPlanet.exe and UnityPlayer.dll are trusted originals. This launch-only confirmation is never saved. PE, pattern, initial value and memory bounds checks still apply.", "僅在確認 PetitPlanet.exe 和 UnityPlayer.dll 均為可信原版時選「是」。僅本次啟動有效，不寫入設定，不略過 PE、特徵碼、初始值和記憶體邊界檢查。", "PetitPlanet.exe と UnityPlayer.dll が信頼できる正規ファイルの場合のみ「はい」を選択してください。確認は今回限りで保存されず、PE、パターン、初期値、メモリ境界の検証は継続されます。", "PetitPlanet.exe 및 UnityPlayer.dll이 모두 신뢰할 수 있는 원본일 때만 예를 선택하세요. 이번 실행에만 적용되며 저장되지 않습니다. PE, 패턴, 초기값, 메모리 범위 검사는 계속 적용됩니다.");
            Add("语言", "Language", "語言", "言語", "언어");
            Add("跟随系统", "System default", "依系統設定", "システム設定", "시스템 기본값");
            Add("配置冲突", "Settings conflict", "設定衝突", "設定の競合", "설정 충돌");
            Add("配置未保存", "Settings not saved", "設定未儲存", "設定が保存されていません", "설정이 저장되지 않음");
            Add("保存配置失败。", "Could not save settings.", "無法儲存設定。", "設定を保存できませんでした。", "설정을 저장하지 못했습니다.");
            Add("启动并解锁", "Launch & unlock", "啟動並解鎖", "起動して解除", "실행 및 해제");
            Add("接管已运行游戏", "Attach", "接管執行中的遊戲", "実行中のゲームに接続", "실행 중인 게임 연결");
            Add("自动接管", "Auto attach", "自動接管", "自動接続", "자동 연결");
            Add("显示配置恢复", "Restore display settings", "還原顯示設定", "表示設定の復元", "디스플레이 설정 복원");
            Add("重新识别路径", "Detect path", "重新偵測路徑", "パスを再検出", "경로 다시 찾기");
            Add("未识别到通过验证的安装路径，请手动浏览。", "No verified install path found. Browse for the game.", "找不到已驗證的安裝路徑，請手動瀏覽。", "検証済みのインストール先が見つかりません。手動で選択してください。", "확인된 설치 경로가 없습니다. 직접 찾으세요.");
            Add("已识别并验证游戏安装路径。", "Game path verified.", "遊戲安裝路徑已驗證。", "ゲームのパスを確認しました。", "게임 설치 경로를 확인했습니다.");
            Add("请输入 1–1000 的整数，按 Esc 取消。", "Enter 1–1000. Esc cancels.", "請輸入 1–1000 的整數，按 Esc 取消。", "1～1000 の整数を入力してください。Esc でキャンセル。", "1~1000 사이 정수를 입력하세요. Esc로 취소합니다.");
            Add("等待启动器启动游戏…", "Waiting for the launcher…", "正在等候啟動器啟動遊戲…", "ゲームの起動待ち…", "게임 실행 대기 중…");
            Add("已关闭自动接管。", "Auto attach off.", "已關閉自動接管。", "自動接続はオフです。", "자동 연결 해제됨.");
            Add("显示主窗口", "Show window", "顯示主視窗", "メイン画面を表示", "기본 창 표시");
            Add("快捷切换帧率", "Quick FPS", "快速切換影格速率", "FPS 切り替え", "FPS 빠른 전환");
            Add("退出程序", "Exit", "結束程式", "終了", "종료");
            Add("目标帧率，1 至 1000", "Target FPS, 1 to 1000", "目標影格速率，1 至 1000", "目標 FPS（1～1000）", "목표 FPS, 1~1000");
            Add("取消", "Cancel", "取消", "キャンセル", "취소");
            Add("正在清理", "Cleaning up", "正在清理", "整理中", "정리 중");
            Add("正在停止…", "Stopping…", "正在停止…", "停止中…", "중지 중…");
            Add("操作处理中…", "Working…", "處理中…", "処理中…", "처리 중…");
            Add("停止管理", "Stop", "停止管理", "管理を停止", "관리 중지");
            Add("已接管", "Attached", "已接管", "接続済み", "연결됨");
            Add("已启动", "Launched", "已啟動", "起動済み", "실행됨");
            Add("监控中", "Monitoring", "監控中", "監視中", "모니터링 중");
            Add("核验中", "Checking", "驗證中", "確認中", "확인 중");
            Add("指定尺寸和刷新率", "Set size and refresh rate", "指定大小與更新頻率", "サイズとリフレッシュレートを指定", "크기 및 주사율 지정");
            Add("（主） ", " (primary) ", "（主要） ", "（メイン） ", " (기본) ");
            Add("目标显示器", "Display", "目標顯示器", "表示先", "디스플레이");
            Add("保持原样", "Unchanged", "維持原狀", "変更しない", "변경 안 함");
            Add("窗口 · 自动居中", "Windowed · centered", "視窗 · 自動置中", "ウィンドウ · 自動中央配置", "창 모드 · 가운데");
            Add("无边框窗口 · 自动居中", "Borderless window · centered", "無框視窗 · 自動置中", "枠なしウィンドウ · 自動中央配置", "테두리 없는 창 · 가운데");
            Add("无边框全屏", "Borderless full screen", "無框全螢幕", "ボーダーレス全画面", "테두리 없는 전체 화면");
            Add("独占全屏请求 · 仅启动时", "Request exclusive full screen at launch", "要求獨佔全螢幕 · 僅限啟動時", "排他フルスクリーンを要求 · 起動時のみ", "독점 전체 화면 요청 · 실행 시에만");
            Add("窗口模式", "Window mode", "視窗模式", "表示モード", "창 모드");
            Add("当前模式", "Current", "目前模式", "現在の設定", "현재 모드");
            Add("低于正常", "Below normal", "低於標準", "通常以下", "보통 미만");
            Add("保持原优先级", "Unchanged", "維持優先順序", "変更しない", "변경 안 함");
            Add("高于正常", "Above normal", "高於標準", "通常以上", "보통 초과");
            Add("进程优先级", "Priority", "處理程序優先順序", "プロセス優先度", "프로세스 우선순위");
            Add("后台帧率", "Background FPS", "背景影格速率", "バックグラウンド FPS", "백그라운드 FPS");
            Add("宽度", "Width", "寬度", "幅", "너비");
            Add("高度", "Height", "高度", "高さ", "높이");
            Add("刷新率", "Refresh rate", "更新頻率", "リフレッシュレート", "주사율");
            Add("请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。", "Use integers. Width 640–32768, height 480–32768, Hz 2–2000, background FPS 1–1000.", "請輸入整數。寬 640–32768，高 480–32768，Hz 2–2000，背景 FPS 1–1000。", "整数で指定してください。幅 640～32768、高さ 480～32768、Hz 2～2000、バックグラウンド FPS 1～1000。", "정수를 입력하세요. 너비 640~32768, 높이 480~32768, Hz 2~2000, 백그라운드 FPS 1~1000.");
            Add("提示", "Notice", "提示", "お知らせ", "알림");
            Add("错误", "Error", "錯誤", "エラー", "오류");
            Add("启动失败", "Launch failed", "啟動失敗", "起動失敗", "실행 실패");
            Add("未知错误", "Unknown error", "未知錯誤", "不明なエラー", "알 수 없는 오류");
            Add("隔离测试 · 不操作游戏", "Offline test · no game access", "隔離測試 · 不操作遊戲", "オフラインテスト · ゲーム操作なし", "오프라인 테스트 · 게임 조작 없음");
            Add("已取消输入。", "Edit canceled.", "已取消輸入。", "入力を取り消しました。", "입력이 취소되었습니다.");
            Add("已接受新的目标帧率。", "Target FPS updated.", "目標影格速率已更新。", "目標 FPS を変更しました。", "목표 FPS를 변경했습니다.");
            Add("设置超出允许范围。", "Settings out of range.", "設定超出允許範圍。", "設定が範囲外です。", "설정이 범위를 벗어났습니다.");
            Add("显示器已断开，请重新打开设置并选择。", "Display disconnected. Reopen settings and select a display.", "顯示器已中斷連線。請重新開啟設定並選取。", "画面の接続が切れました。設定を開き直して選択してください。", "디스플레이 연결이 끊어졌습니다. 설정을 다시 열고 선택하세요.");
            Add("不支持此显示模式，请检查尺寸和刷新率。", "Unsupported mode. Check the size and refresh rate.", "不支援此顯示模式。請檢查大小及更新頻率。", "非対応のモードです。サイズとリフレッシュレートを確認してください。", "지원되지 않는 모드입니다. 크기와 주사율을 확인하세요.");
            Add("请选择窗口或独占模式，或允许临时切换系统显示模式。", "Choose windowed or exclusive mode, or allow temporary display changes.", "請選取視窗或獨佔模式，或允許暫時切換顯示模式。", "ウィンドウか排他モードを選択するか、一時的な表示変更を許可してください。", "창 또는 독점 모드를 선택하거나 디스플레이 모드 임시 변경을 허용하세요.");
            Add("共享配置已从外部更改，未覆盖。可保留编辑或另存副本后重新打开。", "Shared settings changed elsewhere. Nothing was overwritten. Keep your edits or save a copy and reopen.", "共用設定已由外部變更，未覆寫。請保留編輯或另存副本後重新開啟。", "共有設定が外部で変更されました。上書きせず、編集を保持するかコピーを保存して開き直してください。", "외부에서 공유 설정을 변경했습니다. 덮어쓰지 않았습니다. 편집을 유지하거나 사본을 저장하고 다시 여세요.");
            Add("写入期间共享配置已变化，未覆盖。", "Settings changed during save. Nothing was overwritten.", "儲存時共用設定已變更，未覆寫。", "保存中に設定が変更されました。上書きしていません。", "저장 중 설정이 변경되어 덮어쓰지 않았습니다.");
            Add("无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。", "Unable to check or activate a running instance. Check the system tray and both launch permissions.", "無法確認或喚醒執行中的程式，請檢查通知區域及兩次啟動的權限。", "起動中のアプリを確認または表示できません。タスクトレイと両方の起動権限を確認してください。", "실행 중인 프로그램을 확인하거나 불러올 수 없습니다. 시스템 트레이 및 두 실행 권한을 확인하세요.");
            Add("增加 1 FPS", "Increase by 1 FPS", "增加 1 FPS", "1 FPS 上げる", "1 FPS 높이기");
            Add("减少 1 FPS", "Decrease by 1 FPS", "減少 1 FPS", "1 FPS 下げる", "1 FPS 낮추기");
            Add("恢复未完成，已保留记录。", "Recovery incomplete. Record retained. ", "還原未完成，已保留記錄。", "復元未完了。記録は保持されます。", "복원이 완료되지 않아 기록이 보존되었습니다. ");
            Add("原显示器已断开，请重新连接原屏后重开工具。", "Reconnect the original display and restart this app.", "原顯示器已中斷連線，請重新連接後重開工具。", "元のモニターを再接続し、ツールを再起動してください。", "기존 모니터를 다시 연결한 후 도구를 다시 실행하세요.");
            Add("显示模式已更改，保留当前桌面。请核对显示设置，确认后再恢复原模式并重开工具。", "Display mode changed. Current desktop preserved. Verify the settings before restoring the original mode and reopening the app.", "顯示模式已變更，保留目前桌面。請確認顯示設定後再還原原模式並重開工具。", "表示モードが変更されたため、デスクトップを維持しました。設定を確認し、元のモードに戻して再起動してください。", "디스플레이 모드가 변경되어 현재 설정을 유지했습니다. 확인 후 원래 모드로 복원하고 도구를 다시 여세요.");
            Add("旧游戏仍在运行或无法确认已退出，请退出旧游戏后重开工具。", "The previous game may still be running. Exit it and reopen this app.", "舊遊戲可能仍在執行，請結束遊戲後重開工具。", "ゲームがまだ動作している可能性があります。終了後にツールを開き直してください。", "이전 게임이 실행 중일 수 있습니다. 종료한 후 도구를 다시 여세요.");
            Add("请核对原显示器、显示模式及记录访问权限后重开工具。", "Check the original display, its mode and access to recovery data, then reopen the app.", "請確認原顯示器、顯示模式與記錄存取權限後重開工具。", "元のモニター、表示モードと記録のアクセス権を確認し、ツールを開き直してください。", "원래 모니터, 모드 및 기록 접근 권한을 확인하고 다시 여세요.");
            Add("恢复记录损坏或不可读。请备份 %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat 并反馈。", "Recovery data is corrupt or unreadable. Back up %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat and report this issue.", "還原記錄損毀或無法讀取。請備份 %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat 並回報。", "復元記録が破損しているか読めません。%LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat をバックアップし、報告してください。", "복원 기록이 손상되었거나 읽을 수 없습니다. %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat 파일을 백업하고 제보하세요.");
            Add("记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。", "Display, window and priority changes may be blocked until recovery. Check the session for FPS monitoring status.", "問題解決前，顯示、視窗或優先順序調整可能無法套用。請查看目前工作階段的 FPS 監控狀態。", "復元まで表示・ウィンドウ・優先度を変更できない場合があります。FPS 監視は現在のセッションで確認してください。", "복원 전까지 디스플레이, 창 또는 우선순위 변경이 제한될 수 있습니다. FPS 상태는 현재 세션에서 확인하세요.");
            Add("已清理上次会话并核对原显示配置。", "Previous session cleaned up. Display settings verified.", "已清理上次工作階段並確認原顯示設定。", "前回のセッションを終了して表示設定を確認しました。", "이전 세션을 정리하고 디스플레이 설정을 확인했습니다.");
            Add("游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。", "Game process created but not attached. If the game is running, select Attach.", "已建立遊戲處理程序，但工具尚未接管。若遊戲仍在執行，可選取「接管執行中的遊戲」。", "ゲームが起動しましたが未接続です。実行中なら「実行中のゲームに接続」を選んでください。", "게임 프로세스가 생성되었으나 연결되지 않았습니다. 게임이 실행 중이면 ‘실행 중인 게임 연결’을 선택하세요.");
            Add("主页", "Home", "首頁", "ホーム", "홈");
            Add("帧率控制", "Frame rate", "影格速率控制", "フレームレート", "프레임 속도");
            Add("游戏", "Game", "遊戲", "ゲーム", "게임");
            Add("显示与窗口", "Display & window", "顯示與視窗", "画面とウィンドウ", "디스플레이 및 창");
            Add("自动化", "Automation", "自動化", "自動化", "자동화");
            Add("日志", "Logs", "記錄", "ログ", "로그");
            Add("设置", "Settings", "設定", "設定", "설정");
            Add("设置将在下次启动或接管时应用。", "Changes apply on the next launch or attach.", "設定將在下次啟動或接管時套用。", "設定は次回の起動時または接続時に適用されます。", "다음 실행 또는 연결 시 설정이 적용됩니다.");
            Add("显示设置未完全应用。已保留配置，下次启动或接管时重试。", "Display changes were not fully applied. Settings were kept for the next launch or attach.", "顯示設定未完全套用。設定已保留，將在下次啟動或接管時重試。", "表示設定の一部を適用できませんでした。設定は保持され、次の起動時または接続時に再試行します。", "디스플레이 설정 일부가 적용되지 않았습니다. 저장된 설정은 다음 실행 또는 연결 시 다시 시도됩니다.");
            Add("访问被拒绝，已停止监控。", "Access denied. Monitoring stopped. ", "存取遭拒，已停止監控。", "アクセスが拒否され、監視を停止しました。", "접근이 거부되어 모니터링을 중지했습니다. ");
            Add("受控错误详情，未执行真实进程操作。", "Simulated error. No game process was accessed. ", "模擬錯誤，未操作實際遊戲程序。", "テスト用エラーです。実際のプロセスは操作していません。", "테스트 오류입니다. 실제 게임 프로세스를 조작하지 않았습니다. ");
            Add("侧栏", "Sidebar", "側邊欄", "サイドバー", "사이드바");
            Add("查看详情", "Details", "檢視詳細資料", "詳細", "자세히");
            Add("目标帧率", "Target FPS", "目標影格速率", "目標 FPS", "목표 FPS");
            Add("调整帧率", "Adjust FPS", "調整影格速率", "FPS を調整", "FPS 조정");
            Add("当前会话", "Current session", "目前工作階段", "現在のセッション", "현재 세션");
            Add("状态", "Status", "狀態", "状態", "상태");
            Add("核验上限", "Verified limit", "已驗證的上限", "確認済み上限", "확인된 상한");
            Add("进程 ID", "Process ID", "處理程序 ID", "プロセス ID", "프로세스 ID");
            Add("可见性", "Visibility", "可見度", "表示状態", "표시 상태");
            Add("后台上限", "Background limit", "背景上限", "バックグラウンド上限", "백그라운드 상한");
            Add("最近一次核验的上限不代表渲染帧率。", "The last verified limit may differ from the rendered FPS.", "上次驗證的上限不代表實際繪製的影格速率。", "最後に確認した上限は実際の描画 FPS と異なる場合があります。", "최근 확인한 상한은 실제 렌더링 FPS와 다를 수 있습니다.");
            Add("如帧率受限，可检查游戏内的垂直同步设置。", "If FPS is capped, check VSync in the game settings.", "如果影格速率受限，請檢查遊戲內的垂直同步設定。", "FPS が制限される場合は、ゲーム内の垂直同期設定をご確認ください。", "FPS가 제한되면 게임 내 수직 동기화 설정을 확인하세요.");
            Add("精确输入", "Exact FPS", "精確輸入", "数値入力", "직접 입력");
            Add("精确目标帧率", "Exact target FPS", "精確目標影格速率", "目標 FPS の数値", "정확한 목표 FPS");
            Add("1 至 1000 的整数，Enter 应用，Esc 取消", "Enter 1–1000. Enter applies, Esc cancels.", "1 至 1000 的整數，Enter 套用，Esc 取消", "1～1000 の整数。Enter で適用、Esc で取消", "정수 1~1000. Enter로 적용, Esc로 취소");
            Add("请输入 1–1000 的整数。按 Esc 取消本次输入。", "Enter an integer from 1 to 1000. Esc cancels this edit.", "請輸入 1–1000 的整數。按 Esc 取消輸入。", "1～1000 の整数を入力してください。Esc で取り消します。", "1~1000 사이의 정수를 입력하세요. Esc로 취소합니다.");
            Add("目标帧率预设", "FPS presets", "預設影格速率", "FPS プリセット", "FPS 프리셋");
            Add("游戏与引擎", "Game and engine", "遊戲與引擎", "ゲームとエンジン", "게임 및 엔진");
            Add("选择 PetitPlanet.exe", "Choose PetitPlanet.exe", "選取 PetitPlanet.exe", "PetitPlanet.exe を選択", "PetitPlanet.exe 선택");
            Add("游戏主程序路径", "Game executable path", "遊戲執行檔路徑", "ゲーム実行ファイルのパス", "게임 실행 파일 경로");
            Add("编辑路径后移出焦点进行检查", "Leave the path field to check it", "編輯路徑後移開焦點以檢查", "パス欄から離れると確認します", "경로를 수정하고 다른 곳을 클릭하면 확인합니다");
            Add("浏览…", "Browse…", "瀏覽…", "参照…", "찾아보기…");
            Add("重新识别", "Detect again", "重新偵測", "再検出", "다시 찾기");
            Add("启动参数（可选）", "Launch options (optional)", "啟動參數（選填）", "起動引数（任意）", "실행 인수(선택)");
            Add("此处为路径预览。启动及接管时会重新验证文件与会话身份，独占全屏不支持接管。", "Path preview only. Files and session identity are checked again on launch or attach. Exclusive full screen cannot be attached.", "此處僅預覽路徑。啟動或接管時會再次驗證檔案和工作階段身分。獨佔全螢幕不支援接管。", "パスのプレビューです。起動・接続時にファイルとセッションを再確認します。排他フルスクリーンには接続できません。", "경로 미리 보기입니다. 실행 및 연결 시 파일과 세션을 다시 확인합니다. 독점 전체 화면에는 연결할 수 없습니다.");
            Add("显示器与窗口", "Monitor and window", "顯示器與視窗", "モニターとウィンドウ", "모니터 및 창");
            Add("窗口尺寸限制在目标工作区内。独占全屏只在启动时请求，不支持接管，实际模式由游戏决定。", "The window fits the work area. Exclusive mode is requested only on launch and cannot be attached. The game decides the final mode.", "視窗限制於目標工作區內。獨佔全螢幕僅限啟動時要求，不支援接管。實際模式由遊戲決定。", "ウィンドウは作業領域内に収まります。排他モードは起動時のみ要求でき、接続には非対応です。実際のモードはゲームが決めます。", "창은 작업 영역 내로 제한됩니다. 독점 모드는 실행 시에만 요청할 수 있고 연결은 불가능합니다. 실제 모드는 게임이 결정합니다.");
            Add("尺寸与刷新率", "Size and refresh rate", "大小與更新頻率", "サイズとリフレッシュレート", "크기 및 주사율");
            Add("刷新率 (Hz)", "Refresh rate (Hz)", "更新頻率 (Hz)", "リフレッシュレート (Hz)", "주사율 (Hz)");
            Add("临时切换系统显示模式", "Temporarily change the display mode", "暫時切換系統顯示模式", "表示モードを一時的に変更", "디스플레이 모드 임시 변경");
            Add("指定尺寸后可选择是否切换桌面分辨率和刷新率。结束管理时尝试恢复原模式。", "After setting the size, you can also change desktop resolution and refresh rate. The tool attempts to restore them when management stops.", "指定大小後可選擇是否切換桌面解析度與更新頻率。停止管理時會嘗試還原。", "サイズを指定すると解像度とリフレッシュレートも変更できます。管理終了時に元の設定への復元を試みます。", "크기를 지정한 후 바탕 화면 해상도와 주사율도 변경할 수 있습니다. 관리 종료 시 복원을 시도합니다.");
            Add("检测到游戏启动后按现有规则核验。独占全屏不支持接管。", "The game is verified when detected. Exclusive full screen cannot be attached.", "偵測到遊戲啟動後會進行驗證。獨佔全螢幕不支援接管。", "ゲーム起動時に確認を行います。排他フルスクリーンには接続できません。", "게임 실행을 감지하면 검증합니다. 독점 전체 화면에는 연결할 수 없습니다.");
            Add("开", "On", "開啟", "オン", "켜짐");
            Add("关", "Off", "關閉", "オフ", "꺼짐");
            Add("自动接管即时保存。以下项目在下次启动或接管时生效。失去焦点不代表游戏不可见。", "Auto attach is saved immediately. Options below apply on next launch or attach. Losing focus alone does not hide the game.", "自動接管會立即儲存。以下項目於下次啟動或接管時生效。失去焦點不代表遊戲不可見。", "自動接続はすぐ保存されます。以下は次の起動・接続から有効です。フォーカスを失っても非表示とは限りません。", "자동 연결은 즉시 저장됩니다. 아래 항목은 다음 실행 또는 연결 시 적용됩니다. 포커스를 잃어도 게임은 보일 수 있습니다.");
            Add("进程", "Process", "處理程序", "プロセス", "프로세스");
            Add("后台帧率上限 (FPS)", "Background FPS limit (FPS)", "背景影格速率上限 (FPS)", "バックグラウンド FPS 上限 (FPS)", "백그라운드 FPS 상한 (FPS)");
            Add("1 至 1000 的整数，Enter 或失焦应用", "Integer from 1 to 1000, Enter or blur to apply", "1 至 1000 的整數，Enter 或失焦時套用", "1～1000 の整数、Enter またはフォーカス解除で適用", "1~1000 정수, Enter 또는 포커스 해제 시 적용");
            Add("启用后才应用后台上限。下次启动或接管时生效；失去焦点不代表游戏不可见，重新可见时恢复目标值。", "Enable to apply the background limit. Applies on next launch or attach; losing focus alone does not hide the game, and the target returns when visible.", "啟用後才套用背景上限。下次啟動或接管時生效；失去焦點不代表遊戲不可見，重新可見時還原目標值。", "有効時のみ上限を適用します。次の起動・接続から有効で、フォーカスを失っても非表示とは限らず、表示時に目標値へ戻します。", "활성화 시에만 상한을 적용합니다. 다음 실행 또는 연결 시 적용되며, 포커스를 잃어도 보이지 않는 것은 아니며 다시 보이면 목표값으로 복원됩니다.");
            Add("以下项目在下次启动或接管时生效。", "Options below apply on next launch or attach.", "以下項目於下次啟動或接管時生效。", "以下は次の起動・接続から有効です。", "아래 항목은 다음 실행 또는 연결 시 적용됩니다.");
            Add("游戏不可见时降低帧率", "Reduce FPS when hidden", "遊戲不可見時降低影格速率", "非表示時に FPS を下げる", "게임이 보이지 않을 때 FPS 낮추기");
            Add("上限 (FPS)", "Limit (FPS)", "上限 (FPS)", "上限 (FPS)", "상한 (FPS)");
            Add("启用后才应用后台上限。游戏重新可见时恢复目标值。", "Enable to apply the background limit. The target returns when the game becomes visible.", "啟用後才套用背景上限。遊戲重新可見時還原目標值。", "有効時のみ上限を適用し、ゲームが表示されると目標値に戻します。", "활성화 시에만 상한을 적용합니다. 게임이 다시 보이면 목표값으로 복원합니다.");
            Add("退出行为", "On exit", "結束時", "終了時", "종료 동작");
            Add("游戏退出并完成恢复后关闭工具", "Close the app after game exit and restoration", "遊戲結束且完成還原後關閉工具", "ゲーム終了と復元の後にツールを閉じる", "게임 종료 및 복원 후 도구 닫기");
            Add("诊断与配置", "Diagnostics and settings", "診斷與設定", "診断と設定", "진단 및 설정");
            Add("重试保存", "Retry save", "重試儲存", "保存を再試行", "저장 재시도");
            Add("另存本次设置副本", "Save a copy of these settings", "另存這次設定的副本", "設定のコピーを保存", "현재 설정 사본 저장");
            Add("托盘行为", "System tray", "通知區域", "タスクトレイ", "시스템 트레이");
            Add("启动后最小化到托盘", "Minimize to tray after launch", "啟動後縮小至通知區域", "起動後にトレイに最小化", "실행 후 트레이로 최소화");
            Add("关闭时隐藏到托盘", "Hide in tray on close", "關閉時隱藏至通知區域", "閉じるときにトレイに格納", "닫을 때 트레이로 숨기기");
            Add("关于", "About", "關於", "バージョン情報", "정보");
            Add("农场图标", "Farm icon", "農場圖示", "農場アイコン", "농장 아이콘");
            Add("Windows 10 build 19041+ x64 · .NET 10 Runtime x64 · Windows App Runtime 2.7.2 x64（验证版本）", "Windows 10 build 19041+ x64 · .NET 10 Runtime x64 · Windows App Runtime 2.7.2 x64 (tested)", "Windows 10 build 19041+ x64 · .NET 10 Runtime x64 · Windows App Runtime 2.7.2 x64（已驗證）", "Windows 10 build 19041+ x64 · .NET 10 Runtime x64 · Windows App Runtime 2.7.2 x64（確認済み）", "Windows 10 build 19041+ x64 · .NET 10 Runtime x64 · Windows App Runtime 2.7.2 x64(검증됨)");
            Add("尚未读取引擎信息。", "Engine information not loaded yet.", "尚未讀取引擎資訊。", "エンジン情報は未取得です。", "엔진 정보를 아직 읽지 않았습니다.");
            Add("模拟界面 · 未连接游戏", "Preview · Game disconnected", "模擬介面 · 未連線至遊戲", "プレビュー · ゲーム未接続", "미리 보기 · 게임 연결 안 됨");
            Add("模拟引擎信息 · 未进行文件校验或签名检查。", "Simulated engine · Files and signatures unchecked.", "模擬引擎資訊 · 未驗證檔案或簽章。", "模擬エンジン情報 · ファイルや署名は未検証。", "모의 엔진 정보 · 파일 및 서명 미확인.");
            Add("正在退出", "Exiting", "正在結束", "終了処理中", "종료 중");
            Add("正在停止", "Stopping", "正在停止", "停止中", "중지 중");
            Add("目标调整后，请以最新核验上限为准。", "After a change, check the latest verified limit.", "調整後請查看最新驗證上限。", "変更後は確認済みの上限をご覧ください。", "변경 후 최신 상한을 확인하세요.");
            Add("本次管理已暂停。", "Session paused.", "工作階段已暫停。", "管理を一時停止しました。", "관리가 일시 중지되었습니다.");
            Add("正在处理，请稍候…", "Working, please wait…", "處理中，請稍候…", "処理中です…", "처리 중입니다…");
            Add("路径已识别", "Path detected", "已偵測到路徑", "パスを検出", "경로 찾음");
            Add("请选择路径", "Select a path", "請選取路徑", "パスを選択", "경로 선택");
            Add("路径待检查", "Path check pending", "路徑待檢查", "パス未確認", "경로 확인 대기 중");
            Add("  ·  文件信任按会话核验", "  ·  Files verified per session", "  ·  每次工作階段均驗證檔案", "  ·  セッションごとにファイルを確認", "  ·  세션마다 파일 검증");
            Add("重新监控", "Resume", "重新監控", "監視を再開", "모니터링 재개");
            Add("结束管理", "End session", "結束管理", "管理を終了", "관리 종료");
            Add("游戏可见性   ", "Game visibility   ", "遊戲可見度   ", "ゲームの表示状態   ", "게임 표시 상태   ");
            Add("保存冲突 · 请查看诊断", "Save conflict · See diagnostics", "儲存衝突 · 請查看診斷", "保存が競合しました · 診断を確認", "저장 충돌 · 진단 확인");
            Add("外部配置已更改，请核对副本后重新打开工具，不会自动覆盖。", "Settings changed externally. Review the saved copy and reopen the app; nothing will be overwritten automatically.", "外部設定已變更，請確認副本後重新開啟工具，不會自動覆寫。", "外部で設定が変更されました。保存コピーを確認して開き直してください。自動上書きしません。", "외부 설정이 변경되었습니다. 사본을 확인하고 다시 여세요. 자동으로 덮어쓰지 않습니다.");
            Add("当前没有待重试的修改，请重新选择需要更改的选项。", "No pending edit to retry. Please re-select the option you want to change.", "目前沒有待重試的變更，請重新選取要變更的選項。", "再試行する保留中の変更はありません。変更したい項目を選び直してください。", "재시도할 변경 사항이 없습니다. 변경할 옵션을 다시 선택하세요.");
            Add("核验已停止，未绕过权限检查。", "Verification stopped. Permission checks are required.", "驗證已停止，未略過權限檢查。", "検証を停止しました。権限確認は省略できません。", "검증이 중지되었습니다. 권한 검사는 필수입니다.");
            Add("会话期间路径和启动参数不可改。", "Path and launch options are locked during a session.", "工作階段中無法變更路徑或啟動參數。", "管理中はパスや起動引数を変更できません。", "세션 중 경로 및 실행 인수를 변경할 수 없습니다.");
            Add("独占全屏仅可启动，不能接管。", "Exclusive full screen is launch only.", "獨佔全螢幕僅限啟動，不支援接管。", "排他全画面は起動時のみ設定できます。", "독점 전체 화면은 실행 시에만 가능합니다.");
            Add("请先修正输入。", "Correct the input first.", "請先修正輸入。", "入力を修正してください。", "입력을 먼저 수정하세요.");
            Add("等待保存…", "Save pending…", "等候儲存…", "保存待ち…", "저장 대기 중…");
            Add("已启用自动接管", "Auto attach on", "已啟用自動接管", "自動接続はオンです", "자동 연결 켜짐");
            Add("自动接管已关闭", "Auto attach off", "自動接管已關閉", "自動接続はオフです", "자동 연결 꺼짐");
            Add("未保存的设置", "Unsaved settings", "未儲存的設定", "未保存の設定", "저장되지 않은 설정");
            Add("设置未保存", "Settings not saved", "設定未儲存", "設定は未保存です", "설정이 저장되지 않음");
            Add("未识别到安装路径，请手动浏览。", "Installation not found. Browse manually.", "找不到安裝路徑，請手動瀏覽。", "インストール先を手動で選択してください。", "설치 경로를 직접 찾으세요.");
            Add("本地日志", "Local logs", "本機記錄", "ローカルログ", "로컬 로그");
            Add("自动刷新", "Auto refresh", "自動重新整理", "自動更新", "자동 새로 고침");
            Add("刷新", "Refresh", "重新整理", "更新", "새로 고침");
            Add("日志来源", "Log source", "記錄來源", "ログ取得元", "로그 원본");
            Add("全部来源", "All files", "所有來源", "すべて", "모든 파일");
            Add("当前", "Current", "目前", "現在", "현재");
            Add("轮转", "Rotated", "輪替", "過去", "이전");
            Add("级别", "Level", "層級", "レベル", "수준");
            Add("全部级别", "All levels", "所有層級", "全レベル", "모든 수준");
            Add("日期 UTC", "Date UTC", "日期 UTC", "日付 UTC", "날짜 UTC");
            Add("日期前缀", "Date prefix", "日期前置詞", "日付の先頭", "날짜 접두사");
            Add("版本", "Version", "版本", "バージョン", "버전");
            Add("搜索已脱敏内容", "Search redacted logs", "搜尋已去識別化的內容", "マスク済みログを検索", "개인 정보 제거된 로그 검색");
            Add("关键词", "Keyword", "關鍵字", "キーワード", "키워드");
            Add("清除筛选", "Clear", "清除篩選", "解除", "초기화");
            Add("跟随末尾", "Follow", "追蹤結尾", "末尾へ", "끝으로");
            Add("脱敏日志", "Redacted logs", "去識別化記錄", "マスク済みログ", "개인 정보 제거된 로그");
            Add("复制选中", "Copy selection", "複製選取項", "選択分をコピー", "선택 복사");
            Add("复制筛选结果", "Copy results", "複製篩選結果", "結果をコピー", "결과 복사");
            Add("脱敏导出…", "Export redacted…", "去識別化後匯出…", "マスクして出力…", "가리고 내보내기…");
            Add("打开原文件…", "Open raw file…", "開啟原始檔…", "元ファイルを開く…", "원본 열기…");
            Add("打开目录…", "Open folder…", "開啟資料夾…", "フォルダーを開く…", "폴더 열기…");
            Add("时间为 UTC。筛选不影响记录级别。分享前请再检查是否含有个人信息。", "Times use UTC. Filters do not affect logging. Check for personal information before sharing.", "時間為 UTC。篩選不影響記錄層級。分享前請確認是否含有個人資訊。", "時刻は UTC です。フィルターは記録レベルに影響しません。共有前に個人情報をご確認ください。", "UTC 시간입니다. 필터는 기록 수준에 영향을 주지 않습니다. 공유 전 개인 정보를 확인하세요.");
            Add(" 条", " entries", " 筆", " 件", "건");
            Add("读取失败，请重试。", "Read failed. Try again.", "讀取失敗，請重試。", "読み込みに失敗しました。再試行してください。", "읽기에 실패했습니다. 다시 시도하세요.");
            Add("没有可复制的记录。", "No entries to copy.", "沒有可複製的記錄。", "コピーする記録がありません。", "복사할 항목이 없습니다.");
            Add("已复制脱敏内容。", "Redacted text copied.", "已複製去識別化內容。", "マスク済みの内容をコピーしました。", "개인 정보를 제거하고 복사했습니다.");
            Add("复制失败，请检查剪贴板。", "Copy failed. Check the clipboard.", "複製失敗，請檢查剪貼簿。", "クリップボードを確認してください。", "복사 실패. 클립보드를 확인하세요.");
            Add("已导出。", "Exported.", "已匯出。", "出力しました。", "내보냈습니다.");
            Add("无法保存，请选用可写目录和未使用的文件名。", "Choose a writable folder and a new filename.", "請選擇可寫入的資料夾和新檔名。", "書き込めるフォルダーと新しい名前を指定してください。", "쓰기가 가능한 폴더와 새 파일 이름을 선택하세요.");
            Add("原始日志可能包含路径、身份或启动参数，确认打开？", "Raw logs may include paths, identities or launch options. Open anyway?", "原始記錄可能含有路徑、身分或啟動參數，確定開啟？", "元ログにはパス、識別情報や起動引数が含まれる場合があります。開きますか？", "원본 로그에는 경로, 신원 또는 실행 인수가 포함될 수 있습니다. 여시겠습니까?");
            Add("隐私提醒", "Privacy notice", "隱私權提醒", "プライバシーの確認", "개인 정보 안내");
            Add("打开失败，请检查文件和默认应用。", "Could not open. Check the file and default app.", "無法開啟，請檢查檔案與預設應用程式。", "ファイルと既定のアプリを確認してください。", "파일과 기본 앱을 확인하세요.");
            Add("正在启动", "Launching", "正在啟動", "起動中", "실행 중");
            Add("正在核验", "Verifying", "正在驗證", "確認中", "검증 중");
            Add("正在结束", "Finishing", "正在結束", "終了処理中", "종료 중");
            Add("监控异常", "Monitoring error", "監控異常", "監視エラー", "모니터링 오류");
            Add("已停止", "Stopped", "已停止", "停止済み", "중지됨");
            Add("游戏已退出", "Game exited", "遊戲已結束", "ゲーム終了", "게임 종료됨");
            Add("已退出", "Exited", "已結束", "終了済み", "종료됨");
            Add("未配置", "Not configured", "尚未設定", "未設定", "미설정");
            Add("就绪", "Ready", "就緒", "準備完了", "준비됨");
            Add("待核验", "Pending verification", "待驗證", "確認待ち", "검증 대기 중");
            Add("未核验", "Not verified", "尚未驗證", "未確認", "미검증");
            Add("可见", "Visible", "可見", "表示", "표시됨");
            Add("不可见", "Hidden", "不可見", "非表示", "숨김");
            Add("未知", "Unknown", "未知", "不明", "알 수 없음");
            Add("已有主版或 Lite 在运行，请检查系统托盘。", "Another edition is running. Check the system tray.", "主版或 Lite 已在執行，請查看通知區域。", "通常版または Lite が起動中です。トレイを確認してください。", "기본 버전 또는 Lite가 실행 중입니다. 시스템 트레이를 확인하세요.");
            Add("导出脱敏日志，请使用新文件名", "Export redacted logs under a new name", "匯出去識別化記錄，請使用新檔名", "マスク済みログを新しい名前で出力", "새 이름으로 개인 정보를 제거한 로그 내보내기");
            Add("导出脱敏日志", "Export redacted logs", "匯出去識別化記錄", "マスク済みログの出力", "개인 정보 제거 로그 내보내기");
            Add("文件已存在，请改用新文件名。", "File exists. Choose a new name.", "檔案已存在，請改用新檔名。", "ファイルがあります。新しい名前にしてください。", "이미 있는 파일입니다. 새 파일 이름을 지정하세요.");
            Add("文本", "Text", "文字", "テキスト", "텍스트");
            Add("无法注册系统会话通知。", "Could not register session notifications.", "無法註冊系統工作階段通知。", "セッション通知を登録できませんでした。", "시스템 세션 알림을 등록하지 못했습니다.");
            Add("无法创建系统托盘图标，已保留窗口和任务栏入口。", "Could not create the system tray icon. Keeping the window and taskbar entry visible.", "無法建立系統匣圖示，已保留視窗與工作列項目。", "通知領域アイコンを作成できませんでした。ウィンドウとタスクバー表示を維持します。", "시스템 트레이 아이콘을 만들지 못했습니다. 창과 작업 표시줄 항목을 유지합니다.");
            Add("后台帧率请输入 1–1000 的整数。", "Use a whole number from 1 to 1000 for background FPS.", "背景 FPS 請輸入 1–1000 的整數。", "バックグラウンド FPS は 1～1000 の整数を入力してください。", "백그라운드 FPS는 1~1000 사이의 정수를 입력하세요.");
            Add("请填写整数。宽 640–32768，高 480–32768，Hz 2–2000。", "Use integers. Width 640–32768, height 480–32768, Hz 2–2000.", "請輸入整數。寬 640–32768，高 480–32768，Hz 2–2000。", "整数を入力してください。幅 640～32768、高さ 480～32768、Hz 2～2000。", "정수를 입력하세요. 너비 640~32768, 높이 480~32768, Hz 2~2000.");
            Add("以下项目在下次启动或接管时生效。失去焦点不代表游戏不可见。", "Options below apply on next launch or attach. Losing focus alone does not hide the game.", "以下項目於下次啟動或接管時生效。失去焦點不代表遊戲不可見。", "以下は次の起動・接続から有効です。フォーカスを失っても非表示とは限りません。", "아래 항목은 다음 실행 또는 연결 시 적용됩니다. 포커스를 잃어도 게임은 보일 수 있습니다.");
            Add("保存配置失败：", "Could not save settings. ", "無法儲存設定：", "設定を保存できません：", "설정을 저장하지 못했습니다. ");
            Add("本次设置已另存到配置目录：", "Saved a copy to the settings folder: ", "已將這次設定另存至設定資料夾：", "設定のコピーを保存しました: ", "설정을 폴더에 사본으로 저장했습니다: ");
            Add("已应用所选设置。", "Selected settings applied.", "已套用所選設定。", "選択した設定を適用しました。", "선택한 설정을 적용했습니다.");
            Add("优先级调整失败或不受支持，帧率监控继续。", "Priority adjustment failed or is unsupported. FPS monitoring continues.", "優先順序調整失敗或不支援，影格速率監控繼續。", "優先度の変更に失敗したか非対応です。FPS 監視は続行します。", "우선순위 조정에 실패했거나 지원되지 않습니다. FPS 모니터링은 계속됩니다.");
            Add("优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。", "Priority adjustment failed or is unsupported. FPS monitoring continues. Your setting is saved and will retry on the next launch or attach.", "優先順序調整失敗或不支援，影格速率監控繼續。設定已保留，將於下次啟動或接管時重試。", "優先度の変更に失敗したか非対応です。FPS 監視は続行します。設定は保持され、次回起動または接続時に再試行します。", "우선순위 조정에 실패했거나 지원되지 않습니다. FPS 모니터링은 계속됩니다. 설정은 유지되며 다음 실행 또는 연결 시 다시 시도합니다.");
            Add("已请求 Unity 独占全屏，实际模式需在游戏中确认。", "Requested Unity exclusive full screen. Verify the active mode in the game.", "已要求 Unity 獨佔全螢幕，請於遊戲內確認實際模式。", "Unity 排他フルスクリーンを要求しました。実際のモードはゲーム内でご確認ください。", "Unity 독점 전체 화면을 요청했습니다. 실제 모드는 게임 내에서 확인하세요.");
            Add("放弃未保存的帧率、显示与自动化编辑并退出？", "Discard unsaved frame rate, display and automation changes and exit?", "要放棄尚未儲存的影格速率、顯示與自動化變更並結束嗎？", "保存していないフレームレート・表示・自動化の変更を破棄して終了しますか？", "저장하지 않은 프레임 속도, 디스플레이 및 자동화 설정을 버리고 종료할까요?");
            Add("引擎信息：", "Engine: ", "引擎資訊：", "エンジン情報：", "엔진 정보: ");
            Add("已登记版本", "registered version", "已登記版本", "登録済みバージョン", "등록된 버전");
            Add("未登记版本", "unregistered version", "未登記版本", "未登録バージョン", "미등록 버전");
            Add("特征码已就绪", "signature ready", "特徵碼已就緒", "シグネチャ準備完了", "시그니처 준비됨");
            Add("游戏界面", "Game HUD", "遊戲介面", "ゲーム HUD", "게임 HUD");
            Add("隐藏或恢复主 HUD。快捷键仅在游戏前台生效，多开时仅控制主实例。", "Hide or restore the main HUD. The shortcut works only when the game is in the foreground, and controls only the primary instance in multi-account mode.", "隱藏或還原主 HUD。快速鍵僅於遊戲前景生效，多開時僅控制主實例。", "メイン HUD を非表示または復元します。ショートカットはゲームが前面にある時のみ有効で、多重起動時はメインインスタンスのみ制御します。", "메인 HUD를 숨기거나 복원합니다. 단축키는 게임이 포그라운드에 있을 때만 작동하며, 다중 실행 시 기본 인스턴스만 제어합니다.");
            Add("连接并同步", "Connect & sync", "連線並同步", "接続して同期", "연결 및 동기화");
            Add("重新同步状态", "Resync status", "重新同步狀態", "状態を再同期", "상태 다시 동기화");
            Add("隐藏主 HUD", "Hide main HUD", "隱藏主 HUD", "メイン HUD を隠す", "메인 HUD 숨기기");
            Add("恢复主 HUD", "Restore main HUD", "還原主 HUD", "メイン HUD を復元", "메인 HUD 복원");
            Add("恢复显示", "Restore display", "還原顯示", "表示を復元", "표시 복원");
            Add("前台快捷键", "Foreground hotkey", "前景快速鍵", "前面表示ショートカット", "포그라운드 단축키");
            Add("主 HUD 前台快捷键", "Main HUD foreground hotkey", "主 HUD 前景快速鍵", "メイン HUD 前面ショートカット", "메인 HUD 포그라운드 단축키");
            Add("聚焦输入框后按新快捷键即可修改。", "Focus the field and press a new shortcut to change.", "聚焦輸入框後按新快速鍵即可修改。", "入力欄にフォーカスして新しいキーを押すと変更できます。", "입력란을 선택한 뒤 새 단축키를 눌러 변경하세요.");
            Add("清除", "Clear", "清除", "クリア", "지우기");
            Add("恢复 F10", "Reset F10", "還原 F10", "F10 に戻す", "F10으로 복원");
            Add("未设置", "Not set", "未設定", "未設定", "설정 안 됨");
            Add("正在连接…", "Connecting…", "連線中…", "接続中…", "연결 중…");
            Add("正在初始化…", "Initializing…", "初始化中…", "初期化中…", "초기화 중…");
            Add("已连接", "Connected", "已連線", "接続済み", "연결됨");
            Add("版本未通过自检", "Version self-check failed", "版本未通過自我檢查", "バージョン自己診断失敗", "버전 자체 점검 실패");
            Add("权限不足", "Access denied", "權限不足", "権限不足", "권한 부족");
            Add("连接异常", "Connection error", "連線異常", "接続エラー", "연결 오류");
            Add("未连接", "Disconnected", "未連線", "未接続", "연결 안 됨");
            Add("显示", "Shown", "顯示", "表示", "표시됨");
            Add("隐藏", "Hidden", "隱藏", "非表示", "숨김");
            Add("部分隐藏", "Partial", "部分隱藏", "一部非表示", "부분 숨김");
            Add("模块状态：", "Module: ", "模組狀態：", "モジュール: ", "모듈: ");
            Add("实际 HUD：", "Observed HUD: ", "實際 HUD：", "実測 HUD: ", "실제 HUD: ");
            Add("重写", "rewrites", "重寫", "書換", "재작성");
            Add("请先启动或接管游戏会话。", "Launch or attach to a game session first.", "請先啟動或接管遊戲工作階段。", "先にゲームを起動または接続してください。", "먼저 게임을 실행하거나 연결하세요.");
            Add("未检测到已连接的 HUD 模块。", "No connected HUD module detected.", "未偵測到已連線的 HUD 模組。", "接続済みの HUD モジュールが見つかりません。", "연결된 HUD 모듈을 찾지 못했습니다.");
            Add("缺少有效的 PetitPlanetHudAgent.dll，无法连接游戏界面。", "Valid PetitPlanetHudAgent.dll is missing; cannot connect to the HUD.", "缺少有效的 PetitPlanetHudAgent.dll，無法連線至遊戲介面。", "有効な PetitPlanetHudAgent.dll がなく接続できません。", "유효한 PetitPlanetHudAgent.dll이 없어 연결할 수 없습니다.");
            Add("访问被拒绝（错误码 5）。游戏权限高于当前工具，请按需手动以管理员身份运行后再试。", "Access denied (error 5). The game runs with higher elevation; manually run this tool as administrator if needed.", "存取被拒（錯誤碼 5）。遊戲權限高於目前工具，請視需要手動以系統管理員身分執行後再試。", "アクセスが拒否されました（エラー 5）。必要に応じて管理者として手動起動してから再試行してください。", "액세스가 거부되었습니다(오류 5). 필요 시 관리자로 직접 실행한 뒤 다시 시도하세요.");
            Add("目标进程身份已变化，已取消加载 HUD 模块。", "Target process identity changed; HUD module load cancelled.", "目標處理程序身分已變更，已取消載入 HUD 模組。", "対象プロセスの識別情報が変わったため読み込みを中止しました。", "대상 프로세스 신원이 변경되어 HUD 모듈 로드를 취소했습니다.");
            Add("加载 HUD 模块失败，请检查权限与进程状态。", "Failed to load the HUD module. Check permissions and process state.", "載入 HUD 模組失敗，請檢查權限與處理程序狀態。", "HUD モジュールの読み込みに失敗しました。権限と状態をご確認ください。", "HUD 모듈 로드에 실패했습니다. 권한과 프로세스 상태를 확인하세요.");
            Add("HUD 模块未在预期时间内响应，请重试状态同步。", "The HUD module did not respond in time. Try resyncing status.", "HUD 模組未在預期時間內回應，請重試同步狀態。", "HUD モジュールが時間内に応答しませんでした。再同期してください。", "HUD 모듈이 제시간에 응답하지 않았습니다. 상태 동기화를 다시 시도하세요.");
            Add("请先连接有效的 HUD 会话。", "Connect to an active HUD session first.", "請先連線至有效的 HUD 工作階段。", "先に有効な HUD セッションへ接続してください。", "먼저 유효한 HUD 세션에 연결하세요.");
            Add("当前游戏版本未通过自检，已禁止写入。", "Game version self-check failed; writes are disabled.", "目前遊戲版本未通過自我檢查，已禁止寫入。", "ゲームバージョンの自己診断に失敗したため書き込みを無効化しました。", "게임 버전 자체 점검에 실패하여 쓰기가 비활성화되었습니다.");
            Add("当前游戏版本未通过 HUD 自检，已禁用写入。", "Game version failed the HUD self-check; writes are disabled.", "目前遊戲版本未通過 HUD 自我檢查，已停用寫入。", "HUD の自己診断に失敗したため書き込みを無効にしました。", "HUD 자체 점검에 실패하여 쓰기가 비활성화되었습니다.");
            Add("当前 HUD 状态未知，请先重新同步状态，避免盲目切换。", "HUD state is unknown. Resync status before toggling.", "目前 HUD 狀態未知，請先重新同步狀態，避免盲目切換。", "HUD の状態が不明です。先に再同期してください。", "HUD 상태를 알 수 없습니다. 전환하기 전에 상태를 다시 동기화하세요.");
            Add("HUD 返回的会话身份不匹配或格式无效。", "HUD response session identity mismatch or invalid format.", "HUD 回傳的工作階段身分不符或格式無效。", "HUD の応答のセッション識別情報が不一致または不正です。", "HUD 응답의 세션 신원이 일치하지 않거나 형식이 잘못되었습니다.");
            Add("HUD 连接已断开，游戏界面保持当前状态。", "HUD disconnected. The game HUD remains in its current state.", "HUD 連線已中斷，遊戲介面維持目前狀態。", "HUD が切断されました。ゲーム内の状態はそのまま維持されます。", "HUD 연결이 끊겼습니다. 게임 HUD는 현재 상태를 유지합니다.");
            Add("HUD 模块报告错误。", "The HUD module reported an error.", "HUD 模組回報錯誤。", "HUD モジュールがエラーを報告しました。", "HUD 모듈에서 오류가 발생했습니다.");
            Add("游戏持续重写 HUD 透明度，看门狗已停止自动重写。", "The game kept rewriting HUD alpha; watchdog stopped automatic rewrites.", "遊戲持續重寫 HUD 透明度，監視程式已停止自動重寫。", "ゲーム側が HUD 透明度を書き換え続けるため自動上書きを停止しました。", "게임이 HUD 투명도를 계속 덮어써서 자동 재작성을 중지했습니다.");
            Add("当前画面未识别到主 HUD 元素，请进入游戏世界后重试。", "No main HUD elements detected in this scene. Enter the world and retry.", "目前畫面未偵測到主 HUD 元素，請進入遊戲世界後重試。", "この画面ではメイン HUD が検出されませんでした。ワールドに入ってから再試行してください。", "현재 화면에서 메인 HUD 요소를 찾지 못했습니다. 월드 진입 후 다시 시도하세요.");
            Add("HUD 配置含异常项，已恢复默认快捷键并保留备份。", "HUD config had invalid entries; default hotkey restored and backup saved.", "HUD 設定含無效項目，已還原預設快速鍵並保留備份。", "HUD 設定に不正な値があったため既定キーに戻しバックアップしました。", "HUD 설정에 잘못된 항목이 있어 기본 단축키로 복원하고 백업했습니다.");
            Add("HUD 配置含异常项，已仅对异常项恢复默认快捷键并保留备份。", "HUD config had invalid entries; only invalid fields were reset and a backup was saved.", "HUD 設定含無效項目，已僅還原無效項目為預設快速鍵並保留備份。", "HUD 設定に不正な値があったため該当項目のみ既定値に戻しバックアップしました。", "HUD 설정의 잘못된 항목만 기본 단축키로 복원하고 백업했습니다.");
            Add("HUD 配置含无效行，已保留有效快捷键并保留备份。", "HUD config had malformed lines; valid hotkey was kept and a backup was saved.", "HUD 設定含無效行，已保留有效快速鍵並保留備份。", "HUD 設定に不正な行がありましたが、有効なキーを保持してバックアップしました。", "HUD 설정에 잘못된 줄이 있었지만 유효한 단축키를 유지하고 백업했습니다.");
            Add("HUD 配置含异常项，已恢复异常项为默认快捷键，但备份失败（已保留原件并禁止覆盖）。", "HUD config had invalid entries; defaults applied in memory, but backup failed (original protected from overwrite).", "HUD 設定含無效項目，已於記憶體還原預設快速鍵，但備份失敗（已保留原檔並禁止覆寫）。", "HUD 設定に不正な値がありメモリ上で初期化しましたが、バックアップに失敗したため上書きを禁止しました。", "HUD 설정의 잘못된 항목을 메모리에서 기본값으로 복원했으나 백업에 실패하여 덮어쓰기를 차단했습니다.");
            Add("HUD 配置含无效行，已保留有效快捷键，但备份失败（已保留原件并禁止覆盖）。", "HUD config had malformed lines; valid hotkey kept, but backup failed (original protected from overwrite).", "HUD 設定含無效行，已保留有效快速鍵，但備份失敗（已保留原檔並禁止覆寫）。", "HUD 設定に不正な行がありましたが有効なキーを保持し、バックアップ失敗のため上書きを禁止しました。", "HUD 설정에 잘못된 줄이 있었지만 유효한 키를 유지했으며 백업 실패로 덮어쓰기를 차단했습니다.");
            Add("HUD 配置未备份成功，已禁止覆盖原文件。", "HUD config backup failed; overwriting the original file is disabled.", "HUD 設定未成功備份，已禁止覆寫原檔案。", "HUD 設定のバックアップに失敗したため元ファイルの上書きを禁止しています。", "HUD 설정 백업에 실패하여 원본 덮어쓰기가 차단되었습니다.");
            Add("无法读取现有 HUD 配置，已禁止覆盖原文件。", "Could not read existing HUD config; overwriting is disabled.", "無法讀取現有 HUD 設定，已禁止覆寫原檔案。", "既存の HUD 設定を読み込めないため上書きを禁止しています。", "기존 HUD 설정을 읽을 수 없어 덮어쓰기가 차단되었습니다.");
            Add("HUD 配置处于保护状态，未覆盖原文件。", "HUD config is protected; the original file was not overwritten.", "HUD 設定處於保護狀態，未覆寫原檔案。", "HUD 設定は保護されており元ファイルは上書きされませんでした。", "HUD 설정이 보호 상태여서 원본 파일을 덮어쓰지 않았습니다.");
            Add("写入期间 HUD 配置出现并发冲突，已停止覆盖并保留双方副本。", "Concurrent edit conflict while saving HUD config. Overwrite stopped and both copies preserved.", "寫入期間 HUD 設定發生並行衝突，已停止覆寫並保留雙方複本。", "HUD 設定の保存中に競合が発生しました。上書きを停止し両方のコピーを保持しました。", "HUD 설정 저장 중 동시 편집 충돌이 발생해 덮어쓰기를 중단하고 양쪽 사본을 보존했습니다.");
            Add("写入期间 HUD 配置出现并发冲突，已停止覆盖，仅保留外部副本（本次副本写入失败）。", "Concurrent edit conflict while saving HUD config. Overwrite stopped; only the external copy was preserved (saving your copy failed).", "寫入期間 HUD 設定發生並行衝突，已停止覆寫，僅保留外部複本（本次複本寫入失敗）。", "HUD 設定の保存中に競合が発生しました。上書きを停止し外部コピーのみ保持しました（今回のコピー保存に失敗）。", "HUD 설정 저장 중 동시 편집 충돌이 발생해 덮어쓰기를 중단하고 외부 사본만 보존했습니다(이번 사본 저장 실패).");
            Add("替换时检测到外部更改，已恢复外部版本并保留本次副本。", "External edit detected during replace; external version restored and your draft saved.", "取代時偵測到外部變更，已還原外部版本並保留本次複本。", "置換中に外部変更を検出したため、外部版を復元して今回のコピーを保存しました。", "교체 중 외부 변경이 감지되어 외부 버전을 복원하고 현재 사본을 저장했습니다.");
            Add("替换时检测到并发冲突，已停止覆盖并保留双方副本。", "Concurrent edit conflict during replace. Overwrite stopped and both copies preserved.", "取代時偵測到並行衝突，已停止覆寫並保留雙方複本。", "置換中に競合が発生しました。上書きを停止し両方のコピーを保持しました。", "교체 중 동시 편집 충돌이 발생해 덮어쓰기를 중단하고 양쪽 사본을 보존했습니다.");
            Add("替换时检测到并发冲突，已停止覆盖，仅保留外部副本（本次副本写入失败）。", "Concurrent edit conflict during replace. Overwrite stopped; only the external copy was preserved (saving your copy failed).", "取代時偵測到並行衝突，已停止覆寫，僅保留外部複本（本次複本寫入失敗）。", "置換中に競合が発生しました。上書きを停止し外部コピーのみ保持しました（今回のコピー保存に失敗）。", "교체 중 동시 편집 충돌이 발생해 덮어쓰기를 중단하고 외부 사본만 보존했습니다(이번 사본 저장 실패).");
            Add("替换时检测到并发冲突，已停止覆盖，活动文件已变化并保留本次副本。", "Concurrent edit conflict during replace. Overwrite stopped; active file changed and your copy was preserved.", "取代時偵測到並行衝突，已停止覆寫，使用中檔案已變更並保留本次複本。", "置換中に競合が発生しました。上書きを停止し変更後のファイルと今回のコピーを保持しました。", "교체 중 동시 편집 충돌이 발생해 덮어쓰기를 중단했고 활성 파일 변경과 함께 이번 사본을 보존했습니다.");
            Add("替换时检测到外部更改，未能恢复外部版本，已停止覆盖。", "External edit detected during replace; could not restore external version. Overwrite stopped.", "取代時偵測到外部變更，無法還原外部版本，已停止覆寫。", "置換中に外部変更を検出し外部版を復元できなかったため上書きを停止しました。", "교체 중 외부 변경을 감지했으나 외부 버전을 복원하지 못해 덮어쓰기를 중단했습니다.");
            Add("HUD 快捷键已保存，但清理临时备份失败：", "HUD hotkey saved, but cleaning up temp backup failed: ", "HUD 快速鍵已儲存，但清理暫存備份失敗：", "HUD ショートカットを保存しましたが一時バックアップの削除に失敗しました: ", "HUD 단축키를 저장했지만 임시 백업 정리에 실패했습니다: ");
            Add("无法读取 HUD 配置，已使用默认快捷键。", "Could not read HUD config; using default hotkey.", "無法讀取 HUD 設定，已使用預設快速鍵。", "HUD 設定を読み込めなかったため既定キーを使用します。", "HUD 설정을 읽을 수 없어 기본 단축키를 사용합니다.");
            Add("快捷键参数无效。", "Invalid hotkey parameters.", "快速鍵參數無效。", "ショートカットの引数が無効です。", "단축키 매개변수가 잘못되었습니다.");
            Add("写入期间 HUD 配置已变化，未覆盖。", "HUD config changed during save. Nothing was overwritten.", "寫入期間 HUD 設定已變更，未覆寫。", "保存中に HUD 設定が変更されたため上書きしませんでした。", "저장 중 HUD 설정이 변경되어 덮어쓰지 않았습니다.");
            Add("保存 HUD 配置失败：", "Could not save HUD config. ", "無法儲存 HUD 設定：", "HUD 設定を保存できません：", "HUD 설정을 저장하지 못했습니다. ");
            Add("快捷键不能单独使用修饰键或 Win 键。", "Modifiers or Win keys cannot be used alone.", "快速鍵不可單獨使用修飾鍵或 Win 鍵。", "修飾キーや Win キー単独では設定できません。", "보조 키나 Win 키만 단독으로 지정할 수 없습니다.");
            Add("该按键与系统或游戏基础操作冲突，请换用其他按键。", "This key conflicts with system or basic game controls. Choose another.", "此按鍵與系統或遊戲基本操作衝突，請改用其他按鍵。", "このキーはシステムまたはゲームの基本操作と競合します。", "이 키는 시스템 또는 기본 게임 조작과 충돌합니다.");
            Add("请使用 F1–F12 或组合键（Ctrl/Alt/Shift + 字母/数字）。", "Use F1–F12 or a combo (Ctrl/Alt/Shift + letter/digit).", "請使用 F1–F12 或組合鍵（Ctrl/Alt/Shift + 字母/數字）。", "F1～F12 または組み合わせ（Ctrl/Alt/Shift + 英数字）を指定してください。", "F1~F12 또는 조합 키(Ctrl/Alt/Shift + 영숫자)를 사용하세요.");
            Add("Alt+F4 为系统关闭窗口快捷键，请换用其他按键。", "Alt+F4 closes windows and cannot be used.", "Alt+F4 為系統關閉視窗快速鍵，請改用其他按鍵。", "Alt+F4 はウィンドウを閉じる操作のため使用できません。", "Alt+F4는 창 닫기 단축키이므로 사용할 수 없습니다.");
            Add("Alt+Tab 为系统切换窗口快捷键，请换用其他按键。", "Alt+Tab switches windows and cannot be used.", "Alt+Tab 為系統切換視窗快速鍵，請改用其他按鍵。", "Alt+Tab はウィンドウ切り替えのため使用できません。", "Alt+Tab은 창 전환 단축키이므로 사용할 수 없습니다.");
            Add("Alt+Esc 为系统保留快捷键，请换用其他按键。", "Alt+Esc is reserved by the system.", "Alt+Esc 為系統保留快速鍵，請改用其他按鍵。", "Alt+Esc はシステム予約のため使用できません。", "Alt+Esc는 시스템 예약 단축키입니다.");
            Add("Ctrl+Esc 为系统保留快捷键，请换用其他按键。", "Ctrl+Esc is reserved by the system.", "Ctrl+Esc 為系統保留快速鍵，請改用其他按鍵。", "Ctrl+Esc はシステム予約のため使用できません。", "Ctrl+Esc는 시스템 예약 단축키입니다.");
            Add("字母或数字键须搭配 Ctrl 或 Alt 使用，以免冲突游戏操作。", "Letters and digits require Ctrl or Alt to avoid game conflicts.", "字母或數字鍵須搭配 Ctrl 或 Alt 使用，以免衝突遊戲操作。", "英数字キーはゲーム操作との競合を避けるため Ctrl または Alt と併用してください。", "영숫자 키는 게임 조작 충돌 방지를 위해 Ctrl 또는 Alt와 함께 사용하세요.");
            Add("F8 在模拟界面用于切换深浅主题，游戏前台仍可用作 HUD 热键。", "F8 toggles theme in preview mode, but still works as a HUD hotkey in game.", "F8 在模擬介面用於切換深淺佈景主題，遊戲前景仍可用作 HUD 熱鍵。", "F8 はプレビューでテーマ切替に使用しますが、ゲーム前面時は HUD キーとして動作します。", "F8은 미리 보기에서 테마 전환에 사용되지만 게임 포그라운드에서는 HUD 키로 작동합니다.");
            Add("部分 F1–F4 键可能与游戏内界面快捷方式冲突。", "Some F1–F4 keys may conflict with in-game UI shortcuts.", "部分 F1–F4 鍵可能與遊戲內介面快速鍵衝突。", "一部の F1～F4 キーはゲーム内の画面操作と競合する場合があります。", "일부 F1~F4 키는 게임 내 UI 단축키와 충돌할 수 있습니다.");
            Add("该快捷键可能已被系统或其他程序占用，建议更换（界面按钮仍可使用）。", "This shortcut may already be in use by the system or another app (buttons remain usable).", "此快速鍵可能已被系統或其他程式佔用，建議更換（介面按鈕仍可使用）。", "このショートカットは他のアプリ等で使用中の可能性があります（ボタンは使用できます）。", "이 단축키는 다른 프로그램에서 사용 중일 수 있습니다(버튼은 계속 사용 가능).");
            Add("存在尚未保存的选项修改。", "You have unsaved option changes.", "尚有未儲存的選項變更。", "未保存のオプション変更があります。", "저장되지 않은 옵션 변경 사항이 있습니다.");
            Add("存在尚未保存的设置。", "You have unsaved settings.", "尚有未儲存的設定。", "未保存の設定があります。", "저장되지 않은 설정이 있습니다.");
            Add("是：重试保存并退出", "Yes: Retry save and exit", "是：重試儲存並結束", "はい：保存を再試行して終了", "예: 저장 재시도 후 종료");
            Add("是：另存本次设置副本并退出", "Yes: Save a copy and exit", "是：另存本次設定副本並結束", "はい：コピーを保存して終了", "예: 사본 저장 후 종료");
            Add("否：放弃改动并退出", "No: Discard changes and exit", "否：放棄變更並結束", "いいえ：変更を破棄して終了", "아니요: 변경 사항 버리고 종료");
            Add("取消：返回编辑", "Cancel: Return to editing", "取消：返回編輯", "キャンセル：編集に戻る", "취소: 편집으로 돌아가기");
            Add("目标帧率请输入 1–1000 的整数。", "Use a whole number from 1 to 1000 for target FPS.", "目標 FPS 請輸入 1–1000 的整數。", "目標 FPS は 1～1000 の整数を入力してください。", "목표 FPS는 1~1000 사이의 정수를 입력하세요.");
            Add("以下改动未通过校验，未写入副本：", "The following changes failed validation and were excluded from the copy:", "以下變更未通過驗證，未寫入複本：", "以下の変更は検証に失敗したためコピーに含まれませんでした:", "다음 변경 사항은 검증에 실패하여 사본에서 제외되었습니다:");
            Add("已存在内容相同的可用副本：", "An identical backup copy already exists: ", "已存在內容相同的可用複本：", "同一内容のバックアップコピーが既に存在します: ", "동일한 내용의 백업 사본이 이미 있습니다: ");
            Add("先前的冲突副本仍保留：", "Previous conflict copy kept: ", "先前的衝突複本仍保留：", "以前の競合コピーも保持されています: ", "이전 충돌 사본도 유지되었습니다: ");
            Add("HUD 配置创建已执行，但保存后无法核验活动文件，已停止覆盖。", "HUD config creation ran, but the active file could not be verified afterward. Overwrite stopped.", "HUD 設定建立已執行，但儲存後無法驗證使用中檔案，已停止覆寫。", "HUD 設定の作成を実行しましたが保存後に確認できませんでした。上書きを停止しました。", "HUD 설정 생성을 실행했으나 저장 후 활성 파일을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("HUD 配置替换已执行，但无法核验原备份，已停止覆盖。", "HUD config replacement ran, but the prior backup could not be verified. Overwrite stopped.", "HUD 設定取代已執行，但無法驗證原備份，已停止覆寫。", "HUD 設定の置換を実行しましたが元バックアップを確認できませんでした。上書きを停止しました。", "HUD 설정 교체를 실행했으나 이전 백업을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("HUD 配置替换已执行，但无法核验当前活动文件，已停止覆盖。", "HUD config replacement ran, but the current active file could not be verified. Overwrite stopped.", "HUD 設定取代已執行，但無法驗證目前使用中檔案，已停止覆寫。", "HUD 設定の置換を実行しましたが現在のファイルを確認できませんでした。上書きを停止しました。", "HUD 설정 교체를 실행했으나 현재 활성 파일을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("HUD 配置替换已执行，但保存后无法核验活动文件，已停止覆盖。", "HUD config replacement ran, but the active file could not be verified afterward. Overwrite stopped.", "HUD 設定取代已執行，但儲存後無法驗證使用中檔案，已停止覆寫。", "HUD 設定の置換を実行しましたが保存後に確認できませんでした。上書きを停止しました。", "HUD 설정 교체를 실행했으나 저장 후 활성 파일을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("替换后已执行外部版本恢复，但无法核验被换出的备份副本，已停止覆盖。", "External version restore ran after replace, but the displaced backup copy could not be verified. Overwrite stopped.", "取代後已執行外部版本還原，但無法驗證被換出的備份複本，已停止覆寫。", "置換後に外部版の復元を実行しましたが退避バックアップを確認できませんでした。上書きを停止しました。", "교체 후 외부 버전 복원을 실행했으나 교체된 백업 사본을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("替换后已执行外部版本恢复，但无法核验活动文件，已停止覆盖。", "External version restore ran after replace, but the active file could not be verified. Overwrite stopped.", "取代後已執行外部版本還原，但無法驗證使用中檔案，已停止覆寫。", "置換後に外部版の復元を実行しましたが使用中のファイルを確認できませんでした。上書きを停止しました。", "교체 후 외부 버전 복원을 실행했으나 활성 파일을 확인하지 못했습니다. 덮어쓰기를 중단했습니다.");
            Add("替换时检测到外部更改，已恢复外部版本（本次副本写入失败）。", "External edit detected during replace; external version restored (saving your copy failed).", "取代時偵測到外部變更，已還原外部版本（本次複本寫入失敗）。", "置換中に外部変更を検出したため外部版を復元しました（今回のコピー保存に失敗）。", "교체 중 외부 변경이 감지되어 외부 버전을 복원했습니다(이번 사본 저장 실패).");
            Add("替换时检测到并发冲突，已停止覆盖，活动文件已变化（本次副本写入失败）。", "Concurrent edit conflict during replace. Overwrite stopped; active file changed (saving your copy failed).", "取代時偵測到並行衝突，已停止覆寫，使用中檔案已變更（本次複本寫入失敗）。", "置換中に競合が発生しました。上書きを停止し使用中ファイルが変更されました（今回のコピー保存に失敗）。", "교체 중 동시 편집 충돌이 발생해 덮어쓰기를 중단했으며 활성 파일이 변경되었습니다(이번 사본 저장 실패).");
            Add("不可读", "unreadable", "無法讀取", "読み取り不可", "읽기 불가");
            Add("缺失", "missing", "缺少", "存在しません", "없음");
            Add("可读", "readable", "可讀取", "読み取り可", "읽기 가능");
            Add("PID {0}：正在初始化；目标 {1} FPS。", "PID {0}: initializing; target {1} FPS.", "PID {0}：正在初始化；目標 {1} FPS。", "PID {0}: 初期化中、目標 {1} FPS。", "PID {0}: 초기화 중, 목표 {1} FPS.");
            Add("PID {0}：运行中，已核验上限 {1} FPS，目标 {2} FPS。", "PID {0}: running, verified limit {1} FPS, target {2} FPS.", "PID {0}：執行中，已驗證上限 {1} FPS，目標 {2} FPS。", "PID {0}: 実行中、確認済み上限 {1} FPS、目標 {2} FPS。", "PID {0}: 실행 중, 확인된 상한 {1} FPS, 목표 {2} FPS.");
            Add("PID {0}：运行中，已核验上限 {1} FPS，目标输入待确认。", "PID {0}: running, verified limit {1} FPS, target input pending.", "PID {0}：執行中，已驗證上限 {1} FPS，目標輸入待確認。", "PID {0}: 実行中、確認済み上限 {1} FPS、目標値の入力を確認してください。", "PID {0}: 실행 중, 확인된 상한 {1} FPS, 목표 입력 확인 대기.");
            Add("保留恢复记录并退出？","Keep the recovery record and exit?", "保留還原記錄並退出？","復元記録を残して終了しますか？","복구 기록을 남기고 종료할까요?");
            Add("HUD 连接失败，请核对权限并使用同一发行包修复组件。","HUD connection failed. Check permissions and repair using the same release.","HUD 連線失敗，請核對權限並使用同一發行包修復元件。","HUD 接続に失敗しました。権限を確認し、同じリリースで修復してください。","HUD 연결 실패. 권한을 확인한 후 동일한 릴리스로 복구하세요.");
            Add("核心组件无法加载或版本不匹配，请使用同一发行包中的文件。","Core unavailable or incompatible. Use all files from the same release.","核心元件無法載入或版本不符，請使用同一發行包中的檔案。","コアを読み込めません。同一リリースのファイルを使用してください。","코어를 불러올 수 없습니다. 동일한 릴리스의 파일을 사용하세요.");
            Add("前往帧率控制", "Go to FPS control", "前往幀率控制", "FPS 設定へ", "FPS 설정으로 이동");
            Add("多开实例管理", "Manage instances", "多開實例管理", "インスタンス管理", "인스턴스 관리");
            Add("按序号保存，减少数量后仍会保留。全部恢复会重置实例 1–10。", "Presets stay with each slot even when hidden. Reset applies to slots 1–10.", "依編號保存，減少數量後仍保留。全部還原會重設實例 1–10。", "非表示の設定も保存されます。一括リセットは 1～10 が対象です。", "숨긴 설정도 유지됩니다. 전체 초기화는 1–10번에 적용됩니다.");
            Add("全部恢复为全局设置", "Reset all to global", "全部還原為全域設定", "すべて共通設定に戻す", "모두 전역 설정으로 복원");
            Add("跟随全局", "Follow global", "跟隨全域", "共通設定を使用", "전역 설정 사용");
            Add("停止管理并保留游戏", "Stop managing and keep games open", "停止管理並保留遊戲", "ゲームを残して管理を停止", "게임을 유지하고 관리 중지");
            Add("请求关闭本工具启动的全部 {0} 个实例？", "Ask all {0} clients launched by this tool to exit?", "要求關閉本工具啟動的全部 {0} 個實例？", "このツールで起動した全 {0} 件を終了しますか？", "이 도구에서 시작한 {0}개 모두에 종료를 요청할까요?");
            Add("强制结束", "Force quit", "強制結束", "強制終了", "강제 종료");
            Add("实例 {0} 未退出。强制结束可能丢失未保存的内容，确定继续？", "Instance {0} is still open. Force quit and risk losing unsaved changes?", "實例 {0} 仍在執行。強制結束可能遺失未儲存內容，確定繼續？", "インスタンス {0} が応答しません。未保存の内容が失われる可能性があります。強制終了しますか？", "인스턴스 {0}이 종료되지 않았습니다. 저장하지 않은 내용이 사라질 수 있습니다. 강제로 종료할까요?");
            Add("等待退出", "Waiting for exit", "等待退出", "終了待ち", "종료 대기 중");
            Add("无法确认进程状态，已停止操作。", "Process state unknown. Operation stopped.", "無法確認處理程序狀態，已停止操作。", "状態不明のため中止しました。", "프로세스 상태를 확인할 수 없어 중지했습니다.");
            Add("关闭游戏", "Close game", "關閉遊戲", "ゲーム終了", "게임 닫기");
            Add("多账号多开", "Multi-account", "多帳號多開", "マルチアカウント多重起動", "다계정 다중 실행");
            Add("使用不同账号启动多个客户端，可分别调整帧率或关闭。多开时不支持接管已运行的游戏。", "Launch multiple clients with different accounts, and adjust FPS or close each separately. Attaching to a running game is not supported in this mode.", "使用不同帳號啟動多個用戶端，可分別調整影格速率或關閉。多開時不支援接管已執行的遊戲。", "別々のアカウントで複数クライアントを起動し、個別にフレームレート調整や終了ができます。多重起動中は実行中のゲームの引き継ぎに非対応です。", "서로 다른 계정으로 여러 클라이언트를 실행하고 개별적으로 프레임 속도를 조정하거나 닫을 수 있습니다. 다중 실행 중에는 실행 중인 게임 연결을 지원하지 않습니다.");
            Add("多开启动失败", "Multi-instance launch failed", "多開啟動失敗", "多重起動の開始に失敗しました", "다중 실행 시작 실패");
            Add("多开启动未完成。", "Multi-instance launch did not complete.", "多開啟動未完成。", "多重起動の開始が完了しませんでした。", "다중 실행 시작이 완료되지 않았습니다.");
            Add("无法加载多开组件，请检查安装文件是否完整。", "Cannot load the multi-instance component. Check your installation.", "無法載入多開元件，請檢查安裝檔案是否完整。", "多重起動用のコンポーネントを読み込めません。インストール内容を確認してください。", "다중 실행 구성 요소를 불러올 수 없습니다. 설치 파일을 확인하세요.");
            Add("多开初始化超时，请检查客户端状态后重试。", "Multi-instance initialization timed out. Check the game clients before retrying.", "多開初始化逾時，請檢查用戶端狀態後重試。", "多重起動の初期化がタイムアウトしました。クライアントの状態を確認してから再試行してください。", "다중 실행 초기화 시간이 초과되었습니다. 클라이언트 상태를 확인하고 다시 시도하세요.");
            Add("多开初始化失败，请检查权限和客户端状态后重试。", "Multi-instance initialization failed. Check permissions and the game clients before retrying.", "多開初始化失敗，請檢查權限和用戶端狀態後重試。", "多重起動の初期化に失敗しました。権限とクライアントの状態を確認してから再試行してください。", "다중 실행 초기화에 실패했습니다. 권한과 클라이언트 상태를 확인하고 다시 시도하세요.");
            Add("多开已关闭", "Multi-instance is off", "多開已關閉", "多重起動はオフです", "다중 실행 꺼짐");
            Add("多开已就绪（{0} 个客户端）", "Multi-instance ready ({0} clients)", "多開已就緒（{0} 個用戶端）", "多重起動の準備完了（{0} クライアント）", "다중 실행 준비 완료(클라이언트 {0}개)");
            Add("多开已开启：存在监控异常的实例，可关闭或结束管理后重试。", "Multi-instance is on: an instance has a monitoring error. Close it or end management to try again.", "多開已開啟：存在監控異常的實例，可關閉或結束管理後重試。", "多重起動はオンです。監視エラーのインスタンスがあります。終了するか管理を終了してから再試行してください。", "다중 실행이 켜져 있습니다. 모니터링 오류 인스턴스가 있습니다. 닫거나 관리를 종료한 후 다시 시도하세요.");
            Add("多开已开启：当前 {0} 个实例由工具管理（配置 {1} 个）。每个实例的帧率目标独立，可单独调整或关闭。", "Multi-instance is on: {0} instances are currently managed (configured: {1}). Each instance has an independent FPS target and can be tuned or closed separately.", "多開已開啟：目前 {0} 個實例由工具管理（設定 {1} 個）。每個實例的幀率目標獨立，可個別調整或關閉。", "多重起動はオンです。現在 {0} 個のインスタンスを管理中（設定 {1} 個）。各インスタンスの FPS 目標は独立しており、個別に調整・終了できます。", "다중 실행이 켜져 있습니다. 현재 인스턴스 {0}개를 관리 중입니다(설정 {1}개). 각 인스턴스의 FPS 목표는 독립적이며 개별 조정하거나 닫을 수 있습니다.");
            Add("多开已开启：正在启动 {0} 个实例，请稍候…", "Multi-instance is on: starting {0} instances, please wait…", "多開已開啟：正在啟動 {0} 個實例，請稍候…", "多重起動はオンです。{0} 個のインスタンスを起動中です。しばらくお待ちください…", "다중 실행이 켜져 있습니다. 인스턴스 {0}개를 시작하는 중입니다. 잠시 기다려 주세요…");
            Add("多开已开启：点击「启动并解锁」将依次拉起 {0} 个客户端。", "Multi-instance is on: Launch & unlock will start {0} clients in sequence.", "多開已開啟：點擊「啟動並解鎖」將依次啟動 {0} 個用戶端。", "多重起動はオンです。「起動して解除」を押すと {0} 個のクライアントを順に起動します。", "다중 실행이 켜져 있습니다. '실행 및 해제'를 누르면 클라이언트 {0}개를 순서대로 시작합니다.");
            Add("多开：{0}/{1} 个实例受管", "Multi: {0}/{1} instances managed", "多開：{0}/{1} 個實例受管理", "多重起動: {0}/{1} インスタンスを管理中", "다중 실행: 인스턴스 {0}/{1}개 관리 중");
            Add("多开：存在需处理的实例", "Multi: an instance needs attention", "多開：存在需處理的實例", "多重起動: 対応が必要なインスタンスがあります", "다중 실행: 처리할 인스턴스가 있습니다");
            Add("多开：正在启动 {0} 个实例…", "Multi: starting {0} instances…", "多開：正在啟動 {0} 個實例…", "多重起動: {0} 個のインスタンスを起動中…", "다중 실행: 인스턴스 {0}개 시작 중…");
            Add("正在启动多开实例 {0}/{1}…", "Starting multi-instance client {0}/{1}…", "正在啟動多開實例 {0}/{1}…", "多重起動インスタンス {0}/{1} を起動中…", "다중 실행 인스턴스 {0}/{1} 시작 중…");
            Add("已确认退出 {0} 个，关闭失败 {1} 个，待确认 {2} 个（其中已请求 {3} 个）。未处理归属不明的进程。", "Confirmed exited: {0}, failed: {1}, pending: {2} (requested: {3}). Processes with unverified ownership were left untouched.", "已確認退出 {0} 個，關閉失敗 {1} 個，待確認 {2} 個（其中已要求 {3} 個）。未處理歸屬不明的處理程序。", "終了確認 {0} 件、終了失敗 {1} 件、確認待ち {2} 件（うち要求済み {3} 件）。所有権が不明なプロセスは処理していません。", "종료 확인 {0}개, 종료 실패 {1}개, 확인 대기 {2}개(요청됨 {3}개). 소유가 불분명한 프로세스는 처리하지 않았습니다.");
            Add("已停止管理（游戏可能仍在运行）。", "Management stopped (the game may still be running).", "已停止管理（遊戲可能仍在執行）。", "管理を停止しました（ゲームはまだ実行中の可能性があります）。", "관리를 중지했습니다(게임이 아직 실행 중일 수 있음).");
            Add("已关闭", "Off", "已關閉", "オフ", "꺼짐");
            Add("已开启", "On", "已開啟", "オン", "켜짐");
            Add("已有实例正在运行或等待处理，请先关闭现有实例。", "Instances are already running or need attention. Close the existing instances first.", "已有實例正在執行或等待處理，請先關閉現有實例。", "実行中または対応待ちのインスタンスがあります。既存のインスタンスを先に閉じてください。", "이미 실행 중이거나 처리가 필요한 인스턴스가 있습니다. 기존 인스턴스를 먼저 닫으세요.");
            Add("已退出。", "Exited.", "已退出。", "終了しました。", "종료되었습니다.");
            Add("未启动。", "Not started.", "未啟動。", "未起動。", "시작되지 않음.");
            Add("未启动。启动时将使用 {0} FPS。", "Not started. It will start at {0} FPS.", "未啟動。啟動時將使用 {0} FPS。", "未起動。起動時は {0} FPS を使用します。", "시작되지 않음. 시작 시 {0} FPS를 사용합니다.");
            Add("正在启动…", "Starting…", "正在啟動…", "起動中…", "시작 중…");
            Add("每次启动数量", "Clients per launch", "每次啟動數量", "起動ごとのクライアント数", "실행당 클라이언트 수");
            Add("监控异常，已停止帧率写入；可关闭该实例或结束管理。", "Monitoring error; FPS writes stopped. Close this instance or end management.", "監控異常，已停止影格速率寫入；可關閉該實例或結束管理。", "監視エラーのため FPS の書き込みを停止しました。このインスタンスを終了するか管理を終了できます。", "모니터링 오류로 FPS 쓰기를 중지했습니다. 이 인스턴스를 닫거나 관리를 종료할 수 있습니다.");
            Add("全局默认帧率", "Global default FPS", "全域預設幀率", "全体の既定 FPS", "전체 기본 FPS");
            Add("未保存，请重新选择。", "Not saved. Please select again.", "未儲存，請重新選擇。", "保存されませんでした。もう一度選択してください。", "저장되지 않았습니다. 다시 선택하세요.");
            Add("实例运行期间不可更改多开设置。", "Multi-instance setting cannot be changed while instances are active.", "實例執行期間不可變更多開設定。", "インスタンスの実行中は多重起動設定を変更できません。", "인스턴스 실행 중에는 다중 실행 설정을 변경할 수 없습니다.");
            Add("实例运行期间不可更改多开数量。", "Client count cannot be changed while instances are active.", "實例執行期間不可變更多開數量。", "インスタンスの実行中は起動数を変更できません。", "인스턴스 실행 중에는 클라이언트 수를 변경할 수 없습니다.");
            Add("正在关闭实例 {0}…", "Closing instance {0}…", "正在關閉實例 {0}…", "インスタンス {0} を終了中…", "인스턴스 {0} 닫는 중…");
            Add("正在关闭全部实例…", "Closing all instances…", "正在關閉全部實例…", "すべてのインスタンスを終了中…", "모든 인스턴스 닫는 중…");
            Add("正在停止操作，请稍后再退出。", "A stop operation is in progress. Try exiting again shortly.", "正在停止操作，請稍後再結束。", "停止処理中です。完了してからもう一度終了してください。", "중지 작업이 진행 중입니다. 잠시 후 다시 종료하세요.");
            Add("设定帧率", "Set FPS", "設定幀率", "FPS を設定", "FPS 설정");
            Add("关闭此实例", "Close this instance", "關閉此實例", "このインスタンスを終了", "이 인스턴스 닫기");
            Add("全部关闭", "Close all", "全部關閉", "すべて終了", "모두 닫기");
            Add("实例 {0}", "Instance {0}", "實例 {0}", "インスタンス {0}", "인스턴스 {0}");
            Add("实例 {0}：", "Instance {0}: ", "實例 {0}：", "インスタンス {0}: ", "인스턴스 {0}: ");
            Add("实例 {0}（主实例）", "Instance {0} (primary)", "實例 {0}（主實例）", "インスタンス {0}（メイン）", "인스턴스 {0}(기본)");
            Add("实例 {0} 目标帧率", "Instance {0} target FPS", "實例 {0} 目標幀率", "インスタンス {0} の目標 FPS", "인스턴스 {0} 목표 FPS");
            Add("实例 {0} 设定帧率", "Set FPS for instance {0}", "設定實例 {0} 幀率", "インスタンス {0} の FPS を設定", "인스턴스 {0} FPS 설정");
            Add("实例 {0} 关闭此实例", "Close instance {0}", "關閉實例 {0}", "インスタンス {0} を終了", "인스턴스 {0} 닫기");
            Add("实例 {0} 结束管理", "End management for instance {0}", "結束實例 {0} 管理", "インスタンス {0} の管理を終了", "인스턴스 {0} 관리 종료");
            Add("已取消多开启动", "Multi-instance launch cancelled", "已取消多開啟動", "多重起動をキャンセルしました", "다중 실행 시작 취소됨");
            Add("已取消多开启动。", "Multi-instance launch cancelled.", "已取消多開啟動。", "多重起動の開始をキャンセルしました。", "다중 실행 시작을 취소했습니다.");
            Add("游戏已退出，等待下次启动。", "Game exited. Waiting for the next launch.", "遊戲已結束，等待下次啟動。", "ゲームが終了しました。次回の起動を待機しています。", "게임이 종료되었습니다. 다음 실행을 기다립니다.");
            Add("已取消启动。", "Launch cancelled.", "已取消啟動。", "起動をキャンセルしました。", "실행이 취소되었습니다.");
            Add("启动失败。", "Launch failed.", "啟動失敗。", "起動に失敗しました。", "실행에 실패했습니다.");
            Add("接管失败。", "Attach failed.", "接管失敗。", "接続に失敗しました。", "연결에 실패했습니다.");
            Add("重新监控失败。", "Failed to resume monitoring.", "重新監控失敗。", "監視の再開に失敗しました。", "모니터링 재개에 실패했습니다.");
            Add("路径无效。", "Invalid path.", "路徑無效。", "パスが無効です。", "경로가 올바르지 않습니다.");
            Add("显示设置无效。", "Invalid display settings.", "顯示設定無效。", "表示設定が無効です。", "디스플레이 설정이 올바르지 않습니다.");
            Add("写入帧率后回读不一致，已停止监控。", "FPS readback mismatch after write; monitoring stopped.", "寫入影格速率後回讀不一致，已停止監控。", "FPS 書き込み後の読み戻しが一致しないため監視を停止しました。", "FPS 쓰기 후 검증 값이 일치하지 않아 모니터링을 중지했습니다.");
            Add("HUD 管道服务端进程身份不匹配，已拒绝连接。", "HUD pipe server process identity mismatch; connection rejected.", "HUD 管道伺服器處理程序身分不符，已拒絕連線。", "HUD パイプの接続先プロセス識別情報が一致しないため拒否しました。", "HUD 파이프 서버 프로세스 신원이 일치하지 않아 연결을 거부했습니다.");
            Add("替换时检测到外部更改，但恢复后无法核验目标文件，已停止覆盖。", "External edit detected during replace; target file could not be verified after restore. Overwrite stopped.", "取代時偵測到外部變更，但還原後無法驗證目標檔案，已停止覆寫。", "置換中に外部変更を検出しましたが復元後の対象ファイルを確認できないため上書きを停止しました。", "교체 중 외부 변경이 감지되었으나 복원 후 대상 파일을 확인할 수 없어 덮어쓰기를 중단했습니다.");
            Add("写入期间 HUD 配置出现并发冲突，已停止覆盖并保留副本。", "Concurrent edit conflict while saving HUD config. Overwrite stopped and copy preserved.", "寫入期間 HUD 設定發生並行衝突，已停止覆寫並保留複本。", "HUD 設定の保存中に競合が発生しました。上書きを停止しコピーを保持しました。", "HUD 설정 저장 중 동시 편집 충돌이 발생해 덮어쓰기를 중단하고 사본을 보존했습니다.");
            Add("错误：", "Error: ", "錯誤：", "エラー: ", "오류: ");
            return table;
        }

        private static readonly string[] DynamicLabels = { "游戏已启动，是否接管？ PID ", "保存共享配置失败：", "保存配置失败：", "配置已保存，但清理临时备份失败：", "本次设置已另存到配置目录：", "已存在内容相同的可用副本：", "先前的冲突副本仍保留：", "窗口调整失败：", "显示设置未应用：", "显示与优先级：", "错误：" };

        private static bool TryTranslateTemplate(string key, out string translated)
        {
            translated = null;
            const string fpsLead = "帧率上限已核对为 ";
            const string bgLead = "后台上限已核对为 ";
            const string fpsTail = " FPS";
            if (key.EndsWith(fpsTail, StringComparison.Ordinal))
            {
                if (key.StartsWith(fpsLead, StringComparison.Ordinal) && key.Length > fpsLead.Length + fpsTail.Length)
                {
                    string num = key.Substring(fpsLead.Length, key.Length - fpsLead.Length - fpsTail.Length);
                    translated = string.Format(T("帧率上限已核对为 {0} FPS"), num);
                    return true;
                }
                if (key.StartsWith(bgLead, StringComparison.Ordinal) && key.Length > bgLead.Length + fpsTail.Length)
                {
                    string num = key.Substring(bgLead.Length, key.Length - bgLead.Length - fpsTail.Length);
                    translated = string.Format(T("后台上限已核对为 {0} FPS"), num);
                    return true;
                }
            }
            const string verifyLead = "正在核验游戏 PID ";
            if (key.StartsWith(verifyLead, StringComparison.Ordinal) && key.Length > verifyLead.Length)
            {
                translated = string.Format(T("正在核验游戏 PID {0}"), key.Substring(verifyLead.Length));
                return true;
            }
            const string foundLead = "发现游戏 PID ";
            const string foundTail = "，即将验证并接管。可取消自动接管。";
            if (key.StartsWith(foundLead, StringComparison.Ordinal) && key.EndsWith(foundTail, StringComparison.Ordinal) &&
                key.Length > foundLead.Length + foundTail.Length)
            {
                string pid = key.Substring(foundLead.Length, key.Length - foundLead.Length - foundTail.Length);
                translated = string.Format(T("发现游戏 PID {0}，即将验证并接管。可取消自动接管。"), pid);
                return true;
            }
            const string waitLead = "正在等待 PID ";
            const string waitTail = " 加载 UnityPlayer.dll…";
            if (key.StartsWith(waitLead, StringComparison.Ordinal) && key.EndsWith(waitTail, StringComparison.Ordinal) &&
                key.Length > waitLead.Length + waitTail.Length)
            {
                string pid = key.Substring(waitLead.Length, key.Length - waitLead.Length - waitTail.Length);
                translated = string.Format(T("正在等待 PID {0} 加载 UnityPlayer.dll…"), pid);
                return true;
            }
            return false;
        }

        private static string ExactOrRaw(string text)
        {
            string[] words;
            if (Texts.Value.TryGetValue(text, out words))
                return index - 2 < words.Length && !string.IsNullOrEmpty(words[index - 2]) ? words[index - 2] : words[0];
            return text;
        }

        internal static string T(string key)
        {
            if (index == 1 || string.IsNullOrEmpty(key)) return key;
            string[] words;
            if (Texts.Value.TryGetValue(key, out words))
                return index - 2 < words.Length && !string.IsNullOrEmpty(words[index - 2]) ? words[index - 2] : words[0];
            if ((key.IndexOf('\n') >= 0 || key.IndexOf('\r') >= 0) && !key.StartsWith("恢复未完成，已保留记录。", StringComparison.Ordinal))
                return string.Join("\n", Array.ConvertAll(key.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), T));
            const string capPrefix="上次核验的后台上限为 ",capSuffix=" FPS，返回前台后可能仍受限。";
            if(key.StartsWith(capPrefix,StringComparison.Ordinal) && key.EndsWith(capSuffix,StringComparison.Ordinal)
                && int.TryParse(key.Substring(capPrefix.Length,key.Length-capPrefix.Length-capSuffix.Length),out int cap) && cap is >=1 and <=1000)
                return string.Format(T(capPrefix+"{0}"+capSuffix),cap);
            const string engineLead = "引擎信息：";
            if (key.StartsWith(engineLead, StringComparison.Ordinal) && key.Length > engineLead.Length)
            {
                string rest = key.Substring(engineLead.Length);
                const string readyToken = "）| 特征码已就绪 (RVA: 0x";
                int readyIdx = rest.IndexOf(readyToken, StringComparison.Ordinal);
                if (readyIdx > 0 && rest.StartsWith("Unity ", StringComparison.Ordinal))
                {
                    const string reg = "（已登记版本", unreg = "（未登记版本";
                    string enginePrefix = rest.Substring(0, readyIdx);
                    if (enginePrefix.EndsWith(reg, StringComparison.Ordinal))
                        return T(engineLead) + enginePrefix.Substring(0, enginePrefix.Length - reg.Length) + " (" + T("已登记版本") + ") | " + T("特征码已就绪") + " (RVA: 0x" + rest.Substring(readyIdx + readyToken.Length);
                    if (enginePrefix.EndsWith(unreg, StringComparison.Ordinal))
                        return T(engineLead) + enginePrefix.Substring(0, enginePrefix.Length - unreg.Length) + " (" + T("未登记版本") + ") | " + T("特征码已就绪") + " (RVA: 0x" + rest.Substring(readyIdx + readyToken.Length);
                }
                return T(engineLead) + ExactOrRaw(rest);
            }
            const string backup = " 已保留原配置备份。";
            if (key.EndsWith(backup, StringComparison.Ordinal) && key.Length > backup.Length)
                return T(key.Substring(0, key.Length - backup.Length)) + T(backup);
            string templated;
            if (TryTranslateTemplate(key, out templated))
                return templated;
            if (TryTranslateConflict(key, out templated))
                return templated;
            foreach (var lead in DynamicLabels)
                if (key.StartsWith(lead, StringComparison.Ordinal) && key.Length > lead.Length)
                {
                    string rest = key.Substring(lead.Length);
                    if (lead == "本次设置已另存到配置目录：" || lead == "已存在内容相同的可用副本：" || lead == "先前的冲突副本仍保留：" || lead == "游戏已启动，是否接管？ PID " || lead == "配置已保存，但清理临时备份失败：")
                        return T(lead) + rest;
                    if (lead == "显示与优先级：" && rest.StartsWith("恢复未完成，已保留记录。", StringComparison.Ordinal))
                        return T(lead) + TranslateRecovery(rest);
                    return T(lead) + ExactOrRaw(rest);
                }
            const string prefix = "恢复未完成，已保留记录。";
            if (key.StartsWith(prefix, StringComparison.Ordinal) && key.Length > prefix.Length)
                return TranslateRecovery(key);
            return key;
        }

        private static readonly string[] ConflictPrefixes = {
            "替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：",
            "替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：",
            "替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：",
            "替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：",
            "替换时检测到外部更改，但无法安全恢复外部版本（",
            "配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
            "配置替换已执行，但无法核验原备份，结果待核实。当前活动值：",
            "配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
            "配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：",
            "配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：",
            "配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值："
        };

        private static readonly string[] ConflictTokens = {
            "）。当前活动值：",
            "；原外部版本保存在 ",
            "；第三次写入保存在 ",
            "；被替换的备份副本保存在 ",
            "；本次编辑保存在 ",
            "；本次编辑副本写入失败",
            "。已停止自动写入，请核对后重新打开。"
        };

        private static bool TryTranslateConflict(string key, out string translated)
        {
            translated = null;
            string matchedPrefix = null;
            for (int i = 0; i < ConflictPrefixes.Length; i++)
            {
                if (key.StartsWith(ConflictPrefixes[i], StringComparison.Ordinal))
                {
                    matchedPrefix = ConflictPrefixes[i];
                    break;
                }
            }
            if (matchedPrefix == null) return false;
            string result = T(matchedPrefix) + key.Substring(matchedPrefix.Length);
            for (int i = 0; i < ConflictTokens.Length; i++)
                result = result.Replace(ConflictTokens[i], T(ConflictTokens[i]));
            translated = result;
            return true;
        }

        private static string TranslateRecovery(string key)
        {
            const string prefix = "恢复未完成，已保留记录。";
            string[] parts = key.Substring(prefix.Length).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string head = ExactOrRaw(prefix) + ExactOrRaw(parts[0]);
            if (parts.Length >= 2)
                return head + "\n" + ExactOrRaw(parts[1]);
            return head;
        }

        // Keep the original key for each property. Two keys can share the same translation.
        internal static Action Label(Func<string> get, Action<string> set)
        {
            string key = get(), shown = key;
            bool updating = false;
            return delegate
            {
                if (updating) return;
                var value = get();
                if (value != shown) key = value;
                shown = T(key);
                if (shown == value) return;
                updating = true;
                try { set(shown); }
                finally { updating = false; }
            };
        }

    }

}
