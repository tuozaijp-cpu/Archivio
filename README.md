# Archivio

Archivio（アルキーヴィオ）は、動画ファイルを一覧表示し、埋め込みタグ、カバー画像、動画の技術情報を管理するWindowsデスクトップアプリケーションです。動画ファイルをメタデータの保存先として扱い、一覧や詳細画面から動画を検索・再生できます。

バージョン: **1.4.8**

## 開発者向けの再現可能なビルドとテスト

このリポジトリではNuGetの直接依存バージョンを固定し、`packages.lock.json`をコミットして復元結果を固定しています。パッケージを変更した場合は、ロックファイルを更新して差分を確認してください。

PowerShellでリポジトリのルートから次の手順を実行します。

```powershell
dotnet restore Archivio.slnx
dotnet build Archivio.slnx -p:Platform=x64 -c Debug --no-restore
dotnet build Archivio.slnx -p:Platform=x64 -c Release --no-restore
dotnet run --project Archivio.CompatibilityTests/Archivio.CompatibilityTests.csproj -p:Platform=x64 -c Release --no-build
```

互換性テストはFFmpegが`PATH`にある場合、MP4/MKV、フレーム取得、サムネイル生成まで実行します。FFmpegがない場合は、FFmpeg依存テストを5秒以内の検出結果に基づいて理由付きでスキップします。テストは一時ディレクトリを作成し、終了時に再試行付きで削除します。

通常のビルド構成は`Debug`と`Release`、プラットフォームは`x86`、`x64`、`ARM64`です。日常の検証と配布確認では`x64`を使用してください。公開は既存の`win-x86.pubxml`、`win-x64.pubxml`、`win-arm64.pubxml`を使用します。

## 動作環境とインストール

- Windows 10（バージョン1809、ビルド17763以降）またはWindows 11
- .NET 10 Desktop Runtime（x64）
- FFmpeg／FFprobeは任意です。再MUX、フレームキャプチャ、一覧作成、および詳細な技術情報の取得に使用します。

セットアッププログラムを実行し、画面の案内に従ってインストールしてください。起動時にフォルダーのパスを引数として渡すと、そのフォルダーを開きます。

## 画面上部の機能

### フォルダー選択

「フォルダー選択」から動画が入ったフォルダーを選びます。「サブフォルダーも検索」を有効にすると、下位フォルダーも検索対象になります。起動時にフォルダーのパスを指定して開くこともできます。

### 再読み込み

現在のフォルダーを再走査し、ファイルの追加・削除・移動などを一覧に反映します。メタデータやサムネイルも必要に応じて読み直します。

### 検索ウィンドウ

上部の検索欄に文字を入力すると、一覧をその場で絞り込みます。列見出しのフィルターボタンから、その列に含まれる値を選択して絞り込むこともできます。列見出しを押すと並べ替えます。

### CSV保存

一覧に表示されている動画のファイル名、ファイルサイズ、タグ情報、技術情報などをCSV形式で保存します。検索や列フィルターで絞り込んだ場合は、現在の一覧内容が出力対象です。

### 表示項目

「表示項目」から動画一覧に表示する列を選択できます。列の幅や順序は一覧上で変更できます。列の表示状態、順序、幅は設定に保存されます。

### 詳細項目

「詳細項目」から詳細画面に表示するメタデータ項目を選択し、表示順を変更できます。項目の表示・順序設定は保存されます。

### カスタム項目

「カスタム項目」からユーザー独自のメタデータ項目を定義します。項目の表示名、種類、分類、一覧・詳細画面への表示などを設定できます。値は対象動画のタグに保存されます。コンテナ形式によって保存できる項目は異なります。

### 高速直接保存

「高速直接保存」を有効にすると、タグや画像を保存するときに元動画の一時コピーを作らず、ファイルへ直接書き込みます。無効の場合は作業用コピーを使って保存後に置き換えます。直接保存を初めて有効にするときは確認が表示されます。直接保存は処理を速くできますが、保存中の障害に備えて、重要な動画は事前にバックアップしてください。

