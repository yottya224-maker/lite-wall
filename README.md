# LiteWall v3.1

Windows 10 / 11 向けの軽量なマルチモニター静止画壁紙マネージャーです。.NET 8 と Windows の `IDesktopWallpaper` COM API を使い、設定画面を閉じると小さな常駐プロセスだけが残ります。

## 構成

```text
LiteWall.exe（常駐・Win32）  ← Win32 メッセージ →  LiteWall.UI.exe（必要時のみ・WPF）
  トレイ・タイマー・IPC                           設定・プレビュー・WIC 並列処理
          │                                               │
          └──────────── LiteWall.Core（共有ライブラリ）─────┘
                        COM・IPC・設定・キャッシュ索引
```

- 常駐側は WPF、WinForms、GDI+、System.Text.Json、LINQ、暗号処理ライブラリを使わずに動作します。
- UI は ReadyToRun（R2R）で事前コンパイルします。ウィンドウを閉じると UI プロセスが終了し、使用していた RAM と VRAM を解放します。

## 主な機能

- モニターごとに「1 枚固定」「スライドショー」「管理しない」を選べます。識別用の番号を各画面に表示できます。
- 共有画像ライブラリで、順番再生、重複なしのシャッフル、ドラッグによる並べ替えに対応します。
- フルスクリーン時の自動一時停止と Windows 起動時の自動起動に対応します。
- UI がモニター解像度に合わせた JPEG（品質 90）を並列生成し、`wpcache` に保存します。切り替え時の `explorer.exe` の負荷を抑え、`index.tsv` でキャッシュから元画像を特定します。
- UI が `CmdRegisterUiHwnd` で通知先を登録し、常駐側の `MsgStateChanged` と Windows の `WM_SETTINGCHANGE` を受けて「表示中」とプレビューを即時更新します。

## ベンチマーク

Core i7-12700K、GeForce RTX 3070 Ti、2 画面（2560×1440 ＋ 1920×1080）での実測例です。Wallpaper Engine は静止画モードで測定しました。結果は画像や環境によって変わります。

| 項目 | LiteWall | Wallpaper Engine |
|---|---:|---:|
| 常駐 Private WS（UI 未表示） | **0.66 MB** | 静止時 4.32 MB / 切替時 35.98 MB |
| 常駐 Working Set | 2.56 MB | 28.83〜74.54 MB |
| 常駐 Commit | 6.64〜6.89 MB | 7.04〜38.81 MB |
| 常駐本体の CPU 時間（75 秒間） | 0.016 秒（0.0011%） | 0.672 秒 |
| 切替 1 回の CPU 時間（本体 ＋ explorer） | **0.052 秒** | 0.53 秒 |
| 設定 UI 表示中の Private WS / VRAM | 55.9 MB / 14.2 MB | 239.6 MB / 229.0 MB |
| 設定 UI 終了後の Private WS / VRAM | 1.39 MB / 0 MB | — |
| システムタイマー分解能 | 5.0 ms 維持 | 1.0 ms 固定 |
| ディスク使用量（本体 ＋ キャッシュ） | 約 12 MB | 2,274 MB |

## 動作環境

Windows 10 / 11（x64）と .NET 8 Desktop Runtime（x64）が必要です。

## ビルドと発行

.NET 8 SDK を用意し、リポジトリのルートで実行します。

```powershell
dotnet build LiteWall.UI\LiteWall.UI.csproj -c Release
dotnet build LiteWall.csproj -c Release
```

発行先のファイルを使用中の場合は先に LiteWall を終了してください。まず UI を R2R で発行し、次に常駐側を同じフォルダーに発行します。

```powershell
dotnet publish LiteWall.UI\LiteWall.UI.csproj -c Release -r win-x64 --no-self-contained -o publish
dotnet publish LiteWall.csproj -c Release -r win-x64 --no-self-contained -o publish
```

発行後は `publish` 内のファイルをまとめて配置し、`LiteWall.exe` を起動します。設定画面はトレイから開けます。
