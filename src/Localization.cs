using System;
using System.Globalization;
using System.Collections.Generic;
#if !DISABLE_XAML_GENERATED_MAIN
using System.Windows.Forms;
#endif

namespace PetitPlanetFpsUnlocker
{
    // Display strings only. Never rewrite user input, path fields or log records.
    internal static class Localization
    {
        private delegate void AddEntry(string key, params string[] translations);
        private static readonly Lazy<Dictionary<string,string[]>> Texts =
            new Lazy<Dictionary<string,string[]>>(BuildTable);
        internal static bool UsesSourceLanguage { get { return index == 1; } }
#if DISABLE_XAML_GENERATED_MAIN
        internal static readonly string[] Tags = { "", "zh-CN", "en", "zh-TW", "ja", "ko" };
        internal static readonly string[] Names = { "跟随系统", "简体中文", "English", "繁體中文", "日本語", "한국어" };
#else
        internal static readonly string[] Tags = { "", "zh-CN", "en" };
        internal static readonly string[] Names = { "跟随系统", "简体中文", "English" };
#endif
        private static int index = Resolve("", CultureInfo.CurrentUICulture.Name);

        internal static int Resolve(string preference, string system)
        {
            int selected = Array.IndexOf(Tags, preference);
            if (selected > 0) return selected;
            var tag = (system ?? "").ToLowerInvariant().Split('-');
            if (tag[0] == "zh")
            {
#if DISABLE_XAML_GENERATED_MAIN
                if (Array.IndexOf(tag, "hans") >= 0) return 1;
                if (Array.IndexOf(tag, "hant") >= 0 || Array.IndexOf(tag, "tw") >= 0 ||
                    Array.IndexOf(tag, "hk") >= 0 || Array.IndexOf(tag, "mo") >= 0) return 3;
#endif
                return 1;
            }
#if DISABLE_XAML_GENERATED_MAIN
            if (tag[0] == "ja") return 4;
            if (tag[0] == "ko") return 5;
#endif
            return 2;
        }

        internal static void Use(AppConfig config)
        {
#if DISABLE_XAML_GENERATED_MAIN
            index = Resolve(config.MainLanguage, CultureInfo.CurrentUICulture.Name);
#else
            index = Resolve(config.LiteLanguage, CultureInfo.CurrentUICulture.Name);
#endif
        }

