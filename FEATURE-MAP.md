# FEATURE-MAP — MWC (MurtiWifiConnecter)

最終実測日: 2026-12-14。対象コミット: `origin/master` から分岐した `docs/feature-map-20261212` 上の現行ソース。
この地図は「実際にソース上で確認できた入口・識別子・定数」だけを記録する。実機の Windows/WLAN ハードウェア上では実行していないため、GUI の実表示・実接続時間は未検証である。

## 製品の形

- 主対象は Windows 上の複数無線アダプター管理。WPF GUI (`src/MWC.App`) と CLI (`src/MWC.Cli`, コマンド名 `mwc`) がある。
- 接続処理の中心は `MWC.Core.Services.ConnectionExecutor`。GUI・CLI・自動再接続・フェイルオーバー・マルチ接続の各入口はここへ集約される。
- WLAN プロファイル XML の生成は `MWC.Core.Profile.ProfileXmlBuilder`、Wi-Fi QR 用 URI は `MWC.Core.Profile.WifiUri`。
- プラットフォーム実装は `MWC.Platform.Windows.WindowsWifiService` が GUI/CLI の DI に直接登録されている。`MWC.Platform.Linux` / `MWC.Platform.MacOS` のソースはあるが、現行 CLI/GUI の本線 DI には配線されていない。

---

## 1. 機能一覧

### 1.1 GUI (MWC.App / WPF)