### 中止ボタン

一覧の読み込み中に押すと、現在のフォルダー再読み込みをキャンセルします。キャンセル後は中止したことをメッセージ領域に表示します。

### 詳細／タイル切り替え

「詳細」表示では列形式の一覧を表示します。「タイル」表示ではサムネイル、タイトル、出演者をカード形式で表示します。

### タイルサイズ変更

タイル表示の画像とカードの大きさを4段階で変更します。詳細表示中はタイルサイズの変更は一覧に適用されません。

### ファイル一覧表示

対応する動画ファイルを一覧またはタイルで表示します。対応拡張子は `.mp4`、`.m4v`、`.mov`、`.mkv`、`.avi`、`.wmv`、`.webm`、`.mpeg`、`.mpg`、`.ts`、`.m2ts`、`.mts`、`.3gp`、`.3g2`、`.flv`、`.ogv`、`.vob`、`.asf` です。項目を選択すると詳細画面に情報を表示します。ダブルクリックすると関連付けられたアプリで動画を開きます。

## ファイル一覧の右クリックメニュー

### 複数動画の一括処理

詳細表示またはタイル表示で、CtrlキーまたはShiftキーを使って複数の動画を選択し、選択した動画を右クリックして一括操作を実行できます。どちらの表示で選択しても選択状態は同期されます。一括操作は2件以上を選択したときに使用できます。

#### タグを一括編集

「タグを一括編集」では、編集する項目にチェックを付けて値を入力し、選択中の動画へ適用します。標準項目とカスタム項目を編集でき、チェックしていない項目は変更しません。チェックした項目が空欄の場合、その項目の値をクリアします。適用前に入力値が検証され、無効な値がある場合は保存を開始しません。

タグは動画ごとに保存されます。入力欄の初期値は現在の操作対象として選択されている動画から表示されます。処理中はファイル名と進捗が表示され、完了後に各動画の結果を確認できます。個別の保存に失敗しても残りの動画の処理を続けます。

#### タグから一括リネーム

「タグから一括リネーム」では、ファイル名テンプレートから選択中の各動画の新しい名前を生成し、適用前に一覧で確認できます。テンプレートは通常の「タグからファイル名を生成」と共通で、変更するとプレビューも更新されます。

生成先の名前が選択中の別動画と重複する場合や、同名のファイルまたはフォルダーがすでにある場合は、その動画のリネームをスキップします。名前に変更がない場合もスキップされます。処理は動画ごとに行い、失敗した場合も残りの動画を続けて処理します。完了後に成功・スキップ・失敗の件数と各動画の結果を確認できます。

### ファイル名変更

動画を右クリックして「ファイル名変更」を選択し、新しい名前を入力します。元の拡張子と異なる拡張子が入力された場合も、元の拡張子を維持します。

### タグからファイル名を生成

「タグからファイル名を生成」では、テンプレートにメタデータを埋め込んだファイル名をプレビューしてから適用できます。テンプレートは設定に保存されます。既定のテンプレートは次のとおりです。

```text
[\credits.cast.0]\work.title[\identifiers.catalog-number]
```