        private static Dictionary<string,string[]> BuildTable()
        {
            var table = new Dictionary<string,string[]>(StringComparer.Ordinal);
            AddEntry Add = table.Add;
#if DISABLE_XAML_GENERATED_MAIN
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
            Add("已结束本次管理，未确认游戏退出，未关闭游戏。", "Management ended. Game exit was not confirmed. The game was not closed.", "已結束管理。未確認遊戲已退出，未關閉遊戲。", "管理を終了しました。ゲームの終了は未確認で、強制終了はしていません。", "관리를 종료했습니다. 게임 종료는 확인되지 않았으며 게임을 닫지 않았습니다.");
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
            Add("游戏界面（实验性）", "Game HUD (Experimental)", "遊戲介面（實驗性）", "ゲーム HUD（実験的）", "게임 HUD(실험적)");
            Add("显式启用后会向当前受管游戏进程加载实验组件 PetitPlanetHudAgent.dll，仅修改运行时主 HUD 透明度，不改游戏文件，不碰无关进程。工具退出不会改变游戏当前显示状态，新游戏进程默认显示。分项开关与自动补位尚未通过实机验证，当前仅提供整组显隐；使用注入组件可能触发游戏协议风险，请自行评估。", "Explicitly connecting loads the experimental PetitPlanetHudAgent.dll into the managed game process only, adjusting runtime main HUD alpha without modifying game files or touching other processes. Exiting this tool leaves the current HUD state unchanged, and new game processes start shown. Per-element toggles and auto-reflow are unverified and omitted; only whole-group toggle is provided. Using an injected module may carry game-policy risk—use at your own discretion.", "明確啟用後會向目前受管遊戲處理程序載入實驗元件 PetitPlanetHudAgent.dll，僅修改執行期主 HUD 透明度，不修改遊戲檔案，不接觸無關處理程序。工具結束不會改變遊戲目前顯示狀態，新遊戲處理程序預設顯示。分項開關與自動補位尚未通過實機驗證，目前僅提供整組顯隱；使用注入元件可能涉及遊戲協議風險，請自行評估。", "明示的に接続すると、管理中のゲームプロセスのみに実験的モジュール PetitPlanetHudAgent.dll を読み込み、ゲームファイルや他プロセスに触れず実行時のメイン HUD 透明度のみを変更します。ツールを終了してもゲーム内の表示状態は維持され、新規プロセスは既定で表示されます。個別切り替えと自動配置は未検証のため含めておらず、一括表示/非表示のみ提供します。注入モジュールの利用には規約上のリスクがある点をご了承ください。", "명시적으로 연결하면 관리 중인 게임 프로세스에만 실험적 모듈 PetitPlanetHudAgent.dll을 로드하여 게임 파일이나 다른 프로세스를 건드리지 않고 런타임 메인 HUD 투명도만 변경합니다. 도구를 종료해도 게임 내 표시 상태는 유지되며 새 프로세스는 기본으로 표시됩니다. 개별 스위치 및 자동 재배치는 검증되지 않아 제외했으며 전체 전환만 제공합니다. 주입 모듈 사용에는 게임 약관 위험이 따를 수 있으니 신중히 판단하세요.");
            Add("连接并同步", "Connect & sync", "連線並同步", "接続して同期", "연결 및 동기화");
            Add("重新同步状态", "Resync status", "重新同步狀態", "状態を再同期", "상태 다시 동기화");
            Add("隐藏主 HUD", "Hide main HUD", "隱藏主 HUD", "メイン HUD を隠す", "메인 HUD 숨기기");
            Add("恢复主 HUD", "Restore main HUD", "還原主 HUD", "メイン HUD を復元", "메인 HUD 복원");
            Add("恢复显示", "Restore display", "還原顯示", "表示を復元", "표시 복원");
            Add("前台快捷键", "Foreground hotkey", "前景快速鍵", "前面表示ショートカット", "포그라운드 단축키");
            Add("主 HUD 前台快捷键", "Main HUD foreground hotkey", "主 HUD 前景快速鍵", "メイン HUD 前面ショートカット", "메인 HUD 포그라운드 단축키");
            Add("聚焦后按新快捷键修改，仅游戏前台生效", "Focus and press a new shortcut; active only when the game is foreground", "聚焦後按新快速鍵修改，僅於遊戲前景生效", "フォーカスして新しいキーを押すと変更できます（ゲーム前面時のみ有効）", "포커스 후 새 단축키를 눌러 변경(게임 포그라운드에서만 작동)");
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
            Add("仅游戏前台有效。聚焦输入框后按新快捷键即可修改。", "Game foreground only. Focus the field and press a new shortcut to change.", "僅遊戲前景有效。聚焦輸入框後按新快速鍵即可修改。", "ゲームが前面にある場合のみ有効。入力欄にフォーカスしてキーを押すと変更できます。", "게임 포그라운드에서만 작동합니다. 입력란을 선택한 뒤 새 단축키를 누르세요.");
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
#else
            Add("已停止管理，游戏将继续运行。", "Management stopped. The game will continue running.");
            Add("帧率上限已核对为 {0} FPS", "FPS limit verified at {0} FPS");
            Add("后台上限已核对为 {0} FPS", "Background FPS limit verified at {0} FPS");
            Add("正在核验游戏 PID {0}", "Verifying game PID {0}");
            Add("发现游戏 PID {0}，即将验证并接管。可取消自动接管。", "Found game PID {0}; verifying and attaching soon. You can cancel auto attach.");
            Add("正在等待 PID {0} 加载 UnityPlayer.dll…", "Waiting for PID {0} to load UnityPlayer.dll…");
            Add("配置已保存，但清理临时备份失败：", "Settings saved, but cleaning up the temp backup failed: ");
            Add("共享配置发生并发冲突，已停止自动写入，请核对后重新打开。", "Concurrent conflict in shared settings. Auto-save stopped; review copies and reopen.");
            Add("替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：", "External change detected during replace; external version restored without overwrite. Active: ");
            Add("替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：", "External change detected during replace; active file changed again after restore. Active: ");
            Add("替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：", "External change detected during replace; active file was modified again by another writer and not overwritten. Active: ");
            Add("替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：", "External change detected during replace; a third concurrent write occurred during restore. Not overwritten. Active: ");
            Add("替换时检测到外部更改，但无法安全恢复外部版本（", "External change detected during replace; could not safely restore external version (");
            Add("配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：", "Config file creation ran, but post-write verification could not confirm the active file. Outcome pending. Active: ");
            Add("配置替换已执行，但无法核验原备份，结果待核实。当前活动值：", "Config replacement ran, but the prior backup could not be verified. Outcome pending. Active: ");
            Add("配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：", "Config replacement ran, but the active file could not be verified afterward. Outcome pending. Active: ");
            Add("配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：", "Config replacement ran, but the current active file could not be verified. Outcome pending. Active: ");
            Add("配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：", "Config replacement ran, but the restore backup copy could not be verified. Outcome pending. Active: ");
            Add("配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值：", "Config replacement ran, but the active file could not be verified after restore. Outcome pending. Active: ");
            Add("）。当前活动值：", "). Active: ");
            Add("；原外部版本保存在 ", "; prior external copy: ");
            Add("；第三次写入保存在 ", "; third write copy: ");
            Add("；被替换的备份副本保存在 ", "; displaced backup copy: ");
            Add("；本次编辑保存在 ", "; your edit copy: ");
            Add("；本次编辑副本写入失败", "; failed to save your edit copy");
            Add("。已停止自动写入，请核对后重新打开。", ". Auto-save stopped; review copies and reopen.");
            Add("已结束本次管理，未确认游戏退出，未关闭游戏。", "Management ended. Game exit was not confirmed. The game was not closed.");
            Add("正在停止管理…", "Stopping management…");
            Add("已请求取消，等待当前操作结束。", "Cancellation requested. Waiting for the current operation.");
            Add("已取消接管。", "Attach cancelled.");
            Add("未找到运行中的游戏。", "No running game found.");
            Add("游戏已经在运行中，可以实时修改目标帧率。", "The game is running. You can adjust the FPS target now.");
            Add("接管不支持独占全屏，请先在显示设置中更改模式。", "Change the display mode before attaching. Exclusive fullscreen is unsupported.");
            Add("等待游戏模块超时或权限不足，请手动接管。", "Game module timed out or access was denied. Attach manually.");
            Add("自动检查正在进行，请稍后操作。", "An automatic check is in progress. Try again shortly.");
            Add("正在核验安装路径或进程，请稍后再试。", "Verifying installation path or process. Try again later.");
            Add("会话尚未完成清理，请稍后重试。", "Session cleanup is still running. Try again later.");
            Add("停止超时，请等待现有会话清理。", "Stop timed out. Wait for session cleanup.");
            Add("停止超时，后台清理尚未完成。请稍后再次退出。", "Stop timed out. Background cleanup continues. Try exiting later.");
            Add("取消操作超时，仍在等待清理。请稍后再次退出。", "Cancellation timed out. Wait for cleanup before exiting again.");
            Add("另存本次设置并退出？选择“否”返回编辑。", "Save a copy and quit? Choose No to keep editing.");
            Add("接管游戏", "Attach to game");
            Add("游戏已启动，是否接管？ PID ", "Attach to the running game? PID ");
            Add("核实签名", "Verify signatures");
            Add("仅在信任这两个文件时确认接管。", "Confirm only if you trust both files.");
            Add("数字签名状态确认", "Confirm digital signature status");
            Add("已取消启动未确认数字签名状态的程序。", "Launch cancelled because the signature was not confirmed.");
            Add("config.ini 中包含异常项，已保留有效配置并对异常项恢复默认值。", "Invalid settings in config.ini were reset. Valid settings were kept.");
            Add(" 已保留原配置备份。", " Original settings backed up.");
            Add("保存共享配置失败：", "Could not save shared settings. ");
            Add("窗口调整失败：", "Window adjustment failed. ");
            Add("显示设置未应用：", "Display settings were not applied. ");
            Add("未找到可管理的游戏窗口。", "No manageable game window found.");
            Add("无法打开 GitHub，请检查默认浏览器。", "Cannot open GitHub. Check your default browser.");
            Add("说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。", "Choose Yes only if both PetitPlanet.exe and UnityPlayer.dll are trusted originals. This launch-only confirmation is never saved. PE, pattern, initial value and memory bounds checks still apply.");
            Add("语言", "Language");
            Add("跟随系统", "System default");
            Add("配置冲突", "Settings conflict");
            Add("配置未保存", "Settings not saved");
            Add("保存配置失败。", "Could not save settings.");
            Add("启动并解锁", "Launch & unlock");
            Add("接管已运行游戏", "Attach");
            Add("自动接管", "Auto attach");
            Add("显示配置恢复", "Restore display settings");
            Add("重新识别路径", "Detect path");
            Add("未识别到通过验证的安装路径，请手动浏览。", "No verified install path found. Browse for the game.");
            Add("已识别并验证游戏安装路径。", "Game path verified.");
            Add("请输入 1–1000 的整数，按 Esc 取消。", "Enter 1–1000. Esc cancels.");
            Add("等待启动器启动游戏…", "Waiting for the launcher…");
            Add("已关闭自动接管。", "Auto attach off.");
            Add("显示主窗口", "Show window");
            Add("快捷切换帧率", "Quick FPS");
            Add("退出程序", "Exit");
            Add("目标帧率，1 至 1000", "Target FPS, 1 to 1000");
            Add("取消", "Cancel");
            Add("正在清理", "Cleaning up");
            Add("正在停止…", "Stopping…");
            Add("操作处理中…", "Working…");
            Add("停止管理", "Stop");
            Add("已接管", "Attached");
            Add("已启动", "Launched");
            Add("监控中", "Monitoring");
            Add("核验中", "Checking");
            Add("指定尺寸和刷新率", "Set size and refresh rate");
            Add("（主） ", " (primary) ");
            Add("目标显示器", "Display");
            Add("保持原样", "Unchanged");
            Add("窗口 · 自动居中", "Windowed · centered");
            Add("无边框窗口 · 自动居中", "Borderless window · centered");
            Add("无边框全屏", "Borderless full screen");
            Add("独占全屏请求 · 仅启动时", "Request exclusive full screen at launch");
            Add("窗口模式", "Window mode");
            Add("当前模式", "Current");
            Add("低于正常", "Below normal");
            Add("保持原优先级", "Unchanged");
            Add("高于正常", "Above normal");
            Add("进程优先级", "Priority");
            Add("后台帧率", "Background FPS");
            Add("宽度", "Width");
            Add("高度", "Height");
            Add("刷新率", "Refresh rate");
            Add("请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。", "Use integers. Width 640–32768, height 480–32768, Hz 2–2000, background FPS 1–1000.");
            Add("提示", "Notice");
            Add("错误", "Error");
            Add("启动失败", "Launch failed");
            Add("未知错误", "Unknown error");
            Add("隔离测试 · 不操作游戏", "Offline test · no game access");
            Add("已取消输入。", "Edit canceled.");
            Add("已接受新的目标帧率。", "Target FPS updated.");
            Add("设置超出允许范围。", "Settings out of range.");
            Add("显示器已断开，请重新打开设置并选择。", "Display disconnected. Reopen settings and select a display.");
            Add("不支持此显示模式，请检查尺寸和刷新率。", "Unsupported mode. Check the size and refresh rate.");
            Add("请选择窗口或独占模式，或允许临时切换系统显示模式。", "Choose windowed or exclusive mode, or allow temporary display changes.");
            Add("共享配置已从外部更改，未覆盖。可保留编辑或另存副本后重新打开。", "Shared settings changed elsewhere. Nothing was overwritten. Keep your edits or save a copy and reopen.");
            Add("写入期间共享配置已变化，未覆盖。", "Settings changed during save. Nothing was overwritten.");
            Add("无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。", "Unable to check or activate a running instance. Check the system tray and both launch permissions.");
            Add("增加 1 FPS", "Increase by 1 FPS");
            Add("减少 1 FPS", "Decrease by 1 FPS");
            Add("恢复未完成，已保留记录。", "Recovery incomplete. Record retained. ");
            Add("原显示器已断开，请重新连接原屏后重开工具。", "Reconnect the original display and restart this app.");
            Add("显示模式已更改，保留当前桌面。请核对显示设置，确认后再恢复原模式并重开工具。", "Display mode changed. Current desktop preserved. Verify the settings before restoring the original mode and reopening the app.");
            Add("旧游戏仍在运行或无法确认已退出，请退出旧游戏后重开工具。", "The previous game may still be running. Exit it and reopen this app.");
            Add("请核对原显示器、显示模式及记录访问权限后重开工具。", "Check the original display, its mode and access to recovery data, then reopen the app.");
            Add("恢复记录损坏或不可读。请备份 %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat 并反馈。", "Recovery data is corrupt or unreadable. Back up %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat and report this issue.");
            Add("记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。", "Display, window and priority changes may be blocked until recovery. Check the session for FPS monitoring status.");
            Add("已清理上次会话并核对原显示配置。", "Previous session cleaned up. Display settings verified.");
            Add("游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。", "Game process created but not attached. If the game is running, select Attach.");
            Add("使用提示：请在游戏「设置 → 图像」中关闭垂直同步，再启动或接管游戏。", "Turn off VSync in Settings → Graphics before launching or attaching.");
            Add("点关闭按钮时隐藏到托盘", "Hide in tray on close");
            Add("接管或停止管理", "Attach or stop");
            Add("游戏主程序路径（PetitPlanet.exe）：", "Game path (PetitPlanet.exe)");
            Add("浏览...", "Browse...");
            Add("目标帧率设置（游戏运行中也可实时调整）", "Target FPS (adjustable during play)");
            Add("显示与自动化", "Settings");
            Add("设置将在下次启动或接管时应用。", "Settings apply on next launch or attach.");
            Add("可选启动参数：", "Launch options");
            Add("启动游戏后自动最小化到系统托盘", "Minimize to tray on launch");
            Add("启动《星布谷地》并解锁帧率", "Launch PetitPlanet and unlock FPS");
            Add("状态：就绪", "Status: Ready");
            Add("引擎信息：等待选择游戏路径...", "Engine: Waiting for a game path…");
            Add("状态：未启动", "Status: Idle");
            Add("启动游戏并解锁", "Launch and unlock");
            Add("目标帧率设置（当前：{0} FPS，游戏运行中可实时调整）", "Target: {0} FPS (adjustable during play)");
            Add("目标 {0} FPS", "Target: {0} FPS");
            Add("，不可见时上限 {0} FPS", ", hidden limit {0} FPS");
            Add("，上次核验 {0} FPS。", ", last verified {0} FPS.");
            Add("，等待核验。", ", awaiting verification.");
            Add("保存配置失败：", "Could not save settings. ");
            Add("本次设置已另存到配置目录：", "Saved a copy to the settings folder: ");
            Add("已应用所选设置。", "Selected settings applied.");
            Add("优先级调整失败或不受支持，帧率监控继续。", "Priority adjustment failed or is unsupported. FPS monitoring continues.");
            Add("优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。", "Priority adjustment failed or is unsupported. FPS monitoring continues. Your setting is saved and will retry on the next launch or attach.");
            Add("已请求 Unity 独占全屏，实际模式需在游戏中确认。", "Requested Unity exclusive full screen. Verify the active mode in the game.");
            Add("游戏主程序 (PetitPlanet.exe)|PetitPlanet.exe|可执行文件 (*.exe)|*.exe", "PetitPlanet executable (PetitPlanet.exe)|PetitPlanet.exe|Executables (*.exe)|*.exe");
            Add("引擎信息：首次使用请点击右上角「浏览...」选择 PetitPlanet.exe", "Engine: Click Browse to choose PetitPlanet.exe.");
            Add("引擎信息：路径包含非法字符，请重新选择 PetitPlanet.exe", "Engine: Invalid path. Choose PetitPlanet.exe again.");
            Add("引擎信息：正在检查游戏引擎与特征码...", "Engine: Checking the game engine and signature…");
            Add("选择《星布谷地》主程序 PetitPlanet.exe", "Choose PetitPlanet.exe");
            Add("无效输入，未保存，已恢复原值。", "Invalid input. Previous value restored.");
            Add("结束本次管理", "End session");
            Add("重新监控当前游戏", "Resume monitoring");
            Add("监控已停止，可结束本次管理", "Monitoring stopped. End this session.");
            Add("显示与优先级：", "Display and priority: ");
            Add("状态：", "Status: ");
            Add("已最小化到系统托盘，双击恢复窗口或右键快捷切换帧率。", "Minimized to tray. Double-click to restore or right-click to change FPS.");
            Add("请输入有效整数或按 Esc 取消输入，再退出。", "Enter a valid integer or press Esc to cancel before exiting.");
            Add("另存副本", "Save a copy");
            Add("临时切换系统显示模式，结束管理时恢复", "Temporarily change display mode and restore on stop");
            Add("游戏不可见时降至", "While hidden, use");
            Add("游戏退出并完成恢复后关闭解锁器", "Close after game exit and restoration");
            Add("另存草稿", "Save copy");
            Add("显示与自动化 · 下次启动或接管时应用", "Settings · Applies on next launch or attach");
            Add("最小化、隐藏或完全遮挡时才降帧，部分可见不降帧。", "Only lowers FPS when minimized, hidden or fully covered.");
            Add("FPS，重新可见时恢复目标值", "FPS. Restore when visible.");
            Add("保存", "Save");
            Add("请输入范围内的整数，或取消更改。", "Enter an integer in range or cancel.");
            Add("不可见时降低帧率", "Lower FPS when hidden");
            Add("仅向 Unity 请求独占模式，实际结果需在游戏中核实。接管时无法切换独占模式。", "Check exclusive mode in the game. Unity only receives a request. Exclusive mode is unavailable when attaching.");
            Add("窗口会限制在目标工作区内。仅勾选系统显示模式时切换桌面分辨率和刷新率。", "Window size is limited to the work area. Desktop resolution and refresh rate only change if enabled.");
            Add(" 可继续编辑、重试或另存草稿。", " Keep editing, retry or save a copy.");
            Add("精确输入", "Exact FPS");
            Add("PetitPlanetFpsUnlocker 已在运行中，请检查右下角系统托盘图标。", "PetitPlanetFpsUnlocker is already running. Check the system tray.");
            Add("程序发生未预期异常：", "Unexpected error: ");
            Add("程序遇到严重错误即将退出：", "Fatal error. The application will exit: ");
            Add("引擎信息：", "Engine: ");
            Add("已登记版本", "registered version");
            Add("未登记版本", "unregistered version");
            Add("特征码已就绪", "signature ready");
#endif
            return table;
        }