| 機能 | UI での到達方法 | 識別子 | 備考・上限 |
|---|---|---|---|
| 起動時のアダプター列挙と初回スキャン | アプリ起動 | `MainWindow.OnLoaded` → `MainViewModel.LoadAsync` | 全アダプターを `Task.WhenAll` で並列スキャン。実機依存。 |
| 初回起動ウィザード | 初回起動時に自動表示 | `FirstRunWizard`, `AppSettings.HasCompletedFirstRun` | 3 ページ。最終ページの「開始」で `ScanOnStartup=true`, `AutoScanIntervalSeconds=15`, `DisplayMode.Simple`, `Theme.Dark` を保存。 |
| アダプター切替 | アダプタータブ / Ctrl+Tab / Ctrl+Shift+Tab | `MainWindow.CycleAdapter` | タブ数は実アダプター数依存。`MainViewModel.SelectAdapterByIndex` は存在するが、現行のキー割当ては見つからない。 |
| 手動再スキャン | 更新ボタン / Ctrl+R | `MainViewModel.RefreshAsync`, `MainViewModel.RefreshAllAsync` | 全アダプター並列。 |
| 自動スキャン | 設定で有効化/間隔指定 | `MainViewModel.ApplySettings`, `AutoScanIntervalSeconds` | 既定 15 秒。0 秒で停止。設定読込時は 0〜300 秒へクランプ。 |
| SSID 検索 | 検索欄 / Ctrl+F | `NetworkFilterViewModel` | 選択アダプターのスキャン結果を対象。 |
| ネットワーク選択 | 一覧クリック / ↑↓ | `AdapterViewModel.Selected`, `NetworkItemViewModel` | Enter で接続開始。 |
| 接続 | 「接続」ボタン / Enter / 右クリック「接続」 | `MainWindowCommands.ConnectAsync`, `ConnectDialog`, `AdapterConnectExtension.ConnectWithAppleFlowAsync` | 進捗ダイアログを伴う。GUI 接続タイムアウトは executor 呼出側で 25 秒。 |
| 切断 | 切断ボタン / Ctrl+D / トレイ / コンテキストメニュー | `MainWindowCommands.DisconnectAsync`, `ConnectionExecutor.DisconnectAsync` | ユーザー起因切断として記録され、自動再接続・フェイルオーバー抑制に使われる。 |
| 接続進捗表示 | 接続開始時に自動表示 | `ConnectionProgressDialog`, `AdapterConnectExtension.RunConnectionAsync` | 4 ステップ表示。一部の後半ステップは視覚フィードバック用の固定待機 (400ms/300ms) を含む。 |
| 接続失敗時の自動再試行 | 接続失敗後に自動 | `AdapterConnectExtension.ConnectWithAppleFlowAsync`, `RetryPolicy` | 自動再試行は最大 2 回 (`MaxAttempts=3` の残り)。ユーザー承認ラウンドは最大 3 回。ジッター付き指数バックオフ。 |
| トラブルシューティング | 接続失敗後に自動表示 | `TroubleshootingDialog`, `TroubleshootingHelper` | 失敗種別ごとの説明と再試行導線。 |
| キャプティブポータル検出と案内 | 接続後に captive 判定されたとき自動表示 | `CaptivePortalDialog`, `HttpConnectivityChecker` | Windows NCSI 相当の `http://www.msftconnecttest.com/connecttest.txt` プローブ。 |
| ネットワーク詳細パネル | ネットワーク選択時に右側表示 | `NetworkDetailViewModel.Load` | 認証/暗号/PHY/バンド/チャネル/幅/周波数/速度/信号/ベンダー/BSS 一覧など。 |
| セキュリティ勧告 | 詳細パネル / `mwc scan --advise` | `SecurityAdvisoryService` | Open/WEP/WPA 系や設定降格等を警告。詳細パネルには Evil Twin / sticky client 警告も合成。 |
| 推奨ネットワークスコア | 詳細パネル / `mwc scan --recommend` | `NetworkRecommendationEngine` | 総合点と主要因を表示。 |
| Evil Twin 検査 | 詳細パネル / `mwc scan --evil-twin` / 自動再接続 | `EvilTwinDetector` | GUI/自動再接続は信頼ベースラインを利用。CLI はステートレスで同一 SSID のセキュリティ混在のみ検査。 |
| ローミング能力表示 | 詳細パネル | `RoamingAdvisoryService` | コメント上、出荷アプリでは beacon enrichment が dormant のため多くの場合未検出扱い。値は実測ではなく標準/文献値的表示になり得る。 |
| 距離推定 | 詳細パネル | `RssiDistanceEstimator` | RSSI からの推定。確度表示あり。 |
| 干渉分析 | 詳細パネル / `mwc scan --interference` | `InterferenceAnalyzer` | チャネル干渉レベル・スコア・主要因。 |
| メッシュ検出 | 詳細パネル / `mwc scan --mesh` | `MeshNetworkDetector` | ノード数、帯域構成、FT、信頼度。 |
| 省電力能力表示 | 詳細パネル | `PowerSaveAdvisorService` | TWT IE が取れない場合は PHY 世代ベースの capability 表示へフォールバック。 |
| リンク速度推定 | 詳細パネル | `LinkRateEstimator` | 802.11ax/be/bn のみ表示。spatial streams=2 仮定。 |
| MLO 分析 | 詳細パネル | `MloAnalyzerService` | Multi-Link Operation の広告・リンク数・帯域・信頼度。 |
| 信号予測 | 詳細パネル | `SignalQualityPredictor` | RSSI 履歴が 3 件以上で表示。 |
| VPN 勧告 | 詳細パネル / `mwc vpn-advice` | `VpnAdvisoryService` | 助言のみ。VPN 状態は変更しない。 |
| EAP 認証統計表示 | 詳細パネル / `mwc eap-stats` | `EapAuthStatsService` | SSID×EAP 種別の成功率。記録がある場合のみ表示。 |
| 6GHz 規制ドメイン表示 | 詳細パネル (6GHz のみ) | `RegulatoryDomainService` | ロケールから地域を推定し合法性/PSC を表示。 |
| QR コード表示 | ネットワーク右クリック / Ctrl+Q | `QrCodeDialog`, `WifiUri.Build` | WIFI: URI を QRCoder で PNG 化。コピー・保存可。コピーは `SensitiveClipboard` 経由。 |
| QR PNG 保存 | QR ダイアログ内の保存ボタン | `QrCodeDialog.OnSave` | ファイル名初期値は `<SSID>.png`。 |
| スキャン結果エクスポート | メニュー CSV/JSON/TXT / Ctrl+E (CSV) | `MainViewModel.Export`, `ExportService.ToCsv/ToJson/ToText` | CSV は数式インジェクション対策で、先頭が `=` `+` `-` `@` タブ CR の値に `'` を前置する。 |
| 保存プロファイル管理 | メニュー「保存済みネットワーク」 | `ProfileManagerDialog`, `ProfileManagerViewModel` | 選択アダプターのプロファイル一覧・削除など。 |
| アダプター個別設定 | アダプタータブの設定メニュー | `AdapterPreferencesDialog`, `AdapterPreferencesService` | カスタム名、有効/無効、バンド、ピン留め、優先接続、フェイルオーバー。 |
| 全アダプター俯瞰 | メニュー / Ctrl+Shift+A | `AllAdaptersOverviewView`, `AllAdaptersOverviewViewModel` | 子機ごとの状態・優先接続を並列表示。 |
| 設定 | メニュー / Ctrl+, | `SettingsDialog`, `SettingsViewModel`, `SettingsService` | テーマ 7 種、言語、表示モード、スキャン間隔など。 |
| テーマ切替 | 設定 | `ThemeService`, `AppTheme` | `Dark/Light/System/Fluent/Solarized/Nord/Catppuccin`。 |
| Simple/Expert 表示モード | 設定 / Ctrl+M | `DisplayMode`, `NetworkFilterViewModel.ToggleExpertModeCommand` | `Simple` / `Expert`。 |
| ネットワークのピン留め | 右クリック / メニュー | `SettingsService.TogglePin`, `MainWindowCommands.PinNetwork` | GUI 全体の `PinnedNetworks`。アダプター固有ピンは別。 |
| ネットワーク非表示 | 右クリック | `SettingsService.HideNetwork/UnhideNetwork` | `HiddenNetworks` に保存。 |
| 診断レポート出力 | メニュー「診断レポート」 | `MainWindowCommands.ExportDiagnosticAsync`, `DiagnosticBundleService`, `HealthCheckService` | Markdown 出力。アダプター・健康診断を含む。 |
| 更新確認 | 起動後バックグラウンド | `MainWindow.CheckForUpdatesAsync`, `AppUpdateService` | 起動 3 秒後に GitHub Releases API 確認。HTTP timeout 10 秒。 |
| システムトレイ | 常駐アイコン / 右クリック | `SystemTrayService` | アダプターごとのサブメニュー。各アダプター上位 8 ネットワーク。 |
| タスクバー JumpList | タスクバーアイコン右クリック | `JumpListService` | 接続中 1 件 + 最近 5 件 + 再スキャン 1 件が現行生成上の実効最大。コメントには「最大 10 ネットワーク」とあるがコード上の生成経路は最大 7 項目。 |
| キーボードショートカット一覧 | F1 | `ShortcutHelpDialog`, `KeyboardShortcutService` | 実処理は `MainWindow.OnKeyDown` の switch。定義表と実装の一致は verify 系で静的検査される。 |
| 接続/切断/失敗通知 | 接続結果に応じ自動 | `NotificationService` | NotifyIcon balloon。表示時間 3000ms。 |
| 自動再接続 | アプリ起動時に自動開始 | `AutoReconnectService` | 切断イベント検出後、履歴とプロファイルから接続。per-adapter 設定で制御。 |
| フェイルオーバー | アプリ起動時に自動開始 | `AdapterFailoverService` | 30 秒間隔、初回遅延 15 秒。プライマリ切断をバックアップへ切替。 |
| About | メニュー | `AboutDialog` | バージョン等。 |
| 証明書選択 UI | 現行 UI からは未配線 | `CertificatePickerDialog` | ファイルは存在するが、調査時点で呼出し元が見つからない孤立 UI。機能としては未公開。 |

