# AITool ImageEditor

Photoshopライクなレイヤー対応画像編集アプリ（Windows / WinUI 3）。

## 機能

- **レイヤー**: 追加・複製・削除・並べ替え・結合・統合、表示/非表示、不透明度、
  描画モード（通常 / 乗算 / スクリーン / オーバーレイ / 比較（暗）/ 比較（明））
- **ツール**: 移動、矩形選択、ブラシ（サイズ・不透明度・硬さ）、鉛筆、消しゴム、
  塗りつぶし（許容値指定）、スポイト、直線、矩形、楕円、文字、手のひら
  - ブラシ等は右ドラッグで背景色、スポイトは右クリックで背景色に取得
  - 選択範囲がある場合、描画・フィルターは範囲内に制限されます
- **カラー**: 前景色/背景色（カラーピッカー、16進入力、スウォッチ）、入れ替え
- **フィルター**: 階調の反転、グレースケール、セピア、明るさ・コントラスト、
  色相・彩度、ぼかし、シャープ（スライダー付きはライブプレビュー）
- **イメージ**: 画像サイズ変更、キャンバスサイズ変更、90°回転、左右/上下反転、
  選択範囲で切り抜き
- **履歴**: 元に戻す / やり直し（最大40ステップ）
- **ズーム/パン**: Ctrl+ホイール、全体表示、100%、手のひら / 中ボタンドラッグ
- **ファイル**: PNG / JPEG / BMP / GIF / WebP / TIFF の読み込み、
  PNG / JPEG / BMP への書き出し、レイヤーを保持するプロジェクト形式 `.aiep`

## ショートカット

| キー | 動作 |
|---|---|
| V / M / B / P / E / G / I | 移動 / 選択 / ブラシ / 鉛筆 / 消しゴム / 塗りつぶし / スポイト |
| L / U / O / T / H | 直線 / 矩形 / 楕円 / 文字 / 手のひら |
| X / D | 前景色・背景色の入れ替え / 初期色 |
| [ ] | ブラシサイズ変更 |
| Delete / Esc | 選択範囲クリア / 選択解除 |
| Ctrl+Z / Ctrl+Y | 元に戻す / やり直し |
| Ctrl+N / Ctrl+O / Ctrl+S | 新規 / 開く / 保存 |
| Ctrl+D | 選択解除 |

## ビルド

要件: Windows 10 1809 以降、.NET 8 SDK、Windows App Runtime 1.8
（自己完結版では不要）。

```powershell
.\build.ps1                    # フレームワーク依存版を publish\ に発行
.\build.ps1 -SelfContained     # ランタイム同梱版
.\build.ps1 -Runtime win-arm64 # ARM64 版
```

発行後は `publish\AITool.ImageEditor.exe` を実行してください（unpackaged 形式のため
インストール不要、フォルダごと配布できます）。

## 構成

- `src/AITool.ImageEditor.Core` — プラットフォーム非依存の編集コア
  （ドキュメント/レイヤー合成、描画、フィルター、履歴、`.aiep` 形式）。
  ピクセルは BGRA・ストレートアルファの生バッファで保持します。
- `src/AITool.ImageEditor` — WinUI 3 の UI（コードのみ、App.xaml のみ XAML）。
  画像ファイルの入出力は Windows.Graphics.Imaging（WIC）を使用します。
- `tests/AITool.ImageEditor.Core.Tests` — コアの単体テスト（どの OS でも実行可）。

```powershell
dotnet test tests\AITool.ImageEditor.Core.Tests
```

## プロジェクト形式 (.aiep)

zip アーカイブに `manifest.json`（ドキュメントとレイヤーのメタデータ）と
レイヤーごとの生 BGRA データを格納した形式です。PSD 形式には対応していません。