        private static readonly string[] DynamicLabels = { "游戏已启动，是否接管？ PID ", "保存共享配置失败：", "保存配置失败：", "配置已保存，但清理临时备份失败：", "本次设置已另存到配置目录：", "已存在内容相同的可用副本：", "先前的冲突副本仍保留：", "窗口调整失败：", "显示设置未应用：", "显示与优先级：" };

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

        private static bool TryTranslateConflict(string key, out string translated)
        {
            translated = null;
            string[] prefixes = {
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
            string matchedPrefix = null;
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (key.StartsWith(prefixes[i], StringComparison.Ordinal))
                {
                    matchedPrefix = prefixes[i];
                    break;
                }
            }
            if (matchedPrefix == null) return false;
            string result = T(matchedPrefix) + key.Substring(matchedPrefix.Length);
            string[] tokens = {
                "）。当前活动值：",
                "；原外部版本保存在 ",
                "；第三次写入保存在 ",
                "；被替换的备份副本保存在 ",
                "；本次编辑保存在 ",
                "；本次编辑副本写入失败",
                "。已停止自动写入，请核对后重新打开。"
            };
            for (int i = 0; i < tokens.Length; i++)
                result = result.Replace(tokens[i], T(tokens[i]));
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

#if !DISABLE_XAML_GENERATED_MAIN
        internal static Action MenuLabels(ContextMenuStrip menu)
        {
            Action update = delegate { };
            foreach (ToolStripItem item in menu.Items)
            {
                var refresh = Label(() => item.Text, text => item.Text = text);
                item.TextChanged += delegate { refresh(); };
                update += refresh;
            }
            return update;
        }
        internal static Action Bind(Control root, ToolTip tips)
        {
            Action update = delegate { };
            if (root is ButtonBase || root is Label || root is GroupBox || root is Form)
            {
                var refresh = Label(() => root.Text, text => root.Text = text);
                root.TextChanged += delegate { refresh(); };
                update += refresh;
            }
            if (!string.IsNullOrEmpty(root.AccessibleName))
                update += Label(() => root.AccessibleName, text => root.AccessibleName = text);
            if (tips != null && !string.IsNullOrEmpty(tips.GetToolTip(root)))
                update += Label(() => tips.GetToolTip(root), text => tips.SetToolTip(root, text));
            if (!(root is UpDownBase || root is TextBoxBase || root is ComboBox))
                foreach (Control child in root.Controls) update += Bind(child, tips);
            return update;
        }
#endif
    }

#if !DISABLE_XAML_GENERATED_MAIN
    public sealed partial class MainForm
    {
        private Action refreshLabels;

        private void InitLanguage()
        {
            Localization.Use(_config);
            refreshLabels = Localization.Bind(this, _toolTip) + Localization.MenuLabels(_trayMenu);
            RefreshLanguage();
        }

        internal void RefreshLanguage()
        {
            if (refreshLabels == null || IsDisposed) return;
            refreshLabels();
            _grpFps.Text = string.Format(Localization.T("目标帧率设置（当前：{0} FPS，游戏运行中可实时调整）"), _config.TargetFps);
            RefreshDisplayStatus();
            if (_lastStatusProvider != null) UpdateStatusDynamic(_lastStatusProvider, _lastStatusError, _lastStatusWarn);
            else if (_lastStatusRaw != null) UpdateStatus(_lastStatusRaw, _lastStatusError, _lastStatusWarn);
            ApplyEngineState(_engine.State);
            foreach (var label in new[] { _lblDisplay, _lblStatus, _lblEngineInfo })
                _toolTip.SetToolTip(label, label.Text);
        }
    }
#endif
}