### 1.2 CLI (`mwc`)

入口は `src/MWC.Cli/Program.cs` の `Main`。共通終了コードは `ExitCode` 定数。

| コマンド | 入口・例 | 識別子 | 備考・上限 |
|---|---|---|---|
| アダプター一覧 | `mwc list [--json] [--status]` | `BuildList` | `--status` は各アダプターの接続 SSID/信号/PHY を出す。 |
| スキャン | `mwc scan [--adapter X] [--json]` | `BuildScan` | 既定で OUI 解決し、OWE transition の Open 側を除外 (`OweSelectionService.ApplyOwePreference`)。 |
| セキュリティ勧告付きスキャン | `mwc scan --advise` | `SecurityAdvisoryService` | Warning/Critical のみ表示。 |
| 推奨順スキャン | `mwc scan --recommend` | `NetworkRecommendationEngine.Rank` | スコア・grade・主要因。 |
| Evil Twin チェック | `mwc scan --evil-twin` | `EvilTwinDetector` | CLI は履歴を持たないため同一 SSID のセキュリティ不一致のみ。 |
| 干渉分析 | `mwc scan --interference` | `InterferenceAnalyzer` | SSID ごとのレベル/スコア/要因。 |
| メッシュ検出 | `mwc scan --mesh` | `MeshNetworkDetector` | ノード数・帯域・FT・信頼度。 |
| 接続 (PSK/Open/WEP) | `mwc connect <ssid> -p <pass> [--auth WPA2PSK] [--adapter X] [--timeout 30] [--hidden]` | `BuildConnect`, `ConnectionExecutor.ConnectAsync` | 既定 `--auth WPA2PSK`, `--timeout` 既定 30 秒。`-p` 省略時は `MWC_PASSWORD` 環境変数。 |
| 接続 (802.1X Enterprise) | `mwc connect <ssid> --auth WPA2Enterprise --eap-type PEAP_MSCHAPv2 --username USER -p PASS --server-name radius.example` | `BuildConnect`, `EapUserDataXmlBuilder` | EAP 種別は `PEAP_MSCHAPv2/EAP_TLS/EAP_TTLS`。Enterprise 専用オプションを非 Enterprise auth に付けると入力エラー。 |
| 切断 | `mwc disconnect [--adapter X]` | `BuildDisconnect` | 対象アダプターの現在接続を切断。 |
| プロファイル一覧 | `mwc profile list [--adapter X]` | `BuildProfile` | Windows WLAN profile 名。 |
| プロファイル削除 | `mwc profile delete <name> [--adapter X]` | `BuildProfile` | 成功時 `deleted`、無ければ `not found`。 |
| QR URI 生成 | `mwc qr <ssid> [-p pass] [--auth WPA2PSK] [--hidden]` | `BuildQr`, `WifiUri.Build` | 標準出力に `WIFI:` URI。 |
| QR URI 解析 | `mwc qr-parse <uri>` | `BuildQrParse`, `WifiUri.Parse` | ssid/auth/password/hidden を JSON 出力。 |
| エクスポート | `mwc export [--adapter X] [--format csv\|json\|txt] [--output base]` | `BuildExport`, `ExportService` | 既定 CSV。拡張子自動付与。 |
| 品質計測 | `mwc quality [--host 8.8.8.8] [--samples 5] [--json]` | `BuildQuality`, `NetworkQualityService.MeasureAsync` | ICMP ping ベース。既定 5 回。 |
| bufferbloat 計測 | `mwc quality --bufferbloat [--load-url URL]` | `NetworkQualityService.MeasureResponsivenessAsync`, `QosAdvisoryService` | 既定負荷 URL は Cloudflare の 100MiB ダウンロード。CLI 側全体キャンセル 25 秒。 |
| 接続履歴 | `mwc history [--limit 10] [--json] [--clear]` | `BuildHistory`, `NetworkHistoryService` | `--limit` 既定 10。`--clear` で履歴全消去。 |
| EAP 統計 | `mwc eap-stats [--json] [--clear]` | `BuildEapStats`, `EapAuthStatsService` | SSID×EAP 方式の成功/失敗。`--clear` で統計全消去。 |
| チャネル計画 | `mwc plan-channels [--band 2.4\|5\|6] [--dfs] [--ranked] [--json]` | `BuildPlanChannels`, `ChannelPlannerService` | 自分の AP を置くべきチャネル推奨。 |
| VPN 勧告 | `mwc vpn-advice [--adapter X] [--json]` | `BuildVpnAdvice`, `VpnAdvisoryService` | 助言のみ。既知信頼済み判定は過去の成功接続実績。 |
| MAC プライバシー勧告 | `mwc privacy [--mac-mode MODE] [--mac AA:BB:..] [--ssid SSID] [--json]` | `BuildPrivacy`, `PrivacyAdvisoryService`, `MacAddressModeInference` | 助言のみ。MAC 設定は変更しない。`--mac` の実測ビット判定を `--mac-mode` より優先。 |
| eduroam CAT 取込接続 | `mwc import-cat <file> --username USER -p PASS [--dry-run] [--json]` | `BuildImportCat`, `CatImportService` | CAT XML は組織側設定のみ。PEAP/TTLS では利用者資格情報必須。EAP-TLS は資格情報不要。 |
| Passpoint AP 一覧 | `mwc passpoint [--adapter X] [--json]` | `BuildPasspoint`, `Hotspot20Service` | 802.11u Interworking + Enterprise の候補。完全な Hotspot 2.0 判定ではない。 |
| Passpoint キャリアプリセット | `mwc passpoint --carriers` | `Hotspot20Service.KnownCarriers` | 内蔵キャリア一覧。 |
| Passpoint 接続 | `mwc passpoint connect --carrier NAME [--username USER] [--dry-run]` | `BuildPasspointConnect` | SIM/AKA 系は非対応として拒否。パスワードは対話プロンプト。 |
| マルチ接続 | `mwc multi connect "Wi-Fi=Home" "Wi-Fi 2=Guest" [--password PASS]` | `MultiAdapterCommand.BuildConnect` | 複数アダプターを並列接続。パスワード省略時は `PW` 環境変数。 |
| 全切断 | `mwc multi disconnect-all` | `MultiAdapterCommand.BuildDisconnectAll` | 全アダプター並列切断。 |
| マルチ状態 | `mwc multi status` | `MultiAdapterCommand.BuildStatus` | アダプター別接続 SSID/信号/PHY。 |
| アダプター設定一覧 | `mwc adapter list` | `AdapterCommand.BuildList` | バンド/有効/ピン数/ラベル。 |
| アダプター名変更 | `mwc adapter rename <adapter> <label>` | `AdapterPreferencesService.SetLabel` | 永続化。 |
| バンド固定 | `mwc adapter band <adapter> any\|2.4\|5\|6` | `AdapterPreferencesService.SetBandFilter` | `BandPreference`。 |
| SSID ピン留め | `mwc adapter pin <adapter> <ssid>` | `AdapterPreferencesService.PinSsid` | 1 アダプター最大 20 件。超過分は末尾から削られる。 |
| ピン解除 | `mwc adapter unpin <adapter> <ssid>` | `AdapterPreferencesService.UnpinSsid` | |
| アダプター有効化 | `mwc adapter enable <adapter>` | `AdapterPreferencesService.SetEnabled` | |
| アダプター無効化 | `mwc adapter disable <adapter>` | `AdapterPreferencesService.SetEnabled` | GUI/CLI 一覧から隠す設定。 |
| シェル補完 | `completions/mwc.bash`, `completions/mwc.ps1` | ファイル名どおり | 実行バイナリではなく配布スクリプト。 |

