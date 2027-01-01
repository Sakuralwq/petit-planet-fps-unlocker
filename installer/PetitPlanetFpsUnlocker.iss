; Pass /DStage=<absolute payload directory> /DHelper=<absolute helper EXE>
; /DManifest=<absolute managed-file list> /DVersion=1.1.0 /O<absolute output directory> to ISCC.
#define Product "PetitPlanetFpsUnlocker"
#define Identity "5AE36283-B01D-4DEF-8C19-6139730E0D85"
#define Display Version

[Setup]
AppId={{{#Identity}}
AppName={#Product}
AppVersion={#Display}
AppVerName={#Product} · {#Version}
VersionInfoVersion={#Version}.0
VersionInfoProductVersion={#Version}.0
VersionInfoTextVersion={#Display}
VersionInfoProductTextVersion={#Display}
VersionInfoProductName={#Product}
VersionInfoDescription={#Product} · {#Display} Setup
OutputBaseFilename={#Product}-v{#Version}-Setup-x64
SetupIconFile=..\src\WinUI\Assets\Farm.ico
UninstallDisplayIcon={app}\{#Product}.exe
WizardStyle=modern dynamic includetitlebar
WizardSizePercent=110
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
DefaultDirName={localappdata}\Programs\{#Product}
UsePreviousAppDir=yes
UsePreviousTasks=yes
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
DirExistsWarning=no
PrivilegesRequired=lowest
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
SetupMutex=PetitPlanetFpsUnlocker_110_Setup,PetitPlanetFpsUnlocker_Setup
AppMutex=PetitPlanetFpsUnlocker_SingleInstance_Mutex
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zhCN"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "zhTW"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Helper}"; DestName: "RuntimeCheck.exe"; Flags: dontcopy
Source: "{#Manifest}"; DestName: "install-manifest.new"; Flags: dontcopy
Source: "{#Stage}\Microsoft.WindowsAppRuntime.Bootstrap.dll"; Flags: dontcopy
Source: "{#Stage}\{#Product}.runtimeconfig.json"; Flags: dontcopy
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: ignoreversion overwritereadonly recursesubdirs createallsubdirs

[UninstallDelete]
Type: files; Name: "{app}\.install-manifest.txt"

[Icons]
Name: "{userprograms}\{#Product}"; Filename: "{app}\{#Product}.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#Product}"; Filename: "{app}\{#Product}.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Product}.exe"; Description: "{cm:LaunchProgram,{#Product}}"; Flags: postinstall nowait skipifsilent runasoriginaluser

[CustomMessages]
en.PathError=Select an empty, writable local folder outside the game directory. For an upgrade use the previous installation folder.
zhCN.PathError=请选择游戏目录以外、可写的本地空文件夹。升级时请使用原安装目录。
zhTW.PathError=請選取遊戲目錄以外、可寫入的本機空白資料夾。升級時請使用原安裝目錄。
ja.PathError=ゲームのフォルダー以外で書き込み可能な空のローカルフォルダーを選択してください。更新時は以前のインストール先を使用してください。
ko.PathError=게임 폴더 외부에서 쓰기 가능한 빈 로컬 폴더를 선택하세요. 업데이트 시 기존 설치 폴더를 사용하세요.
en.Downgrade=A newer or unrecognized installation exists. Verify the installed version before proceeding.
zhCN.Downgrade=已有较新版本或无法确认安装版本。请先核对已安装的版本。
zhTW.Downgrade=已有較新版本或無法確認安裝版本。請先確認已安裝的版本。
ja.Downgrade=新しいバージョンまたは不明なバージョンが存在します。インストール済みのバージョンを確認してください。
ko.Downgrade=새 버전 또는 알 수 없는 버전이 설치되어 있습니다. 설치된 버전을 확인하세요.
en.Confirm=Download and install only the following Microsoft prerequisites? Windows may request administrator approval. Shared runtimes will remain after uninstall.
zhCN.Confirm=是否下载并安装以下微软运行库？Windows 可能请求管理员授权。卸载应用时保留共享运行库。
zhTW.Confirm=要下載並安裝下列 Microsoft 執行階段嗎？Windows 可能會要求系統管理員授權。解除安裝時會保留共用執行階段。
ja.Confirm=以下の Microsoft ランタイムをダウンロードしてインストールしますか？管理者の承認が必要な場合があります。アプリを削除しても共有ランタイムは残ります。
ko.Confirm=다음 Microsoft 런타임을 다운로드하고 설치할까요? 관리자 승인이 필요할 수 있습니다. 앱을 제거해도 공유 런타임은 유지됩니다.
en.Missing=Missing
zhCN.Missing=缺失
zhTW.Missing=缺少
ja.Missing=未インストール
ko.Missing=없음
en.Incompatible=Incompatible
zhCN.Incompatible=不兼容
zhTW.Incompatible=不相容
ja.Incompatible=互換性なし
ko.Incompatible=호환되지 않음
en.Unknown=Cannot verify prerequisites. Check access, free space and the x64 runtime installations for this user. Repair them manually if necessary, then retry.
zhCN.Unknown=无法确认依赖。请检查权限、磁盘空间和当前用户的 x64 运行库，必要时手动修复后重试。
zhTW.Unknown=無法確認相依性。請檢查權限、磁碟空間和目前使用者的 x64 執行階段，必要時手動修復後再試一次。
ja.Unknown=依存関係を確認できません。アクセス許可、空き容量と現在のユーザーの x64 ランタイムを確認し、必要に応じて修復してから再試行してください。
ko.Unknown=종속성을 확인할 수 없습니다. 권한, 디스크 공간 및 현재 사용자의 x64 런타임을 확인하고 필요한 경우 수동으로 복구한 후 다시 시도하세요.
en.Failed=Download, verification or installation did not complete. Check network, proxy, free space and permissions, or install manually and retry.
zhCN.Failed=下载、校验或安装未完成。请检查网络、代理、磁盘空间和权限，或手动安装后重试。
zhTW.Failed=下載、驗證或安裝未完成。請檢查網路、Proxy、磁碟空間及權限，或手動安裝後重試。
ja.Failed=ダウンロード、検証またはインストールが完了しませんでした。ネットワーク、プロキシ、空き容量と権限を確認するか、手動でインストールしてから再試行してください。
ko.Failed=다운로드, 검증 또는 설치가 완료되지 않았습니다. 네트워크, 프록시, 디스크 공간 및 권한을 확인하거나 수동으로 설치한 후 다시 시도하세요.
en.Reboot=Restart Windows before running Setup again.
zhCN.Reboot=请重新启动 Windows 后再次运行安装程序。
zhTW.Reboot=請重新啟動 Windows 後再次執行安裝程式。
ja.Reboot=Windows を再起動してから、セットアップをもう一度実行してください。
ko.Reboot=Windows를 다시 시작한 후 설치 프로그램을 다시 실행하세요.
en.ExitTool=Exit the tool from the system tray, then retry. The game can keep running.
zhCN.ExitTool=请在系统托盘退出工具后重试。游戏可以继续运行。
zhTW.ExitTool=請從系統匣結束工具後再試一次。遊戲可以繼續執行。
ja.ExitTool=通知領域からツールを終了して再試行してください。ゲームはそのまま続けられます。
ko.ExitTool=시스템 트레이에서 도구를 종료한 후 다시 시도하세요. 게임은 계속 실행해도 됩니다.
en.ObsoleteRetained=Some obsolete files were kept because their contents changed, lacked a verification digest, could not be read, or were in use. Review the install log for details.
zhCN.ObsoleteRetained=部分旧版文件因内容已更改、缺少校验摘要、无法读取或正在被占用而被保留，未自动删除。请查看安装日志了解详情。
zhTW.ObsoleteRetained=部分舊版檔案因內容已變更、缺少驗證摘要、無法讀取或正在使用中而被保留，未自動刪除。請查看安裝記錄了解詳情。
ja.ObsoleteRetained=一部の旧ファイルは、内容の変更・検証ダイジェスト欠落・読み取り不可・使用中のため保持されました。詳細はインストールログを確認してください。
ko.ObsoleteRetained=일부 이전 파일은 내용 변경, 검증 요약 누락, 읽기 불가 또는 사용 중으로 인해 보존되었습니다. 자세한 내용은 설치 로그를 확인하세요.
en.ManifestUpdateFailed=Managed file manifest could not be updated. Future upgrades may retain obsolete files until repaired. Review the install log for details.
zhCN.ManifestUpdateFailed=受管文件清单未能更新，后续升级可能暂留旧文件。请查看安装日志了解详情。
zhTW.ManifestUpdateFailed=受管檔案清單無法更新，後續升級可能暫留舊檔案。請查看安裝記錄了解詳情。
ja.ManifestUpdateFailed=管理対象ファイル一覧を更新できませんでした。次回の更新で旧ファイルが残る場合があります。詳細はインストールログを確認してください。
ko.ManifestUpdateFailed=관리 파일 목록을 업데이트하지 못했습니다. 이후 업그레이드에서 이전 파일이 보존될 수 있습니다. 자세한 내용은 설치 로그를 확인하세요.
en.AttrRestoreFailed=Could not verify restoration of read-only attributes for:
zhCN.AttrRestoreFailed=未能确认以下文件的只读属性已恢复：
zhTW.AttrRestoreFailed=無法確認下列檔案的唯讀屬性已還原：
ja.AttrRestoreFailed=以下のファイルで読み取り専用属性の復元を確認できませんでした:
ko.AttrRestoreFailed=다음 파일의 읽기 전용 속성 복원을 확인하지 못했습니다:
en.ConfirmMissing=A previous installation record was found, but the original folder no longer exists. Choose a folder to reinstall? Personal settings will be kept.
zhCN.ConfirmMissing=检测到旧版安装记录，但原安装目录已不存在。是否选择文件夹重新安装？个人设置将保留。
zhTW.ConfirmMissing=偵測到舊版安裝記錄，但原安裝資料夾已不存在。是否選取資料夾重新安裝？個人設定將保留。
ja.ConfirmMissing=以前のインストール記録が見つかりましたが、元のフォルダーは存在しません。フォルダーを選択して再インストールしますか？個人設定は保持されます。
ko.ConfirmMissing=이전 설치 기록이 감지되었지만 기존 설치 폴더가 없습니다. 폴더를 선택해 다시 설치하시겠습니까? 개인 설정은 유지됩니다.
en.ConfirmEmpty=A previous installation record was found, but the original folder is empty. Choose a folder to reinstall? Personal settings will be kept.
zhCN.ConfirmEmpty=检测到旧版安装记录，但原安装目录为空。是否选择文件夹重新安装？个人设置将保留。
zhTW.ConfirmEmpty=偵測到舊版安裝記錄，但原安裝資料夾為空。是否選取資料夾重新安裝？個人設定將保留。
ja.ConfirmEmpty=以前のインストール記録が見つかりましたが、元のフォルダーは空です。フォルダーを選択して再インストールしますか？個人設定は保持されます。
ko.ConfirmEmpty=이전 설치 기록이 감지되었지만 기존 설치 폴더가 비어 있습니다. 폴더를 선택해 다시 설치하시겠습니까? 개인 설정은 유지됩니다.
en.BtnReinstall=Reinstall
zhCN.BtnReinstall=重新安装
zhTW.BtnReinstall=重新安裝
ja.BtnReinstall=再インストール
ko.BtnReinstall=다시 설치
en.BtnCancel=Cancel
zhCN.BtnCancel=取消
zhTW.BtnCancel=取消
ja.BtnCancel=キャンセル
ko.BtnCancel=취소
en.UpgradeNote=Upgrading the existing installation in place. To move to another drive or folder, uninstall normally first.
zhCN.UpgradeNote=将沿用原安装目录进行升级。如需更换盘符或目录，请先正常卸载。
zhTW.UpgradeNote=將沿用原安裝資料夾進行升級。如需更換磁碟機或資料夾，請先正常解除安裝。
ja.UpgradeNote=既存のインストール先をそのまま更新します。別のドライブやフォルダーへ移動する場合は、先に通常の手順でアンインストールしてください。
ko.UpgradeNote=기존 설치 폴더를 그대로 유지하여 업그레이드합니다. 다른 드라이브나 폴더로 이동하려면 먼저 정상적으로 제거하세요.
en.RecoveryNote=Reinstall mode: choose an empty local folder outside the game directory, or the original location. Personal settings will be kept.
zhCN.RecoveryNote=重新安装模式：请选择游戏目录以外的空文件夹或原位置。个人设置将保留。
zhTW.RecoveryNote=重新安裝模式：請選取遊戲資料夾以外的空白資料夾或原位置。個人設定將保留。
ja.RecoveryNote=再インストールモード：ゲームのフォルダー以外の空のローカルフォルダーまたは元の場所を選択してください。個人設定は保持されます。
ko.RecoveryNote=재설치 모드: 게임 폴더 외부의 빈 로컬 폴더 또는 기존 위치를 선택하세요. 개인 설정은 유지됩니다.
en.UpgradePathMismatch=An existing valid installation is registered at another folder. Upgrades must use the original folder; uninstall normally first to change drives or folders.
zhCN.UpgradePathMismatch=检测到有效旧版安装在其他目录。升级必须沿用原目录；如需更换盘符或目录，请先在「已安装的应用」中正常卸载。
zhTW.UpgradePathMismatch=偵測到有效的舊版安裝位於其他資料夾。升級必須沿用原資料夾；如需更換磁碟機或資料夾，請先在「已安裝的應用程式」中正常解除安裝。
ja.UpgradePathMismatch=有効な既存インストールが別のフォルダーにあります。更新は元のフォルダーを使用してください。ドライブやフォルダーを変更する場合は先に通常の手順でアンインストールしてください。
ko.UpgradePathMismatch=유효한 기존 설치가 다른 폴더에 등록되어 있습니다. 업그레이드는 기존 폴더를 사용해야 하며, 드라이브나 폴더를 변경하려면 먼저 정상적으로 제거하세요.
en.PrevIncomplete=The previous installation folder still contains files but is incomplete or occupied by other content. Existing files will NOT be overwritten or deleted. Restore the original folder, uninstall normally from Installed apps, or inspect and back up those files before choosing a separate new folder.
zhCN.PrevIncomplete=原安装目录仍有文件，但安装标志不全或被其他内容占用。为保护现存文件，安装器不会覆盖或删除它们。请恢复原目录、通过「已安装的应用」正常卸载，或核验备份后改用独立新目录。
zhTW.PrevIncomplete=原安裝資料夾仍有檔案，但安裝標記不全或被其他內容佔用。為保護現存檔案，安裝程式不會覆寫或刪除它們。請還原原資料夾、透過「已安裝的應用程式」正常解除安裝，或核驗備份後改用獨立新資料夾。
ja.PrevIncomplete=元のインストール先にファイルが残っていますが、構成が不完全か別の内容が存在します。既存ファイルは上書き・削除されません。元のフォルダーを復元するか、「インストールされているアプリ」から削除するか、確認・バックアップ後に別の新しいフォルダーを使用してください。
ko.PrevIncomplete=기존 설치 폴더에 파일이 남아 있지만 구성이 불완전하거나 다른 내용이 있습니다. 기존 파일은 덮어쓰거나 삭제하지 않습니다. 원본 폴더를 복원하거나 '설치된 앱'에서 제거하거나 파일을 확인·백업한 뒤 별도의 새 폴더를 사용하세요.
en.PrevVolumeOffline=The drive of the previous installation is offline or unavailable. Reconnect the drive and retry. The existing record has been kept.
zhCN.PrevVolumeOffline=原安装目录所在盘符当前离线或不可用。请重新连接对应磁盘后重试，原有安装记录已保留。
zhTW.PrevVolumeOffline=原安裝資料夾所在的磁碟機目前離線或無法使用。請重新連線後再試，原有安裝記錄已保留。
ja.PrevVolumeOffline=元のインストール先のドライブがオフラインまたは利用できません。ドライブを再接続して再試行してください。既存の記録は保持されます。
ko.PrevVolumeOffline=기존 설치 폴더의 드라이브가 오프라인이거나 사용할 수 없습니다. 드라이브를 다시 연결한 후 시도하세요. 기존 기록은 유지됩니다.
en.PrevAccessDenied=Access to the previous installation folder or its parent was denied. Check permissions and retry. The existing record has been kept and Setup will not elevate automatically.
zhCN.PrevAccessDenied=无权访问原安装目录或其父目录。请检查权限后重试，原有安装记录已保留，安装器不会自动提权。
zhTW.PrevAccessDenied=無法存取原安裝資料夾或其上層資料夾。請檢查權限後重試，原有安裝記錄已保留，安裝程式不會自動提升權限。
ja.PrevAccessDenied=元のインストール先または親フォルダーへのアクセスが拒否されました。権限を確認して再試行してください。既存の記録は保持され、自動昇格は行いません。
ko.PrevAccessDenied=기존 설치 폴더 또는 상위 폴더에 액세스할 수 없습니다. 권한을 확인하고 다시 시도하세요. 기존 기록은 유지되며 자동으로 권한을 상승하지 않습니다.
en.PrevInvalidPath=The registered previous installation path is invalid or points to a non-fixed or game directory. Verify the record before retrying. The existing record has been kept.
zhCN.PrevInvalidPath=旧版安装记录中的路径异常，或指向非本地固定磁盘/游戏目录。请核对记录后重试，原有记录已保留。
zhTW.PrevInvalidPath=舊版安裝記錄中的路徑異常，或指向非本機固定磁碟/遊戲資料夾。請核對記錄後重試，原有記錄已保留。
ja.PrevInvalidPath=登録済みの元のインストールパスが無効か、ローカル固定ディスク以外またはゲームフォルダーを指しています。記録を確認して再試行してください。
ko.PrevInvalidPath=등록된 기존 설치 경로가 잘못되었거나 로컬 고정 드라이브가 아니거나 게임 폴더를 가리킵니다. 기록을 확인한 후 다시 시도하세요.
en.PrevReparse=The previous installation folder, an ancestor, or an entry inside it is a symbolic link or junction. Setup cannot verify it safely and has kept the existing record.
zhCN.PrevReparse=原安装目录、父目录或其内部条目包含符号链接或联接点。安装器无法安全判定，已保留原有记录。
zhTW.PrevReparse=原安裝資料夾、上層資料夾或其內部項目包含符號連結或連接點。安裝程式無法安全判定，已保留原有記錄。
ja.PrevReparse=元のインストール先、親フォルダー、または内部項目にシンボリックリンクまたはジャンクションが含まれています。安全に判定できないため記録を保持しました。
ko.PrevReparse=기존 설치 폴더, 상위 폴더 또는 내부 항목에 심볼릭 링크나 정션이 포함되어 있습니다. 안전하게 확인할 수 없어 기존 기록을 유지했습니다.
en.PrevUnknown=Cannot safely verify the previous installation record or folder status. The existing record has been kept. Check access and disk status, then retry.
zhCN.PrevUnknown=无法安全确认旧版安装记录或原目录状态，已保留原有记录。请检查记录、权限与磁盘状态后重试。
zhTW.PrevUnknown=無法安全確認舊版安裝記錄或原資料夾狀態，已保留原有記錄。請檢查記錄、權限與磁碟狀態後重試。
ja.PrevUnknown=以前のインストール記録またはフォルダー状態を安全に確認できません。記録を保持しました。アクセス許可やディスク状態を確認して再試行してください。
ko.PrevUnknown=이전 설치 기록이나 폴더 상태를 안전하게 확인할 수 없어 기록을 유지했습니다. 권한과 디스크 상태를 확인한 후 다시 시도하세요.
en.SilentOrphan=Silent installation cannot continue when a previous installation record has a missing or empty folder. Run Setup interactively to confirm reinstalling.
zhCN.SilentOrphan=检测到旧版安装记录但原目录缺失或为空，静默安装不会自动确认。请以交互模式运行安装向导进行确认。
zhTW.SilentOrphan=偵測到舊版安裝記錄但原資料夾遺失或為空，靜默安裝不會自動確認。請以互動模式執行安裝精靈確認。
ja.SilentOrphan=以前のインストール記録に対して元のフォルダーが存在しないか空のため、サイレントインストールは続行できません。対話モードで実行して確認してください。
ko.SilentOrphan=이전 설치 기록의 기존 폴더가 없거나 비어 있어 자동(무인) 설치를 진행할 수 없습니다. 대화형으로 실행하여 확인하세요.
en.StateChanged=The previous installation state or registration changed while Setup was open. Setup has stopped to protect your data. Close and reopen Setup to re-check.
zhCN.StateChanged=安装期间检测到旧版目录或安装记录发生变化。为保护数据，安装已停止，请关闭并重新运行安装向导以重新检测。
zhTW.StateChanged=安裝期間偵測到舊版資料夾或安裝記錄已變更。為保護資料，安裝已停止，請關閉並重新執行安裝精靈以重新偵測。
ja.StateChanged=セットアップ中に以前のフォルダーまたは登録状態が変化しました。保護のため中止しました。閉じてから再度実行してください。
ko.StateChanged=설치 중 이전 폴더 또는 등록 상태가 변경되었습니다. 데이터 보호를 위해 중지했으니 닫고 다시 실행하세요.
en.DestInvalidPath=Select a valid local fixed-drive folder path (not a drive root, UNC path, or trailing dot/space).
zhCN.DestInvalidPath=请选择有效的本地固定磁盘文件夹路径（不能是磁盘根目录、网络路径，也不能以点或空格结尾）。
zhTW.DestInvalidPath=請選取有效的本機固定磁碟資料夾路徑（不可為磁碟根目錄、網路路徑，也不可結尾為點或空白）。
ja.DestInvalidPath=有効なローカル固定ドライブのフォルダーパスを選択してください（ルートやネットワークパス、末尾のピリオド・空白は不可）。
ko.DestInvalidPath=올바른 로컬 고정 드라이브 폴더 경로를 선택하세요(루트, 네트워크 경로, 끝 점/공백 불가).
en.DestVolumeOffline=The selected drive is offline or unavailable. Choose an available local drive.
zhCN.DestVolumeOffline=所选盘符离线或不可用，请选择可用的本地固定磁盘。
zhTW.DestVolumeOffline=所選磁碟機離線或無法使用，請選取可用的本機固定磁碟。
ja.DestVolumeOffline=選択したドライブはオフラインまたは利用できません。利用可能なローカルドライブを選択してください。
ko.DestVolumeOffline=선택한 드라이브가 오프라인이거나 사용할 수 없습니다. 사용 가능한 로컬 드라이브를 선택하세요.
en.DestAccessDenied=Access denied or the selected folder is not writable. Choose a writable folder for your account.
zhCN.DestAccessDenied=所选目录无访问权限或不可写，请选择当前账户可写的文件夹。
zhTW.DestAccessDenied=所選資料夾無存取權限或不可寫入，請選取目前帳戶可寫入的資料夾。
ja.DestAccessDenied=選択したフォルダーへのアクセスまたは書き込みが拒否されました。書き込み可能なフォルダーを選択してください。
ko.DestAccessDenied=선택한 폴더에 액세스하거나 쓸 수 없습니다. 쓰기 가능한 폴더를 선택하세요.
en.DestReparse=The selected folder or one of its ancestors contains a symbolic link or junction. Choose a regular local folder.
zhCN.DestReparse=所选目录或其父目录包含符号链接或联接点，请选择普通本地文件夹。
zhTW.DestReparse=所選資料夾或其上層資料夾包含符號連結或連接點，請選取一般本機資料夾。
ja.DestReparse=選択したフォルダーまたは親フォルダーにシンボリックリンク・ジャンクションが含まれています。通常のローカルフォルダーを選択してください。
ko.DestReparse=선택한 폴더 또는 상위 폴더에 심볼릭 링크나 정션이 있습니다. 일반 로컬 폴더를 선택하세요.
en.DestGameDir=Do not install inside the game directory or any of its subfolders. Choose a separate folder.
zhCN.DestGameDir=请勿安装到游戏目录或其子目录中，请选择独立文件夹。
zhTW.DestGameDir=請勿安裝到遊戲資料夾或其子資料夾中，請選取獨立資料夾。
ja.DestGameDir=ゲームフォルダーやそのサブフォルダー内にはインストールできません。別のフォルダーを選択してください。
ko.DestGameDir=게임 폴더 또는 하위 폴더에는 설치할 수 없습니다. 별도의 폴더를 선택하세요.
en.DestNotEmpty=The selected folder is not empty or is a file. Choose a new or empty folder.
zhCN.DestNotEmpty=所选目录非空或为文件，请选择新建文件夹或空文件夹。
zhTW.DestNotEmpty=所選資料夾非空或為檔案，請選取新資料夾或空白資料夾。
ja.DestNotEmpty=選択したフォルダーが空ではないか、ファイルです。新しいフォルダーまたは空のフォルダーを選択してください。
ko.DestNotEmpty=선택한 폴더가 비어 있지 않거나 파일입니다. 새 폴더 또는 빈 폴더를 선택하세요.
en.DestUpgradeInvalid=The existing installation folder is missing required program or uninstall files. Close Setup and re-run to inspect the installation status.
zhCN.DestUpgradeInvalid=原安装目录缺少必需的程序或卸载数据文件。请关闭并重新运行安装向导以重新检测安装状态。
zhTW.DestUpgradeInvalid=原安裝資料夾缺少必要的程式或解除安裝資料檔。請關閉並重新執行安裝精靈以重新偵測安裝狀態。
ja.DestUpgradeInvalid=元のインストール先に必要なプログラムまたはアンインストールファイルがありません。閉じてから再度実行し状態を確認してください。
ko.DestUpgradeInvalid=기존 설치 폴더에 필수 프로그램 또는 제거 데이터 파일이 없습니다. 설치 프로그램을 닫고 다시 실행해 상태를 확인하세요.
en.HelperError=The installer helper could not verify the folder status. Close Setup and retry.
zhCN.HelperError=安装辅助程序无法安全核验目录状态，请关闭后重试。
zhTW.HelperError=安裝輔助程式無法安全核驗資料夾狀態，請關閉後再試一次。
ja.HelperError=インストーラー補助プログラムがフォルダー状態を検証できませんでした。閉じてから再試行してください。
ko.HelperError=설치 도우미가 폴더 상태를 안전하게 확인할 수 없습니다. 닫고 다시 시도하세요.

[Code]
const
  Registration = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Identity}}_is1';
  DesktopUrl = 'https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe';
  DesktopHash = 'CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3';
  RuntimeUrl = 'https://download.microsoft.com/download/5ac018bb-e41f-46bc-a070-1d2b1672caf6/WindowsAppRuntimeInstall-x64.exe';
  RuntimeHash = '868F590FB7C3D714F00DE4131B2C2B7108147FE3F52E4C6CB00A343918305F4F';
  DesktopName = 'DesktopRuntime.exe';
  RuntimeName = 'WindowsAppRuntimeInstall.exe';
  DesktopLabel = '.NET Desktop Runtime x64 10.0.16 (60,025,416 B, builds.dotnet.microsoft.com)';
  RuntimeLabel = 'Windows App Runtime x64 2.7.2 (125,485,368 B, download.microsoft.com)';

var
  Downloads: TDownloadWizardPage;
  Desktop, Runtime: Integer;
  RebootPending, TimedOut: Boolean;
  OldRegExists, RecoveryMode, RecoveryConfirmed: Boolean;
  OldDisplayName, OldDisplayVersion, OldInstallLocation, OldAppPath, OldUninstallString, OldUninstallStem: String;
  OldPrevState, CustomExitCode: Integer;
  DirNoteLabel: TNewStaticText;

function QuoteArg(const S: String): String;
var
  I, Backslashes: Integer;
begin
  Backslashes := 0;
  I := Length(S);
  while (I >= 1) and (S[I] = '\') do begin
    Backslashes := Backslashes + 1;
    I := I - 1;
  end;
  Result := '"' + S;
  for I := 1 to Backslashes do
    Result := Result + '\';
  Result := Result + '"';
end;

function Check(const Args: String): Integer;
var
  Code: Integer;
begin
  Result := 12;
  if Exec(ExpandConstant('{tmp}\RuntimeCheck.exe'), Args, ExpandConstant('{tmp}'),
          SW_HIDE, ewWaitUntilTerminated, Code) then Result := Code;
end;

function PrevReasonName(Code: Integer): String;
begin
  case Code of
    30: Result := 'PrevValid';
    31: Result := 'PrevMissing';
    32: Result := 'PrevEmpty';
    33: Result := 'PrevIncomplete';
    34: Result := 'PrevVolumeOffline';
    35: Result := 'PrevAccessDenied';
    36: Result := 'PrevInvalidPath';
    37: Result := 'PrevReparse';
  else
    Result := 'PrevUnknown';
  end;
end;

function PrevReasonMessage(Code: Integer): String;
begin
  case Code of
    12: Result := CustomMessage('HelperError');
    33: Result := CustomMessage('PrevIncomplete');
    34: Result := CustomMessage('PrevVolumeOffline');
    35: Result := CustomMessage('PrevAccessDenied');
    36: Result := CustomMessage('PrevInvalidPath');
    37: Result := CustomMessage('PrevReparse');
  else
    Result := CustomMessage('PrevUnknown');
  end;
end;

function DestReasonMessage(Code: Integer): String;
begin
  case Code of
    41: Result := CustomMessage('DestInvalidPath');
    42: Result := CustomMessage('DestVolumeOffline');
    43: Result := CustomMessage('DestAccessDenied');
    44: Result := CustomMessage('DestReparse');
    45: Result := CustomMessage('DestGameDir');
    46: Result := CustomMessage('DestNotEmpty');
    47: Result := CustomMessage('DestUpgradeInvalid');
  else
    Result := CustomMessage('HelperError');
  end;
end;

function MatchesProductIdentity(const DisplayName: String): Boolean;
var
  ProductVersion: String;
  Split: Integer;
begin
  ProductVersion := OldDisplayVersion;
  Split := Pos(' v', ProductVersion);
  if Split > 0 then ProductVersion := Copy(ProductVersion, 1, Split - 1);
  Result := (DisplayName = '{#Product} · ' + ProductVersion) or
            (DisplayName = '{#Product} · ' + OldDisplayVersion);
end;

function OpenRegistration(Key: LongWord; SubKey: String; Options, Access: LongWord; var Handle: LongWord): Integer;
  external 'RegOpenKeyExW@advapi32.dll stdcall';
function CloseRegistration(Handle: LongWord): Integer;
  external 'RegCloseKey@advapi32.dll stdcall';

procedure ReadCurrentRegistration(var RegExists: Boolean; var DName, DVer, Loc, AppPath, Uninst: String);
var
  Handle: LongWord;
  Status: Integer;
begin
  { Query HKCU with KEY_QUERY_VALUE and KEY_WOW64_64KEY. Only absence permits a fresh install. }
  Status := OpenRegistration($80000001, Registration, 0, $101, Handle);
  if Status = 0 then CloseRegistration(Handle)
  else if (Status <> 2) and (Status <> 3) then begin
    Log('stage=Registration reason=QueryFailed');
    if Status = 5 then RaiseException(CustomMessage('PrevAccessDenied'))
    else RaiseException(CustomMessage('PrevUnknown'));
  end;
  RegExists := Status = 0;
  DName := '';
  DVer := '';
  Loc := '';
  AppPath := '';
  Uninst := '';
  if not RegExists then exit;
  RegQueryStringValue(HKCU64, Registration, 'DisplayName', DName);
  RegQueryStringValue(HKCU64, Registration, 'DisplayVersion', DVer);
  RegQueryStringValue(HKCU64, Registration, 'InstallLocation', Loc);
  RegQueryStringValue(HKCU64, Registration, 'Inno Setup: App Path', AppPath);
  RegQueryStringValue(HKCU64, Registration, 'UninstallString', Uninst);
end;

function AllowedVersionFrom(RegExists: Boolean; const Text: String): Boolean;
var
  Old, New: Int64;
  CleanText: String;
  Split, Iteration: Integer;
begin
  Result := False;
  if not RegExists then begin Result := True; exit; end;
  if Length(Text) = 0 then exit;
  CleanText := Text;
  Split := Pos(' v', CleanText);
  Iteration := 2147483647;  { A final release sorts after every candidate }
  if Split > 0 then begin
    Iteration := StrToIntDef(Copy(CleanText, Split + 2, Length(CleanText)), 0);
    if Iteration < 1 then exit;
    CleanText := Copy(CleanText, 1, Split - 1);
  end;
  if not StrToVersion(CleanText, Old) or not StrToVersion('{#Version}', New) then exit;
  Result := (ComparePackedVersion(Old, New) < 0) or
            ((Old = New) and (Iteration <= 2147483647));
end;

function TryExtractUninstallStem(const CleanLoc, Uninst: String; var Stem: String): Boolean;
var
  Prefix, Digits, Suffix: String;
  LocLen: Integer;
begin
  Result := False;
  Stem := '';
  LocLen := Length(CleanLoc);
  if Length(Uninst) <> LocLen + 15 then exit;
  Prefix := '"' + CleanLoc + '\unins';
  if CompareText(Copy(Uninst, 1, LocLen + 7), Prefix) <> 0 then exit;
  Digits := Copy(Uninst, LocLen + 8, 3);
  if (Digits[1] < '0') or (Digits[1] > '9') or
     (Digits[2] < '0') or (Digits[2] > '9') or
     (Digits[3] < '0') or (Digits[3] > '9') then exit;
  Suffix := Copy(Uninst, LocLen + 11, 5);
  if CompareText(Suffix, '.exe"') <> 0 then exit;
  Stem := 'unins' + Digits;
  Result := True;
end;

function InspectRegistrationState(RegExists: Boolean; const DName, Loc, AppPath, Uninst: String; var OutStem: String): Integer;
var
  CleanLoc, CleanAppPath, Stem: String;
begin
  OutStem := '';
  if not RegExists then begin Result := 0; exit; end;
  if not MatchesProductIdentity(DName) then begin Result := 38; exit; end;
  CleanLoc := RemoveBackslashUnlessRoot(Trim(Loc));
  if (Length(CleanLoc) < 4) or (Pos('"', CleanLoc) <> 0) then begin Result := 38; exit; end;
  if Length(Trim(AppPath)) > 0 then begin
    CleanAppPath := RemoveBackslashUnlessRoot(Trim(AppPath));
    if CompareText(CleanLoc, CleanAppPath) <> 0 then begin Result := 38; exit; end;
  end;
  if (Loc <> Trim(Loc)) or (AppPath <> Trim(AppPath)) or
     (not TryExtractUninstallStem(CleanLoc, Uninst, Stem)) then begin Result := 38; exit; end;
  OutStem := Stem;
  Result := Check('inspect-prev ' + QuoteArg(CleanLoc) + ' ' + Stem);
end;

function VerifyStateUnchanged(const Stage: String): Boolean;
var
  CurExists: Boolean;
  CurName, CurVer, CurLoc, CurAppPath, CurUninst, CurStem: String;
  CurState: Integer;
begin
  ReadCurrentRegistration(CurExists, CurName, CurVer, CurLoc, CurAppPath, CurUninst);
  if (CurExists <> OldRegExists) or
     (CurName <> OldDisplayName) or
     (CurVer <> OldDisplayVersion) or
     (CompareText(RemoveBackslashUnlessRoot(CurLoc), RemoveBackslashUnlessRoot(OldInstallLocation)) <> 0) or
     (CompareText(RemoveBackslashUnlessRoot(CurAppPath), RemoveBackslashUnlessRoot(OldAppPath)) <> 0) or
     (CurUninst <> OldUninstallString) then begin
    Log(Format('stage=%s reason=RegStateChanged prevState=%d curExists=%d', [Stage, OldPrevState, Ord(CurExists)]));
    RecoveryConfirmed := False;
    Result := False;
    exit;
  end;
  if OldRegExists then begin
    CurState := InspectRegistrationState(CurExists, CurName, CurLoc, CurAppPath, CurUninst, CurStem);
    if (CurState <> OldPrevState) or (CompareText(CurStem, OldUninstallStem) <> 0) then begin
      Log(Format('stage=%s reason=DirStateChanged prev=%s(%d) cur=%s(%d)', [
        Stage, PrevReasonName(OldPrevState), OldPrevState, PrevReasonName(CurState), CurState]));
      RecoveryConfirmed := False;
      Result := False;
      exit;
    end;
  end;
  Result := True;
end;

procedure Probe;
begin
  Desktop := Check('desktop');
  Runtime := Check('app');
  Log(Format('x64 Desktop=%d, WindowsAppRuntime=%d', [Desktop, Runtime]));
end;

function AllowedVersion: Boolean;
var
  CurExists: Boolean;
  CurName, CurVer, CurLoc, CurAppPath, CurUninst: String;
begin
  ReadCurrentRegistration(CurExists, CurName, CurVer, CurLoc, CurAppPath, CurUninst);
  Result := AllowedVersionFrom(CurExists, CurVer);
end;

function ValidateDestination(const Stage: String; var ErrorText: String): Boolean;
var
  Path, Previous: String;
  Code: Integer;
begin
  Result := False;
  ErrorText := '';
  if not VerifyStateUnchanged(Stage) then begin
    ErrorText := CustomMessage('StateChanged');
    exit;
  end;
  Path := RemoveBackslashUnlessRoot(WizardDirValue);
  if (Pos('"', Path) <> 0) or (Length(Path) < 4) then begin
    Log(Format('stage=%s reason=DestInvalidPath code=41', [Stage]));
    ErrorText := CustomMessage('DestInvalidPath');
    exit;
  end;
  if OldRegExists and (not RecoveryMode) then begin
    Previous := RemoveBackslashUnlessRoot(OldInstallLocation);
    if CompareText(Previous, Path) <> 0 then begin
      Log(Format('stage=%s reason=UpgradePathMismatch', [Stage]));
      ErrorText := CustomMessage('UpgradePathMismatch');
      exit;
    end;
    Code := Check('upgrade ' + QuoteArg(Path) + ' ' + OldUninstallStem);
    if Code <> 0 then begin
      Log(Format('stage=%s reason=UpgradeDestRejected code=%d', [Stage, Code]));
      ErrorText := DestReasonMessage(Code);
      exit;
    end;
    Result := True;
  end else begin
    if RecoveryMode and (not RecoveryConfirmed) then begin
      Log(Format('stage=%s reason=RecoveryNotConfirmed', [Stage]));
      ErrorText := CustomMessage('StateChanged');
      exit;
    end;
    Code := Check('fresh ' + QuoteArg(Path));
    if Code <> 0 then begin
      Log(Format('stage=%s reason=FreshDestRejected code=%d', [Stage, Code]));
      ErrorText := DestReasonMessage(Code);
      exit;
    end;
    Result := True;
  end;
end;

function InitializeSetup: Boolean;
var
  PromptText: String;
  DetailText: String;
begin
  Result := False;
  CustomExitCode := 0;
  RecoveryMode := False;
  RecoveryConfirmed := False;
  ReadCurrentRegistration(OldRegExists, OldDisplayName, OldDisplayVersion, OldInstallLocation, OldAppPath, OldUninstallString);
  if OldRegExists and (not AllowedVersionFrom(OldRegExists, OldDisplayVersion)) then begin
    Log('stage=InitializeSetup reason=Downgrade');
    CustomExitCode := 21;
    SuppressibleMsgBox(CustomMessage('Downgrade'), mbError, MB_OK, IDOK);
    exit;
  end;
  ExtractTemporaryFile('RuntimeCheck.exe');
  OldPrevState := InspectRegistrationState(OldRegExists, OldDisplayName, OldInstallLocation, OldAppPath, OldUninstallString, OldUninstallStem);
  Log(Format('stage=InitializeSetup prevState=%s(%d) regExists=%d', [
    PrevReasonName(OldPrevState), OldPrevState, Ord(OldRegExists)]));
  if (not OldRegExists) or (OldPrevState = 30) then begin
    Result := True;
    exit;
  end;
  if (OldPrevState = 31) or (OldPrevState = 32) then begin
    if WizardSilent then begin
      Log(Format('stage=InitializeSetup reason=SilentOrphan code=%d', [OldPrevState]));
      CustomExitCode := 20;
      exit;
    end;
    if OldPrevState = 31 then PromptText := CustomMessage('ConfirmMissing')
    else PromptText := CustomMessage('ConfirmEmpty');
    if Length(Trim(OldInstallLocation)) > 0 then
      PromptText := PromptText + #13#10#13#10 + OldInstallLocation;
    if TaskDialogMsgBox(SetupMessage(msgSetupAppTitle), PromptText, mbConfirmation, MB_OKCANCEL, [
                        CustomMessage('BtnReinstall'), CustomMessage('BtnCancel')], IDCANCEL) = IDOK then begin
      RecoveryMode := True;
      RecoveryConfirmed := True;
      Log(Format('stage=InitializeSetup reason=RecoveryConfirmed code=%d', [OldPrevState]));
      Result := True;
    end else begin
      Log(Format('stage=InitializeSetup reason=RecoveryCancelled code=%d', [OldPrevState]));
      CustomExitCode := 23;
    end;
    exit;
  end;
  Log(Format('stage=InitializeSetup reason=PrevBlocked:%s code=%d', [
    PrevReasonName(OldPrevState), OldPrevState]));
  CustomExitCode := 22;
  DetailText := PrevReasonMessage(OldPrevState);
  if Length(Trim(OldInstallLocation)) > 0 then
    DetailText := DetailText + #13#10#13#10 + OldInstallLocation;
  SuppressibleMsgBox(DetailText, mbError, MB_OK, IDOK);
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := CustomExitCode;
end;

procedure InitializeWizard;
begin
  ExtractTemporaryFile('Microsoft.WindowsAppRuntime.Bootstrap.dll');
  ExtractTemporaryFile('{#Product}.runtimeconfig.json');
  Downloads := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
  Downloads.ShowBaseNameInsteadOfUrl := True;
  DirNoteLabel := TNewStaticText.Create(WizardForm);
  DirNoteLabel.Parent := WizardForm.SelectDirPage;
  DirNoteLabel.Left := WizardForm.DiskSpaceLabel.Left;
  DirNoteLabel.Top := WizardForm.DirEdit.Top + WizardForm.DirEdit.Height + ScaleY(12);
  DirNoteLabel.Width := WizardForm.SelectDirPage.ClientWidth - DirNoteLabel.Left - ScaleX(8);
  DirNoteLabel.AutoSize := True;
  DirNoteLabel.WordWrap := True;
  DirNoteLabel.Visible := False;
  if RecoveryMode then begin
    DirNoteLabel.Caption := CustomMessage('RecoveryNote');
    DirNoteLabel.Visible := True;
  end else if OldPrevState = 30 then begin
    DirNoteLabel.Caption := CustomMessage('UpgradeNote');
    DirNoteLabel.Visible := True;
  end;
  Probe;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ErrMsg: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then begin
    Result := ValidateDestination('SelectDir', ErrMsg);
    if not Result then SuppressibleMsgBox(ErrMsg, mbError, MB_OK, IDOK);
  end;
end;

function Detail(Status: Integer; const Title: String): String;
begin
  Result := '';
  if Status = 10 then Result := #13#10 + CustomMessage('Missing') + ' · ' + Title
  else if Status = 11 then Result := #13#10 + CustomMessage('Incompatible') + ' · ' + Title
  else if Status <> 0 then Result := #13#10 + Title + ' (' + IntToStr(Status) + ')';
end;

function Known(Status: Integer): Boolean;
begin
  Result := (Status = 0) or (Status = 10) or (Status = 11);
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo + NewLine + MemoTasksInfo + NewLine +
    Detail(Desktop, DesktopLabel) + Detail(Runtime, RuntimeLabel);
end;

function InstallDependency(const FileName, Url, Hash, Kind: String): String;
var
  Code: Integer;
begin
  Result := CustomMessage('Failed');
  Downloads.Clear;
  Downloads.Add(Url, FileName, Hash);
  Downloads.Show;
  try
    try
      Downloads.Download;
    except
      exit;
    end;
  finally
    Downloads.Hide;
  end;
  Code := Check('install-' + Kind);
  Log('Microsoft prerequisite ' + Kind + ' exit=' + IntToStr(Code));
  if (Code = 3010) or (Code = 1641) then begin
    RebootPending := True;
    Result := CustomMessage('Reboot');
  end else if Code <> 0 then begin
    TimedOut := Code = 22;
    Result := Result + ' (' + IntToStr(Code) + ')';
  end else if Check(Kind) = 0 then
    Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Details, DestErr: String;
begin
  Result := CustomMessage('Reboot');
  if RebootPending then exit;
  Result := CustomMessage('Failed');
  if TimedOut then exit;
  Result := CustomMessage('Downgrade');
  if not AllowedVersion then exit;
  if not ValidateDestination('PrepareToInstall-Pre', DestErr) then begin
    Result := DestErr;
    exit;
  end;
  Result := CustomMessage('ExitTool');
  if CheckForMutexes('PetitPlanetFpsUnlocker_SingleInstance_Mutex') then exit;
  Probe;
  if (Desktop <> 0) or (Runtime <> 0) then begin
    Details := Detail(Desktop, DesktopLabel) + Detail(Runtime, RuntimeLabel);
    Result := CustomMessage('Unknown') + Details;
    if not Known(Desktop) or not Known(Runtime) or WizardSilent then exit;
    Result := CustomMessage('Failed') + Details;
    if MsgBox(CustomMessage('Confirm') + Details, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then exit;
    try
      if Desktop <> 0 then begin
        Result := InstallDependency(DesktopName, DesktopUrl, DesktopHash, 'desktop');
        if Result <> '' then exit;
      end;
      if Runtime <> 0 then begin
        Result := InstallDependency(RuntimeName, RuntimeUrl, RuntimeHash, 'app');
        if Result <> '' then exit;
      end;
    finally
      DeleteFile(ExpandConstant('{tmp}\') + DesktopName);
      DeleteFile(ExpandConstant('{tmp}\') + RuntimeName);
    end;
    Probe;
    Result := CustomMessage('Unknown');
    if (Desktop <> 0) or (Runtime <> 0) then exit;
  end;
  if not ValidateDestination('PrepareToInstall-Post', DestErr) then begin
    Result := DestErr;
    exit;
  end;
  Result := CustomMessage('ExitTool');
  if CheckForMutexes('PetitPlanetFpsUnlocker_SingleInstance_Mutex') then exit;
  Result := '';
end;

function GetFileAttributesW(lpFileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function SetFileAttributesW(lpFileName: String; dwFileAttributes: Cardinal): Boolean;
  external 'SetFileAttributesW@kernel32.dll stdcall';
function MultiByteToWideChar(CodePage: Cardinal; dwFlags: Cardinal; lpMultiByteStr: AnsiString;
  cbMultiByte: Integer; lpWideCharStr: String; cchWideChar: Integer): Integer;
  external 'MultiByteToWideChar@kernel32.dll stdcall';
function MoveFileExW(lpExistingFileName, lpNewFileName: String; dwFlags: Cardinal): Boolean;
  external 'MoveFileExW@kernel32.dll stdcall';

function LoadManifestUtf8(const FilePath: String; List: TStringList): Boolean;
var
  Raw: AnsiString;
  ByteLen, WideLen: Integer;
  Decoded: String;
begin
  Result := False;
  List.Clear;
  if not FileExists(FilePath) then exit;
  if not LoadStringFromFile(FilePath, Raw) then exit;
  ByteLen := Length(Raw);
  if ByteLen = 0 then begin
    Result := True;
    exit;
  end;
  // Route UTF-16 BOM directly to native Unicode TStringList loader.
  if (ByteLen >= 2) and (((Ord(Raw[1]) = $FF) and (Ord(Raw[2]) = $FE)) or ((Ord(Raw[1]) = $FE) and (Ord(Raw[2]) = $FF))) then begin
    List.LoadFromFile(FilePath);
    if (List.Count > 0) and (Length(List[0]) > 0) and (Ord(List[0][1]) = $FEFF) then
      List[0] := Copy(List[0], 2, Length(List[0]) - 1);
    Result := True;
    exit;
  end;
  while (ByteLen >= 3) and (Ord(Raw[1]) = $EF) and (Ord(Raw[2]) = $BB) and (Ord(Raw[3]) = $BF) do begin
    Raw := Copy(Raw, 4, ByteLen - 3);
    ByteLen := Length(Raw);
  end;
  if ByteLen = 0 then begin
    Result := True;
    exit;
  end;
  WideLen := MultiByteToWideChar(65001, 8, Raw, ByteLen, '', 0);
  if WideLen > 0 then begin
    SetLength(Decoded, WideLen);
    if MultiByteToWideChar(65001, 8, Raw, ByteLen, Decoded, WideLen) = WideLen then begin
      while (Length(Decoded) > 0) and (Ord(Decoded[1]) = $FEFF) do
        Delete(Decoded, 1, 1);
      List.Text := Decoded;
      Result := True;
      exit;
    end;
  end;
  List.LoadFromFile(FilePath);
  while (List.Count > 0) and (Length(List[0]) > 0) and (Ord(List[0][1]) = $FEFF) do
    List[0] := Copy(List[0], 2, Length(List[0]) - 1);
  Result := True;
end;

function HasControlChars(const S: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to Length(S) do
    if Ord(S[I]) < 32 then begin
      Result := True;
      exit;
    end;
end;

function HasReparseAncestor(const AppRoot, Target: String): Boolean;
var
  Dir: String;
  Attrs: Cardinal;
begin
  Result := False;
  Dir := ExtractFileDir(Target);
  while (Length(Dir) >= Length(AppRoot)) do begin
    Attrs := GetFileAttributesW(Dir);
    if (Attrs = $FFFFFFFF) or ((Attrs and $400) <> 0) then begin
      Result := True;
      exit;
    end;
    if CompareText(Dir, AppRoot) = 0 then break;
    Dir := ExtractFileDir(Dir);
  end;
end;

function IsHex64(const S: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := Length(S) = 64;
  if not Result then exit;
  for I := 1 to 64 do begin
    C := S[I];
    if not (((C >= '0') and (C <= '9')) or ((C >= 'a') and (C <= 'f')) or ((C >= 'A') and (C <= 'F'))) then begin
      Result := False;
      exit;
    end;
  end;
end;

function ParseManifestEntry(const RawLine: String; var ExpectedHash, RelPath: String): Boolean;
var
  Line: String;
begin
  Result := False;
  ExpectedHash := '';
  RelPath := '';
  Line := Trim(RawLine);
  while (Length(Line) > 0) and (Ord(Line[1]) = $FEFF) do
    Delete(Line, 1, 1);
  Line := Trim(Line);
  if (Length(Line) = 0) or (Line[1] = '#') then exit;
  if (Length(Line) > 66) and (Line[65] = ' ') and (Line[66] = ' ') and IsHex64(Copy(Line, 1, 64)) then begin
    ExpectedHash := Lowercase(Copy(Line, 1, 64));
    RelPath := Trim(Copy(Line, 67, Length(Line) - 66));
  end else begin
    RelPath := Line;
  end;
  StringChangeEx(RelPath, '/', '\', True);
  Result := Length(RelPath) > 0;
end;

function SafeGetSHA256OfFile(const FilePath: String): String;
begin
  Result := '';
  try
    Result := Lowercase(GetSHA256OfFile(FilePath));
  except
    Result := '';
  end;
end;

procedure AppendString(var Arr: TArrayOfString; const Value: String);
var
  N: Integer;
begin
  N := GetArrayLength(Arr);
  SetArrayLength(Arr, N + 1);
  Arr[N] := Value;
end;

function ContainsArrayCI(const Arr: TArrayOfString; const Value: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to GetArrayLength(Arr) - 1 do begin
    if CompareText(Arr[I], Value) = 0 then begin
      Result := True;
      exit;
    end;
  end;
end;

function ParseRetainedEntry(const RawLine: String; var Kind, RelPath: String): Boolean;
var
  Line: String;
  SepPos: Integer;
begin
  Result := False;
  Kind := '';
  RelPath := '';
  Line := Trim(RawLine);
  if Pos('# retained-', Lowercase(Line)) <> 1 then exit;
  SepPos := Pos('  ', Line);
  if SepPos <= 1 then exit;
  Kind := Lowercase(Trim(Copy(Line, 1, SepPos - 1)));
  RelPath := Trim(Copy(Line, SepPos + 2, Length(Line) - SepPos - 1));
  StringChangeEx(RelPath, '/', '\', True);
  Result := Length(RelPath) > 0;
end;

function IsProtectedUserOrInstallerName(const RelPath: String): Boolean;
var
  Lower, Base: String;
begin
  Lower := Lowercase(RelPath);
  Base := Lowercase(ExtractFileName(RelPath));
  Result :=
    (Length(RelPath) = 0) or
    HasControlChars(RelPath) or
    (Pos(':', RelPath) > 0) or
    (Pos('..', RelPath) > 0) or
    (Pos('\\', RelPath) > 0) or
    (RelPath[1] = '\') or
    (RelPath[1] = '/') or
    (RelPath[Length(RelPath)] = '\') or
    (RelPath[Length(RelPath)] = '/') or
    (Pos('unins', Base) = 1) or
    (Base = '.install-manifest.txt') or
    (Base = 'config.ini') or
    (Base = 'hud.ini') or
    (Base = 'display-recovery.dat') or
    (Base = 'diagnostics.log') or
    (Base = 'diagnostics.log.1') or
    (Base = 'winui.bounds') or
    (ExtractFileExt(Lower) = '.bak') or
    (ExtractFileExt(Lower) = '.draft') or
    (ExtractFileExt(Lower) = '.log');
end;

function ContainsManifestPathCI(List: TStringList; const Value: String): Boolean;
var
  I: Integer;
  Hash, Entry: String;
begin
  Result := False;
  for I := 0 to List.Count - 1 do begin
    if not ParseManifestEntry(List[I], Hash, Entry) then continue;
    if CompareText(Entry, Value) = 0 then begin
      Result := True;
      exit;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ManifestPath, NewManifestPath, TempManifestPath, Rel, ExpectedHash, ActualHash, Target, ParentDir, AppRoot, NoticeSummary, AttrRestoreSummary, ManifestFailDetail, RetainedKind, RetainedKey, LineText: String;
  OldList, NewList: TStringList;
  MergedLines, SeenOldRel, SeenRetainedKeys: TArrayOfString;
  Attrs, ManifestAttrs, VerifyAttrs: Cardinal;
  WasReadOnly, ReadOnlyCleared, AttrRestoreOk, ManifestWasReadOnly, ManifestCleared, ManifestIsSafe, ManifestUpdateFailed, OldLoaded: Boolean;
  I, RetainedCount, PendingCount, AttrRestoreFailCount: Integer;
begin
  if CurStep <> ssPostInstall then exit;
  ExtractTemporaryFile('install-manifest.new');
  NewManifestPath := ExpandConstant('{tmp}\install-manifest.new');
  AppRoot := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  ManifestPath := AppRoot + '\.install-manifest.txt';
  TempManifestPath := ManifestPath + '.tmp';
  NewList := TStringList.Create;
  OldList := TStringList.Create;
  RetainedCount := 0;
  PendingCount := 0;
  AttrRestoreFailCount := 0;
  NoticeSummary := '';
  AttrRestoreSummary := '';
  ManifestFailDetail := '';
  ManifestUpdateFailed := False;
  SetArrayLength(MergedLines, 0);
  SetArrayLength(SeenOldRel, 0);
  SetArrayLength(SeenRetainedKeys, 0);
  try
    if not LoadManifestUtf8(NewManifestPath, NewList) then begin
      Log('Failed to load new managed file manifest.');
      SuppressibleMsgBox(CustomMessage('ManifestUpdateFailed') + #13#10 + 'install-manifest.new', mbInformation, MB_OK, IDOK);
      exit;
    end;
    for I := 0 to NewList.Count - 1 do begin
      LineText := Trim(NewList[I]);
      if (Length(LineText) > 0) and (not ContainsArrayCI(MergedLines, LineText)) then
        AppendString(MergedLines, LineText);
    end;
    if (not RecoveryMode) and FileExists(ManifestPath) then begin
      OldLoaded := LoadManifestUtf8(ManifestPath, OldList);
      if not OldLoaded then begin
        Log('Failed to load previous managed file manifest; retaining existing obsolete files and manifest.');
        SuppressibleMsgBox(CustomMessage('ObsoleteRetained') + #13#10 + '.install-manifest.txt', mbInformation, MB_OK, IDOK);
        exit;
      end;
      for I := 0 to OldList.Count - 1 do begin
        if not ParseManifestEntry(OldList[I], ExpectedHash, Rel) then begin
          if ParseRetainedEntry(OldList[I], RetainedKind, Rel) then begin
            if (not IsProtectedUserOrInstallerName(Rel)) and (not ContainsManifestPathCI(NewList, Rel)) then begin
              Target := AppRoot + '\' + Rel;
              if FileExists(Target) or ((RetainedKind = '# retained-reparse') and (GetFileAttributesW(Target) <> $FFFFFFFF)) then begin
                RetainedKey := RetainedKind + '  ' + Rel;
                if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                  AppendString(SeenRetainedKeys, RetainedKey);
                  AppendString(MergedLines, RetainedKey);
                end;
              end;
            end;
          end;
          continue;
        end;
        if IsProtectedUserOrInstallerName(Rel) then continue;
        if ContainsArrayCI(SeenOldRel, Rel) then continue;
        AppendString(SeenOldRel, Rel);
        if not ContainsManifestPathCI(NewList, Rel) then begin
          Target := AppRoot + '\' + Rel;
          if FileExists(Target) then begin
            if HasReparseAncestor(AppRoot, Target) then begin
              Log('Skipped obsolete path under reparse/unreadable ancestor: ' + Rel);
              RetainedKey := '# retained-reparse  ' + Rel;
              if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                AppendString(SeenRetainedKeys, RetainedKey);
                AppendString(MergedLines, RetainedKey);
              end;
              RetainedCount := RetainedCount + 1;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
              continue;
            end;
            Attrs := GetFileAttributesW(Target);
            if (Attrs = $FFFFFFFF) or ((Attrs and $400) <> 0) then begin
              Log('Skipped reparse/unreadable obsolete path: ' + Rel);
              if Attrs = $FFFFFFFF then begin
                if ExpectedHash <> '' then begin
                  AppendString(MergedLines, ExpectedHash + '  ' + Rel);
                  PendingCount := PendingCount + 1;
                end else begin
                  RetainedKey := '# retained-unreadable  ' + Rel;
                  if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                    AppendString(SeenRetainedKeys, RetainedKey);
                    AppendString(MergedLines, RetainedKey);
                  end;
                  RetainedCount := RetainedCount + 1;
                end;
              end else begin
                RetainedKey := '# retained-reparse  ' + Rel;
                if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                  AppendString(SeenRetainedKeys, RetainedKey);
                  AppendString(MergedLines, RetainedKey);
                end;
                RetainedCount := RetainedCount + 1;
              end;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
              continue;
            end;
            if ExpectedHash = '' then begin
              Log('Retained obsolete file (missing digest in previous manifest): ' + Rel);
              RetainedKey := '# retained-no-hash  ' + Rel;
              if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                AppendString(SeenRetainedKeys, RetainedKey);
                AppendString(MergedLines, RetainedKey);
              end;
              RetainedCount := RetainedCount + 1;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
              continue;
            end;
            ActualHash := SafeGetSHA256OfFile(Target);
            if ActualHash = '' then begin
              Log('Retained obsolete file (unreadable for hash check, kept for retry): ' + Rel);
              AppendString(MergedLines, ExpectedHash + '  ' + Rel);
              PendingCount := PendingCount + 1;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
              continue;
            end;
            if CompareText(ActualHash, ExpectedHash) <> 0 then begin
              Log('Retained obsolete file (content modified by user or another program): ' + Rel);
              RetainedKey := '# retained-modified  ' + Rel;
              if not ContainsArrayCI(SeenRetainedKeys, RetainedKey) then begin
                AppendString(SeenRetainedKeys, RetainedKey);
                AppendString(MergedLines, RetainedKey);
              end;
              RetainedCount := RetainedCount + 1;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
              continue;
            end;
            WasReadOnly := (Attrs and $1) <> 0;
            ReadOnlyCleared := False;
            if WasReadOnly then begin
              if SetFileAttributesW(Target, Attrs and (not $1)) then
                ReadOnlyCleared := True
              else
                Log('WARNING: failed to clear read-only attribute before retiring: ' + Rel);
            end;
            if DeleteFile(Target) then begin
              Log('Retired obsolete managed file: ' + Rel);
              ParentDir := ExtractFileDir(Target);
              while (Length(ParentDir) > Length(AppRoot)) and (CompareText(ParentDir, AppRoot) <> 0) do begin
                Attrs := GetFileAttributesW(ParentDir);
                if (Attrs = $FFFFFFFF) or ((Attrs and $400) <> 0) then break;
                if not RemoveDir(ParentDir) then break;
                ParentDir := ExtractFileDir(ParentDir);
              end;
            end else begin
              AttrRestoreOk := True;
              if ReadOnlyCleared then begin
                AttrRestoreOk := SetFileAttributesW(Target, Attrs);
                VerifyAttrs := GetFileAttributesW(Target);
                if (not AttrRestoreOk) or (VerifyAttrs = $FFFFFFFF) or ((VerifyAttrs and $1) = 0) then begin
                  AttrRestoreOk := False;
                  AttrRestoreFailCount := AttrRestoreFailCount + 1;
                  if AttrRestoreFailCount <= 10 then AttrRestoreSummary := AttrRestoreSummary + #13#10 + Rel;
                  Log('WARNING: failed to retire obsolete managed file and could not verify read-only attribute restore: ' + Rel);
                end else
                  Log('Failed to retire obsolete managed file (read-only attribute restored and verified, kept for retry): ' + Rel);
              end else if WasReadOnly then begin
                Log('Failed to retire obsolete managed file (read-only attribute remained unchanged, kept for retry): ' + Rel);
              end else
                Log('Failed to retire obsolete managed file (kept for retry): ' + Rel);
              AppendString(MergedLines, ExpectedHash + '  ' + Rel);
              PendingCount := PendingCount + 1;
              if (RetainedCount + PendingCount) <= 10 then NoticeSummary := NoticeSummary + #13#10 + Rel;
            end;
          end else if not HasReparseAncestor(AppRoot, Target) then begin
            ParentDir := ExtractFileDir(Target);
            while (Length(ParentDir) > Length(AppRoot)) and (CompareText(ParentDir, AppRoot) <> 0) do begin
              Attrs := GetFileAttributesW(ParentDir);
              if (Attrs = $FFFFFFFF) or ((Attrs and $400) <> 0) then break;
              if not RemoveDir(ParentDir) then break;
              ParentDir := ExtractFileDir(ParentDir);
            end;
          end else begin
            Log('Skipped empty-parent cleanup under reparse/unreadable ancestor: ' + Rel);
          end;
        end;
      end;
    end;
    ManifestIsSafe := True;
    ManifestWasReadOnly := False;
    ManifestCleared := False;
    ManifestAttrs := $FFFFFFFF;
    if FileExists(ManifestPath) then begin
      ManifestAttrs := GetFileAttributesW(ManifestPath);
      if (ManifestAttrs = $FFFFFFFF) or ((ManifestAttrs and $400) <> 0) then begin
        ManifestIsSafe := False;
        ManifestUpdateFailed := True;
        ManifestFailDetail := '.install-manifest.txt (reparse/unreadable)';
        Log('Skipped updating managed file manifest (reparse/unreadable).');
      end else if (ManifestAttrs and $1) <> 0 then begin
        ManifestWasReadOnly := True;
        if SetFileAttributesW(ManifestPath, ManifestAttrs and (not $1)) then
          ManifestCleared := True
        else
          Log('WARNING: failed to clear read-only attribute on managed file manifest.');
      end;
    end;
    if ManifestIsSafe then begin
      if not SaveStringsToUTF8File(TempManifestPath, MergedLines, False) then begin
        ManifestUpdateFailed := True;
        ManifestFailDetail := '.install-manifest.txt (stage write failed)';
        Log('Failed to stage updated managed file manifest.');
        if ManifestCleared then begin
          AttrRestoreOk := SetFileAttributesW(ManifestPath, ManifestAttrs);
          VerifyAttrs := GetFileAttributesW(ManifestPath);
          if (not AttrRestoreOk) or (VerifyAttrs = $FFFFFFFF) or ((VerifyAttrs and $1) = 0) then begin
            AttrRestoreFailCount := AttrRestoreFailCount + 1;
            if AttrRestoreFailCount <= 10 then AttrRestoreSummary := AttrRestoreSummary + #13#10 + '.install-manifest.txt';
            Log('WARNING: failed to verify read-only attribute restore on managed file manifest.');
          end else
            Log('Restored and verified read-only attribute on managed file manifest.');
        end;
      end else if not MoveFileExW(TempManifestPath, ManifestPath, 1) then begin
        ManifestUpdateFailed := True;
        ManifestFailDetail := '.install-manifest.txt (atomic replace failed)';
        Log('Failed to atomically replace managed file manifest.');
        DeleteFile(TempManifestPath);
        if ManifestCleared then begin
          AttrRestoreOk := SetFileAttributesW(ManifestPath, ManifestAttrs);
          VerifyAttrs := GetFileAttributesW(ManifestPath);
          if (not AttrRestoreOk) or (VerifyAttrs = $FFFFFFFF) or ((VerifyAttrs and $1) = 0) then begin
            AttrRestoreFailCount := AttrRestoreFailCount + 1;
            if AttrRestoreFailCount <= 10 then AttrRestoreSummary := AttrRestoreSummary + #13#10 + '.install-manifest.txt';
            Log('WARNING: failed to verify read-only attribute restore on managed file manifest.');
          end else
            Log('Restored and verified read-only attribute on managed file manifest.');
        end;
      end;
    end;
    if (RetainedCount > 0) or (PendingCount > 0) then begin
      Log(Format('Obsolete file summary: retained=%d, pendingRetry=%d, attrRestoreFailed=%d', [RetainedCount, PendingCount, AttrRestoreFailCount]));
      if (RetainedCount + PendingCount) > 10 then
        NoticeSummary := NoticeSummary + #13#10 + '...';
      SuppressibleMsgBox(CustomMessage('ObsoleteRetained') + NoticeSummary, mbInformation, MB_OK, IDOK);
    end;
    if AttrRestoreFailCount > 0 then begin
      if AttrRestoreFailCount > 10 then
        AttrRestoreSummary := AttrRestoreSummary + #13#10 + '...';
      SuppressibleMsgBox(CustomMessage('AttrRestoreFailed') + AttrRestoreSummary, mbInformation, MB_OK, IDOK);
    end;
    if ManifestUpdateFailed then begin
      SuppressibleMsgBox(CustomMessage('ManifestUpdateFailed') + #13#10 + ManifestFailDetail, mbInformation, MB_OK, IDOK);
    end;
  finally
    OldList.Free;
    NewList.Free;
  end;
end;
