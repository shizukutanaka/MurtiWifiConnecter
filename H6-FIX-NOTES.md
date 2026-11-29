# H-6 修正検証メモ — run-tests.sh の利用者データ削除是正

日付: 2026-11-29
作業ブランチ: `fix/run-tests-data-guard`

## 修正内容

`tools/run-tests.sh` から、実データ置き場 `${XDG_DATA_HOME:-$HOME/.local/share}/MWC` への
`rm -rf` を撤去した。代わりに、テスト実行のたびに `$RUNDIR` 配下へ実行専用の空ディレクトリを
`mktemp -d` で作り、テストプロセスへ渡す `XDG_DATA_HOME` だけをそのディレクトリへ向ける。

この形にした理由:

- 削除ではなく向き先の変更なので、開発者/利用者の実データ置き場には最初から触れない。
- 代入を `dotnet "$RUNDIR/run.dll"` の前置きに限定しているので、親シェルやコンパイル過程の環境は変わらない。
  利用者が `XDG_DATA_HOME` を明示設定していても、テストプロセスへ渡る値だけが差し替わる。
- 毎回まっさらな一時ディレクトリなので、EapAuthStatsService 等の件数が前回実行から積み上がる問題は従来どおり防げる。
- `XDG_DATA_HOME` は絶対パスで渡す。相対パスだと .NET が無効値として `~/.local/share` へフォールバックするため、
  `$PWD/$RUNDIR/xdg-data.XXXXXX` 形にしている。
- 終了後に消すのはその実行で自分が作った一意な一時ディレクトリだけ。テストの終了コードは変えずに返す。

コンパイル方法、テスト対象の選び方、テストの assertion、終了コードの意味は変更していない。

## 実データ保全の実測

既定の実データ置き場 `$HOME/.local/share/MWC` に、次のダミー実データを置いて実行した。

```text
/home/hatch/.local/share/MWC/h6-sentinel.txt          43 bytes
/home/hatch/.local/share/MWC/nested/state.json        44 bytes
```

実行前の SHA-256:

```text
958108ba0af49924b3e19f0e33984ef36bd56e30f9cd9de26cc2e2465abc6ae9  /home/hatch/.local/share/MWC/h6-sentinel.txt
a5eebb5a6605e0685897bd4ab519d536a0cd7abe0f5540f98534e41f6cf6b51c  /home/hatch/.local/share/MWC/nested/state.json
```

`tools/run-tests.sh` 実行後の SHA-256:

```text
958108ba0af49924b3e19f0e33984ef36bd56e30f9cd9de26cc2e2465abc6ae9  /home/hatch/.local/share/MWC/h6-sentinel.txt
a5eebb5a6605e0685897bd4ab519d536a0cd7abe0f5540f98534e41f6cf6b51c  /home/hatch/.local/share/MWC/nested/state.json
```

実行後の `$HOME/.local/share/MWC` には上記 2 ファイルだけがあり、`history.json`、`adapters.json` 等の
新規ファイルは作られていなかった。ハッシュも一致したため、ダミー実データは無傷だった。
また `artifacts/bin/MiniRunner/Release/net10.0` 直下に `xdg-data.*` の残存ディレクトリはなく、
実行専用ディレクトリだけが片付けられたことを確認した。

なお調整途中で一時ディレクトリを相対パスで渡した検証実行では、.NET が `XDG_DATA_HOME` を無効値として
実ホームへフォールバックし、`history.json` / `adapters.json` が実データ置き場へ作られることを確認した。
最終形で絶対パス化した後の成功実行ではそれらが一切作られないことを確認している。この対比から、
テストが実際に既定データパスを使うケースを通っていること、および最終形の隔離が効いていることの両方を実測できた。

## テスト実行の実測

実行コマンド:

```bash
PATH="$HOME/tools/dotnet9:$PATH" \
DOTNET_ROOT="$HOME/tools/dotnet9" \
bash tools/run-tests.sh
```

環境メモ: この VM ではランナーが生成する net10 runtimeconfig を満たすため、VM 側の dotnet 配置に
Microsoft.NETCore.App 10.0.15 を追加して実行した。検証環境の準備であり、リポジトリの製品コードやテストには手を入れていない。

結果:

```text
running 78 test files (4 skipped: MWC.App-dependent or FsCheck)
passed 1267   failed 0   skipped 0   harness-errors 0
```

終了コード: `0`

件数は H-4 時の参考値 `1267 passed / 0 failed` と一致し、増減なし。テストの弱化
(assertion 削除、skip 追加、mock で隠す変更) はしていない。出力中の `4 skipped` はテストケースの skip ではなく、
近似ランナーが従来から対象外にしている MWC.App 依存 / FsCheck のテストファイル数。

## ci-linux ビルドの実測

CI の `build-linux` 相当として、次を実行した。

```bash
"$HOME/tools/dotnet9/dotnet" restore MWC.ci-linux.slnf
"$HOME/tools/dotnet9/dotnet" build MWC.ci-linux.slnf -c Release --no-restore \
  --disable-build-servers -p:UseSharedCompilation=false -m:1
```

結果:

```text
restore exit code: 0
build exit code: 0
Build succeeded.
    402 Warning(s)
    0 Error(s)
Time Elapsed 00:00:36.56
```

warning は既存の XML ドキュメント/コード分析警告であり、error は 0。ビルドは成功した。