CLI 終了コード (`ExitCode`): `Success=0`, `GeneralError=1`, `InvalidInput=2`, `ProfileError=4`, `ConnectionFailed=5`。`3` は予約。

### 1.3 Core / SDK / 内部サービス

UI から直接開けないが、GUI/CLI 機能を構成する公開・準公開モジュール。

| 機能 | 入口 | 識別子 | 備考 |
|---|---|---|---|
| Windows WLAN プロファイル XML 生成 | GUI/CLI connect, SDK | `ProfileXmlBuilder.Build` | `XElement` で生成。BOM なし UTF-8。Enterprise/PSK/OWE/WEP/Open を扱う。 |
| EAP user data XML 生成 | Enterprise 接続 | `EapUserDataXmlBuilder.Build` | PEAP/EAP-TTLS 等で必要な資格情報 XML。 |
| WIFI: URI 生成/解析 | QR, CLI, SDK | `WifiUri.Build/Parse/TryParse` | 特殊文字 `\ ; , : "` をエスケープ。WPA/WPA2 の区別は URI 上失われ得る。 |
| eduroam CAT XML 解析 | `mwc import-cat`, SDK | `CatImportService.ParseEapConfig/BuildEduroamSpec` | XXE/DTD を拒否する XmlReaderSettings。 |
| EAP-TLS 証明書選択 | SDK/Core | `CertificateStoreService` | GUI の picker は未配線。 |
| OWE 優先選択 | scan/export, SDK | `OweSelectionService.ApplyOwePreference` | 同一 SSID の Open transition placeholder を隠す。 |
| Passpoint プロファイル | passpoint コマンド, SDK | `Hotspot20Service` | `KnownCarriers` とプロファイル生成。 |
| 6GHz 規制 | 詳細表示, plan, SDK | `RegulatoryDomainService` | 国コード別チャネル合法性。 |
| 診断バンドル | GUI メニュー | `DiagnosticBundleService.Build` | PII を避ける方針の Markdown。 |
| ヘルスチェック | 診断レポート | `HealthCheckService.CheckAdapters` | アダプター状態の健康診断。 |
| OUI ベンダー解決 | scan/detail/export/privacy | `OuiLookupService` | BSSID 先頭から vendor。 |
| 接続履歴 | 自動/手動接続, history | `NetworkHistoryService` | 最大 500 件、保持 90 日。 |
| 信号履歴 | GUI detail, scan 記録 | `SignalHistoryService` | SSID ごとリングバッファ 360 サンプル、SSID 上限 256。 |
| 品質計測 | GUI/CLI quality | `NetworkQualityService` | ping レイテンシ/ロス。キャッシュ TTL 5 分。 |
| 接続失敗の分類/再試行可否 | 接続フロー/AutoReconnect | `RetryPolicy.IsRetriable` | 認証失敗・権限不足・不正プロファイル・キャンセル等は非再試行。 |
| スキャンエラー分類 | scan | `ScanErrorClassifier` | permission 等のユーザー向け分類。 |
| captive portal API 状態機械 | captive 判定 | `CaptivePortalService` | RFC 8908/8910 ベースの JSON parse/判定。実 HTTP は platform 層。 |
| Beacon IE 解析/適用 | scan enrichment | `BeaconIeParser`, `BeaconEnrichmentService`, `BeaconIeApplier` | 802.11u/FT/neighbor report 等。出荷アプリでは一部 dormant とコメントあり。 |
| DFS/6GHz 補助 | detail/plan | `DfsChannelHelper`, `SixGhzChannelHelper` | チャネル分類。 |
| QoS 用途適性 | `quality --bufferbloat` | `QosAdvisoryService` | Gaming/Video/Streaming/Web の suitability。 |
| セキュリティバッジ | ConnectDialog | `SecurityBadgeService` | 認証方式→レベル/技術ラベル。 |
| トラブルシューティング文言 | GUI/CLI failure | `TroubleshootingHelper.GetAdvice` | 失敗種別×認証方式の案内。 |
| PII マスク/SSID ハッシュ | ログ | `PiiMask`, `MwcLog` | 平文 SSID をログへ出さない方針。 |
| Windows 実接続 | platform | `WindowsWifiService`, `ConnectionWaiter` | ManagedNativeWifi 経由。WlanNotification + 疎通確認の 2 段。 |
| 疎通確認 | platform | `HttpConnectivityChecker` | アダプター GUID から IPv4 を解決してソケットバインド可能。timeout 5 秒。 |
| Linux/macOS 実装 | platform experiments | `NmcliWifiService`, `CoreWlanWifiService` | 存在するが、Windows 主線 DI には使われていない。 |
| NuGet SDK パッケージ | `sdk/MWC.SDK.csproj` | `MWC.SDK` | Core ソースを直接再パッケージ。csproj 上の実 TargetFramework は `net9.0`。README 記載の net8.0/netstandard2.0 対応とは差異がある。 |

