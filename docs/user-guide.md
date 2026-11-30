# MWC ユーザーガイド

MWC (Multi WiFi Connector) は Windows / Linux / macOS で動作する Wi-Fi 管理ツール。複数アダプターの同時管理、QR コード共有、企業向け EAP-TLS 認証に対応する。

## インストール

> ⚠️ **リリースはまだ公開されていない。** 現時点で入手方法は「ソースからのビルド」のみ。
> 下記の winget/Scoop/Chocolatey/dotnet tool はリリースパイプライン
> (`.github/workflows/release.yml`)で最初のリリースを切って初めて有効になる
> (詳細: [`README.md`](../README.md#インストール)、[`docs/COMPLETION-CHECKLIST.md`](COMPLETION-CHECKLIST.md))。

### Windows(リリース公開後)

```powershell
# winget
winget install ShizukuTanaka.MWC

# Scoop
scoop install mwc

# Chocolatey
choco install mwc
```

### CLI(リリース公開後)

```bash
dotnet tool install --global mwc-cli
```

主なコマンド(全コマンドは `mwc --help`、各コマンドは `mwc <cmd> --help`):

```bash
mwc list                       # アダプター一覧
mwc scan                       # 周辺ネットワークをスキャン
mwc connect "SSID" -p PASS     # 接続(-p 省略時は $env:MWC_PASSWORD)
mwc import-cat file.eap-config --username you@univ -p PASS
                               # eduroam CAT ファイルから接続
mwc passpoint                  # 周囲の Passpoint (Hotspot 2.0) 対応 AP
mwc privacy --mac-mode hardware
                               # MAC 追跡のプライバシー勧告(助言のみ)
mwc qr "SSID" -p PASS          # WIFI: QR コード URI を出力
mwc export --format csv        # スキャン結果を CSV 出力
```

`--json` を付ければ全コマンドが JSON を出力する(パイプ処理に安全)。
Enterprise(802.1X)接続の詳しい例は [README](../README.md) の CLI 節を参照。

## 基本操作 (GUI)

起動すると利用可能な Wi-Fi アダプターと周辺ネットワークが一覧表示される。

ネットワークに接続するには、一覧から SSID を選び「接続」を押す。保護されたネットワークではパスフレーズの入力を求められる。一度接続したネットワークは履歴に保存され、次回以降は自動再接続の候補になる。

複数の Wi-Fi アダプターを搭載している場合、各アダプターを独立して別々のネットワークに接続できる。これは一方を社内ネットワーク、もう一方をモバイルテザリングに繋ぐといった用途に有効。

## QR コードでの共有

接続済みネットワークの QR コードを表示すると、スマートフォンのカメラでスキャンするだけで他のデバイスを同じネットワークに接続できる。表示するには対象ネットワークを右クリックして「QR コードを表示」を選ぶ。

QR コードは標準の `WIFI:` URI スキームに準拠しているため、iOS / Android の標準カメラアプリで読み取れる。

## 企業向け機能

### EAP-TLS クライアント証明書

企業ネットワークで証明書ベース認証 (EAP-TLS) を使う場合、クライアント証明書は事前に Windows のユーザー証明書ストアへインストールしておく。現時点の接続ダイアログに「証明書を選択」ボタンはなく、MWC から特定の証明書を指定することはできない。EAP-TLS で接続すると、Windows がユーザー証明書ストアから Client Authentication EKU を持つ適切な証明書を自動選択するプロファイルが使われる。

### eduroam

大学や研究機関の eduroam ネットワークには、CAT (Configuration Assistant Tool) からダウンロードした設定ファイル (`.eap-config`) を CLI の `mwc import-cat` でインポートして接続できる。現時点で GUI の設定画面に eduroam インポート機能はない。

```bash
mwc import-cat eduroam.eap-config --username you@univ.ac.jp -p PASS
```

`-p` を省略した場合は `MWC_PASSWORD` 環境変数を読む。CAT XML には利用者の資格情報が含まれないため、PEAP / EAP-TTLS では `--username` とパスワードが必要。`--dry-run` を付けると接続せずに解析結果を確認できる。

### Group Policy / Intune

現時点では、Group Policy または Microsoft Intune で MWC の動作を制御する機能はない。接続可能な SSID の制限、設定変更の禁止、最低セキュリティレベルの強制などの管理機能も実装されていない。詳細は [FAQ](faq.md) を参照。

## テーマ

設定からアプリのテーマを変更できる。System / Dark / Light に加え、Windows 11 公式の Fluent デザイン、Solarized、Nord、Catppuccin の各テーマを選べる。Fluent テーマは Windows の Light/Dark モード切り替えに自動追従する。

## 言語

15 言語に対応 (日本語 / 英語 / 中国語簡体・繁体 / 韓国語 / スペイン語 / フランス語 / ドイツ語 / ロシア語 / アラビア語 / ポルトガル語 / ヒンディー語 / ベンガル語 / タミル語)。設定から変更できる。

## キーボードショートカット

| ショートカット | 動作 |
|---|---|
| Ctrl+R | ネットワークを再スキャン |
| Ctrl+, | 設定を開く |
| Enter | 選択中のネットワークに接続 |
| F1 | ヘルプを表示 |

全機能はキーボードのみで操作可能 (WCAG 2.1 AA 準拠)。スクリーンリーダー (NVDA / JAWS / ナレーター) に対応している。