`\work.title` のように項目IDの前に `\` を付ける記法を利用できます。角括弧などの文字をファイル名に含めることもできます。出演者などの複数値は `.0`、`.1` のように番号を指定できます。標準項目とカスタム項目のIDが使用でき、空の値は空文字として扱います。ファイル名に使用できない文字は `_` に置き換え、元の拡張子を維持します。

### ファイルの削除

「削除」を選ぶと確認ダイアログが表示されます。確定すると動画ファイルを削除し、一覧と関連キャッシュから取り除きます。削除したファイルは元に戻せないため、実行前に確認してください。

### FFmpegで再MUX

「再MUX」は動画・音声ストリームを再エンコードせず、コンテナを作り直した動画ファイルを元ファイルと同じフォルダーに作成します。元ファイルは削除・変更しません。出力先に同名ファイルがある場合は連番のファイル名を使用し、既存ファイルを上書きしません。出力ファイルは作成後に一覧へ追加され、メタデータはバックグラウンドで読み込まれます。

### キャッシュをクリア

現在のフォルダーに関する保存済みメタデータキャッシュ、サムネイルキャッシュ、技術情報キャッシュを削除してから、一覧を読み込み直します。動画ファイル自体は削除・変更しません。

### 表示言語

右クリックメニューの「表示言語」から日本語または英語を選べます。選択した言語は保存され、画面を再起動せずに表示へ反映されます。

## 詳細画面

### 動画再生

詳細画面上部の「再生」へ切り替えると、選択中の動画を画面内で再生します。再生中は誤操作を防ぐため、画像操作やタグ保存などの編集ボタンは使用できません。左右矢印キーで5秒移動、上下矢印キーで音量を5%変更、スペースキーで再生／一時停止できます。

### キャプチャ

動画再生中に「キャプチャ」を押すと、現在の再生位置のフレームを画像として取得し、カバー画像の編集内容へ追加します。動画ファイルへ書き込むには、カバー画像表示へ戻り「画像保存」を押してください。

### 一覧作成

「一覧作成」は動画の長さに応じた複数のフレームを取得し、5×5のサムネイルシートを作成します。生成画像はカバー画像の編集内容へ追加されますが、その時点では動画ファイルに保存されません。「画像保存」で書き込んでください。作成中は関連ボタンが無効になります。

### 画像保存・表示

カバー画像表示では、選択中の動画に埋め込まれた画像を表示し、複数画像がある場合は切り替えて確認できます。追加・置き換え・削除した画像やキャプチャ画像は編集状態として保持されます。「画像保存」を押すと動画ファイルへ反映します。保存中は対象ファイルの操作ボタンが無効になり、完了・失敗は上部のメッセージ領域に表示されます。

### 画像追加

「追加」から画像ファイルを選択してカバー画像へ加えます。画像をカバー画像領域へドラッグ＆ドロップして追加することもできます。対応形式はJPEGとPNGです。追加後に「画像保存」を押すまでは動画ファイルに書き込まれません。

### 画像削除

表示中の画像を「削除」で編集内容から取り除きます。動画ファイルへの反映は「画像保存」を押したときに行われます。

### 画像置き換え

「置き換え」から画像を選び、現在選択中の画像と差し替えます。置き換えを動画ファイルへ反映するには「画像保存」が必要です。

### タグ情報保存

詳細画面の編集項目を変更し、「タグ保存」を押すと選択中の動画へ保存します。保存中は再生、キャプチャ、一覧作成、画像編集、画像保存、タグ保存などの操作が無効になります。処理の進行・完了・失敗は上部のメッセージ領域で確認できます。

書き込み可能な項目や書き込み方式はファイル形式により異なります。MP4系（MP4、M4V、MOV）およびMatroska系（MKV、WebM）には形式別の処理を行います。その他の形式は読み取り専用として扱い、書き込みできない項目は保存されません。大切なファイルは保存前にバックアップし、保存後に内容を確認してください。

### 表示列数変更

詳細画面上部の選択欄から、編集可能なタグ項目を1列または2列で表示できます。選択した列数は設定に保存され、次回起動時に復元されます。

### 技術情報表示

詳細画面の技術情報欄には、動画・音声の再生時間、解像度、フレームレート、ビットレート、コーデックなどを表示します。技術情報は取得専用で、タグ編集・保存の対象ではありません。

## FFmpeg／FFprobeについて

FFmpegとFFprobeは任意の外部ツールです。利用するには実行ファイルを環境変数 `PATH` に登録してください。FFmpegは再MUX、キャプチャ、一覧作成に使用します。FFprobeはストリームごとの詳細な技術情報の取得に使用します。

FFprobeが見つからない場合は、Windowsのファイルプロパティ取得へフォールバックします。その場合、ストリーム数など一部の技術情報を取得できないことがあります。FFmpegは `settings.json` の `FfprobePath` に指定したFFprobe実行ファイルと同じフォルダー、環境変数 `PATH`、Windowsの `where.exe` を使って検索します。FFmpegが利用できない場合、再MUX、キャプチャ、一覧作成は実行できません。エラーは画面に表示され、詳細はログに記録されます。

設定ファイルは `%LOCALAPPDATA%\Archivio\settings.json` に保存されます。ログは `%LOCALAPPDATA%\Archivio\Archivio.log` に出力されます。

## ファイル名生成で指定できるタグ名一覧

テンプレートには、以下の項目IDを指定できます。IDは大文字・小文字を含めてそのまま入力してください。複数値を持つ項目は `.0`、`.1` のように添字を付けると、個別の値を指定できます。出演者は `credits.cast.0` で人物名を指定でき、`.character` と `.lead` を付けて役名・主演フラグも指定できます。カスタム項目は設定したID（`custom.` で始まるID）を使用します。

| 分類 | タグ名 |
| --- | --- |
| ファイル | `file.name`, `file.size` |
| 作品 | `work.title`, `work.subtitle`, `work.original-title`, `work.alternate-titles`, `work.description`, `work.synopsis`, `work.keywords`, `work.content-type`, `work.category`, `work.comment` |
| 出演者・スタッフ | `credits.participants`, `credits.cast`, `credits.crew`, `credits.production-companies`, `credits.distributors`, `credits.publishers` |
| シリーズ | `series.name`, `series.season-number`, `series.episode-number`, `series.episode-title`, `series.episode-id`, `series.season-count`, `series.episode-count`, `series.publication-year`, `series.part-number` |
| 発行元 | `publication.publisher`, `publication.label` |
| 日付 | `dates.release`, `dates.recording`, `dates.filming`, `dates.purchased`, `dates.archivio-registered`, `dates.archivio-updated` |
| 評価 | `evaluation.rating`, `evaluation.content-rating`, `evaluation.personal-notes` |
| 識別子 | `identifiers.catalog-number`, `identifiers.barcode`, `identifiers.imdb`, `identifiers.tmdb`, `identifiers.tvdb` |
| 入手情報 | `acquisition.price`, `acquisition.currency`, `acquisition.seller`, `acquisition.url`, `acquisition.source`, `acquisition.original-media` |
| 権利 | `rights.copyright-holder`, `rights.license`, `rights.source` |
| 撮影場所 | `location.filming`, `location.country` |
| 動画技術情報 | `technical.duration`, `technical.frame-width`, `technical.frame-height`, `technical.frame-rate`, `technical.video-bitrate`, `technical.video-codec`, `technical.video-profile`, `technical.video-level`, `technical.video-fourcc`, `technical.total-bitrate`, `technical.video-aspect-ratio`, `technical.video-pixel-aspect-ratio`, `technical.video-rotation`, `technical.video-hdr`, `technical.video-color-space`, `technical.video-color-primaries`, `technical.video-transfer`, `technical.video-matrix`, `technical.video-mastering-display`, `technical.video-maxcll`, `technical.video-maxfall`, `technical.video-stereo-3d`, `technical.video-360`, `technical.video-encoder`, `technical.video-encoding-settings`, `technical.video-stream-count`, `technical.video-track-id`, `technical.video-track-name` |
| 音声技術情報 | `technical.audio-sample-rate`, `technical.audio-bitrate`, `technical.audio-codec`, `technical.audio-profile`, `technical.audio-channels`, `technical.audio-channel-layout`, `technical.audio-language`, `technical.audio-loudness`, `technical.audio-replaygain`, `technical.audio-ebu-r128`, `technical.audio-true-peak`, `technical.audio-stream-count`, `technical.audio-track-id`, `technical.audio-track-name` |

技術情報やファイル情報は読み取り専用の場合があります。また、値が取得できない項目は空文字として扱われます。カバー画像の `artwork.cover` と `artwork.thumbnail` は画像データを文字列としてファイル名にできないため、テンプレートでは使用できません。