---

## 2. 核の流れ — 最初の成功まで

ここでの「最初の成功」は、MWC を入れた Windows PC で WPA2-PSK の SSID に初めて接続し、`ConnectionResult.Success=true` になること。実機ではなくコードから数えた **設計上の操作数** である。文字列入力を 1 操作、ボタン/キー/クリックを 1 操作として数える。

### 2.1 GUI、クリーンプロファイル (初回起動ウィザードあり)

| # | 操作 | 識別子 | 備考 |
|---:|---|---|---|
| 1 | MWC を起動する | `App.OnStartup`, `MainWindow` | MainWindow が表示され、初回なら `FirstRunWizard` がモーダル表示される。 |
| 2 | ウィザード 1 ページ目で「次へ」 | `FirstRunWizard.OnNext` | 3 ページ構成。 |
| 3 | ウィザード 2 ページ目で「次へ」 | `FirstRunWizard.OnNext` | |
| 4 | ウィザード 3 ページ目で「開始」 | `FirstRunWizard.OnNext` | 初回完了設定を保存して閉じる。 |
| 5 | 接続したい SSID を一覧で選択 | `AdapterViewModel.Selected` | 起動時スキャン完了後。スキャン待機は操作数に含めない。 |
| 6 | 「接続」ボタンまたは Enter | `MainWindowCommands.ConnectAsync` | `ConnectDialog` が開く。 |
| 7 | パスフレーズを入力 | `ConnectDialog.PasswordBox` | WPA2-PSK の場合。 |
| 8 | ダイアログの「接続」 | `ConnectDialog.OnConnect` | ここで `WifiProfileSpec` を捕捉。 |
| — | 以降は自動: プロファイル登録→接続→疎通確認 | `ConnectionExecutor.ConnectAsync` | 成功時トースト。キャプティブなら `CaptivePortalDialog`。 |

設計上の合計: **8 操作**。
既に初回ウィザード完了済みなら 2〜4 を省き **5 操作**。Open/OWE でパスフレーズ不要なら 7 を省き **7 操作 (初回) / 4 操作 (2 回目以降)**。実機検証は未実施。

### 2.2 CLI

| # | 操作 | 識別子 | 備考 |
|---:|---|---|---|
| 1 | `mwc connect "SSID" -p "passphrase"` を実行 | `Program.BuildConnect` | 既定 `--auth WPA2PSK`, 既定アダプターは先頭、既定 timeout 30 秒。 |

設計上の合計: **1 コマンド**。成功時 stdout に `ssid/internet/captive` の JSON が出る。事前に SSID や認証を確認するなら `mwc scan` が加わり 2 コマンド。実機検証は未実施。

### 2.3 接続の内部段階

1. `WifiProfileSpec.Validate` / `ProfileXmlBuilder.Build` による入力検証と XML 生成。
2. `IWifiService.RegisterProfileAsync` によるプロファイル登録。PSK 系でパスフレーズ空の場合は既存プロファイル再利用のため登録をスキップ。
3. Enterprise かつ資格情報ありなら `SetProfileEapUserDataAsync`。
4. `IWifiService.ConnectAsync`。Windows 実装では `ConnectionWaiter` が接続通知を待つ。
5. `NetworkHistoryService.RecordConnection` と必要に応じ `EapAuthStatsService.RecordAttempt`。
6. GUI では `ConnectionProgressDialog`、成功/失敗通知、必要時 `CaptivePortalDialog`。

---

## 3. 上限と定数

実効値は現行コードから読み取ったもの。実機の OS/WLAN ドライバー制約は含まない。

| 領域 | 値 | 根拠/識別子 | 備考 |
|---|---:|---|---|
| SSID 最大長 | UTF-8 で 32 バイト | `WifiProfileSpec.Validate` | 超過は不正。 |
| WPA/WPA2/WPA3 PSK | 8〜63 文字、または 64 桁 hex | `WifiProfileSpec.Validate`, `ConnectDialog.IsPassphraseValid` | Core は ASCII printable 0x20-0x7E も検査。 |
| WEP キー | 5/13 ASCII、または 10/26 hex | `ConnectDialog.IsPassphraseValid` | ProfileXmlBuilder と整合させるとコメントあり。 |
| CLI 接続 timeout 既定 | 30 秒 | `BuildConnect` `--timeout` | 内部 CancellationTokenSource は timeout+5 秒。 |
| ConnectionExecutor 既定 timeout | 25 秒 | `ConnectionExecutor.ConnectAsync` | 呼出側が timeout 未指定のとき。GUI も 25 秒指定。 |
| GUI 自動再試行 | 最大 2 回 | `AdapterConnectExtension` | `RetryPolicy.MaxAttempts=3` の残り。 |
| GUI ユーザー承認リトライ | 最大 3 ラウンド | `AdapterConnectExtension` | `TroubleshootingDialog.ShouldRetry` が true の間。 |
| RetryPolicy 既定 | base 500ms / max 8s / attempts 3 | `RetryPolicy` | Full Jitter: `random(0, min(cap, base*2^attempt))`。 |
| AutoReconnect backoff | base 2s / max 2min / attempts 5 | `AutoReconnectService` | 決定的失敗は即打ち切り。 |
| ユーザー切断による自動再接続抑制 | 15 秒 | `AutoReconnectService` | `WasRecentlyDisconnectedByUser(..., 15s)`。 |
| ユーザー切断による failover 抑制 | 45 秒 | `AdapterFailoverService` | `WasRecentlyDisconnectedByUser(..., 45s)`。 |
| フェイルオーバー確認間隔 | 30 秒 | `AdapterFailoverService.CheckInterval` | 初回遅延 15 秒。 |
| 接続履歴 | 500 件 / 90 日 | `NetworkHistoryService.MaxEntries/RetentionDays` | 超過は古い側を削除。 |
| EAP 統計 | 200 組み合わせ | `EapAuthStatsService.MaxEntries` | SSID×EapType。 |
| 信号履歴 | SSID ごと 360 サンプル / 256 SSID | `SignalHistoryService` | コメントには 10 秒間隔なら 1 時間とある。実間隔は scan 設定依存。 |
| trusted AP baseline | 500 件 | `AutoReconnectService.MaxBaselineEntries` | `%LocalAppData%/MWC/trusted-aps.json`。 |
| アダプター別ピン留め SSID | 20 件 | `AdapterPreferencesService.PinSsid` | 超過分はリスト末尾から削る。 |
| 自動スキャン既定 | 15 秒 | `AppSettings.AutoScanIntervalSeconds`, FirstRunWizard | 0 で停止。読込時 0〜300 にクランプ。設定 UI 候補は 0/10/15/30/60/300 秒。 |
| GUI 品質計測/CLI 既定 ping | host `8.8.8.8`, samples 5 | `NetworkQualityService.MeasureAsync`, `BuildQuality` | 各 ping timeout 1500ms、間隔 200ms。 |
| 品質キャッシュ | 5 分 | `NetworkQualityService.CacheTtl` | host 単位。 |
| Quality grade | Excellent: RTT≤20ms かつ loss 0%; Good: ≤50ms かつ loss<2%; Fair: ≤100ms かつ loss<5%; それ以外 Poor | `NetworkQualityService.GradeFrom` | loss≥20% または RTT≥999 は Poor。 |
| bufferbloat grade | 増分 <30ms A, <60ms B, <100ms C, <200ms D, 以上 F | `NetworkQualityService.GradeBufferbloat` | working RTT が 999 以下 0 なら Unknown。 |
| bufferbloat 負荷 URL | `https://speed.cloudflare.com/__down?bytes=104857600` | `BuildQuality` | CLI 全体キャンセル 25 秒、負荷立上げ待ち 300ms。 |
| HTTP 疎通確認 timeout | 5 秒 | `HttpConnectivityChecker` | 期待本文 `Microsoft Connect Test`。 |
| 更新確認 timeout | 10 秒 | `AppUpdateService` | release notes は 500 文字で切り詰め。起動 3 秒後に確認。 |
| 通知 balloon | 3000ms | `NotificationService.Show` | NotifyIcon ベース。 |
| トレイ SSID 数 | アダプターあたり上位 8 | `SystemTrayService.UpdateAdapterMenus` | 接続中優先、次に信号順。 |
| JumpList 実効生成数 | 最大 7 項目 | `JumpListService.Update` | 接続中 1 + 最近 5 + rescan 1。コメントの「最大 10 ネットワーク」と乖離。 |
| 詳細パネル信号バー | 10 セグメント | `NetworkDetailViewModel.BuildBar` | quality/10 を 0〜10 に clamp。 |
| Export CSV 列 | 15 列 | `ExportService.ToCsv` | SSID,BSSID(1st),Signal,RSSI,Band,Channel,Width,PHY,Auth,Cipher,MaxSpeed,Vendor,Connected,HasProfile,ScannedAt。 |
| 設定保存先 | `%LocalAppData%/MWC/settings.json` | `SettingsService` | 一時ファイル経由で原子的置換。 |
| アダプター設定保存先 | `%LocalAppData%/MWC/adapters.json` | `AdapterPreferencesService` | |
| trusted AP baseline 保存先 | `%LocalAppData%/MWC/trusted-aps.json` | `AutoReconnectService` | |
| ログ保持 | 7 ファイル | `App.xaml.cs` の Serilog `retainedFileCountLimit: 7` | 日次 rolling。保存先 `%LocalAppData%/MWC/logs/mwc-.log`。 |
| テーマ数 | 7 | `AppTheme` | Dark/Light/System/Fluent/Solarized/Nord/Catppuccin。 |
| 言語 | 設定 UI 上 14 言語 | `SettingsViewModel.Languages` | resx は中立 `Strings.resx` + 14 言語分で計 15 ファイル。 |

---

## 4. 確かめ方

### 4.1 識別子の存在確認

地図に出る識別子は次のような grep で再確認できる。

```bash
rg -n 'class ConnectionExecutor|ConnectWithAppleFlowAsync|class ProfileXmlBuilder|class WifiUri' src
rg -n 'BuildConnect|BuildScan|BuildPasspoint|BuildImportCat|class AdapterCommand|class MultiAdapterCommand' src/MWC.Cli
rg -n 'class FirstRunWizard|class ConnectDialog|class QrCodeDialog|class SettingsDialog|class AdapterPreferencesDialog' src/MWC.App
rg -n 'MaxEntries|RetentionDays|maxSamples|maxSsids|MaxBaselineEntries|CheckInterval|AutoScanIntervalSeconds' src
```

### 4.2 定数の再測定

- 接続/リトライ: `src/MWC.Core/Services/ConnectionExecutor.cs`, `src/MWC.Core/Services/RetryPolicy.cs`, `src/MWC.App/ViewModels/AdapterConnectExtension.cs`
- 履歴/統計: `src/MWC.Core/Services/NetworkHistoryService.cs`, `EapAuthStatsService.cs`, `SignalHistoryService.cs`
- 品質: `src/MWC.Core/Services/NetworkQualityService.cs`, `src/MWC.Cli/QualityHistoryCommand.cs`
- 自動再接続/フェイルオーバー: `src/MWC.App/Services/AutoReconnectService.cs`, `AdapterFailoverService.cs`
- 設定と永続化: `src/MWC.App/Services/SettingsService.cs`, `src/MWC.Core/Services/AdapterPreferencesService.cs`

### 4.3 GUI 操作数の再測定

実機 Windows で:

1. `%LocalAppData%/MWC/settings.json` をリネームするなどしてクリーン状態にする。
2. MWC を起動し、`FirstRunWizard` の表示有無を記録する。
3. WPA2-PSK SSID を選択し、接続成功までのクリック/キー/文字列入力を数える。
4. Open/OWE と Enterprise でも別途数える。
5. 実測した場合は本ファイルの「設計上の操作数」を実測値へ更新し、測定日と環境を記す。

### 4.4 CLI の再測定

Windows + WLAN アダプター環境で:

```powershell
mwc list --status
mwc scan --adapter "Wi-Fi" --recommend
mwc connect "SSID" -p "passphrase" --timeout 30
mwc quality --samples 5
mwc export --format csv
```

終了コードは PowerShell で `$LASTEXITCODE`、bash 系なら `$?` で確認する。対応表は `src/MWC.Cli/Program.cs` の `ExitCode`。

### 4.5 テスト全走

この Linux 作業環境で実行可能な repo 付属ランナーは次。

```bash
bash tools/run-tests.sh
```

これは本物の `dotnet test` ではなく、repo 内の `tools/stubs/MiniRunner.cs` による近似ランナーである。スクリプト冒頭に差異と限界が明記されている。Windows/WPF/NuGet を使う正式経路は `tests/MWC.Core.Tests/MWC.Core.Tests.csproj` の `dotnet test` だが、本 Linux 環境では NuGet/SDK 制約により未検証。

### 4.6 未検証・注意点

- GUI の実表示、実接続時間、キャプティブポータルの実挙動、実 WLAN ドライバー応答は未検証。
- `dotnet test` 正式ランナーは未実行。
- `FirstRunWizard` 経路の操作数はコードから数えた設計上の値。
- README 記載のテスト件数は今回の実測対象外。
- `CertificatePickerDialog` は存在するが呼出し経路が無く、ユーザー到達可能な機能ではない。
