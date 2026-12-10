# Fylr クイックスタート

[すべての言語](README.md) · [Fylr 0.3.79](https://github.com/4ls4mi/Fylr/releases/tag/v0.3.79) · [GitHub の Fylr プロジェクト](https://github.com/4ls4mi/Fylr)

## インストールと更新

Windows x64 で `Fylr-0.3.79-x64-setup.exe` をダウンロードして実行します。PC に .NET 10 Desktop Runtime がない場合は、セットアップが自動でインストールします。Windows の確認画面で許可してください。スタートメニューから Fylr を起動するか、セットアップの最後に **Open Fylr** を選びます。Fylr 内の **Main menu → Updates → Check for updates** から更新を確認できます。同じ画面で更新のダウンロードとインストール、自動更新の有効化ができます。

## ファイルの閲覧と表示設定

- 初期設定では **This PC** が開きます。**Devices and drives** をクリックすると、ドライブ一覧を折りたたんだり展開したりできます。**Home** では **Quick access**、**Favourites & shared**、最近のアクティビティを確認できます。起動時に Home を表示するには、**Settings → Navigation → Tabs and workspaces** にある **Open Fylr to** を変更します。
- サイドバーのメニューで **Full**、**Icons only**、**Hidden** を選べます。Full では境界線をドラッグして幅を調整できます。非表示にした場合は、戻るボタンの横にある **Show navigation panel** で再表示できます。サイドバー下部の **Windows** を展開すると、システムツールが表示されます。
- アドレスバーのパスを構成する項目をクリックすると、その場所に移動します。隣の矢印をクリックすると、直下にあるフォルダーとアーカイブが表示されます。アドレスバーの空白部分をクリックすると最近のパスが表示され、**Ctrl+L** でパスを編集できます。**View** ではアイコンの大きさや **List**、**Details**、**Tiles**、**Content** を切り替えられます。
- **Ctrl+T** で新しいタブ、**Ctrl+K** で検索、**Alt+↑** で親フォルダー、**Ctrl+A** ですべて選択です。Ctrl を押しながらクリックすると項目を個別に追加または除外でき、Shift を押しながらクリックすると範囲を選択できます。空白部分からドラッグして矩形選択することもできます。

初期状態の外観に戻すには、**Settings → Appearance → Whole-app design** で **Fylr default** を選びます。

## 項目を隠す・保護する

- 項目を右クリックして **Hide** を選びます。**View → Show → Hidden items** を選ぶと、通常の隠し項目が薄く表示されます。右クリックメニューの **Unhide** で隠し属性を解除できます。隠している間も内容は読み取れます。
- **Lock with password…** を選ぶと、ファイルやフォルダーを元のパスで暗号化できます。Fylr で開く際にパスワードを入力すると、元の項目が復元されます。使用後は再びロックしてください。**Protect copy with password…** は別の暗号化ファイル `.fylrlock` を作成します。元の項目は引き続き読み取れます。
- 実行ファイルや対応するショートカットに **Require password to launch in Fylr…** を設定すると、Fylr からアプリを起動する前にパスワードを求められます。Windows から直接起動すれば、この入力を省けます。

## プロパティ、ごみ箱、コントロール パネル

項目を選択して **Alt+Enter** を押すか、右クリックして **Properties** を選びます。項目に応じて **Details**、**Security**、**Sharing**、**Shortcut** などのタブが表示されます。**Recycle Bin** では **View** から表示を変更したり、**Item icons** を選んだりできます。ドラッグ選択、Ctrl や Shift による複数選択、**Ctrl+A** による全選択に対応しています。**Delete permanently…** と **Empty Recycle Bin** では確認が表示されます。サイドバーの **Windows** グループから **Control Panel** を開けます。対応ツールは Fylr のテーマで表示され、その他の項目は Windows 側で開く場合があります。

## Windows との統合とファイル選択

**Settings → Integrations → Windows replacement** の **Use Fylr for Windows replacements** をオンにします。対応するフォルダーやドライブの入口、**Win+E**、タスク マネージャーから Fylr を開くようになります。Windows が管理者の承認を求めることがあります。オフにすると、これらの入口が元に戻ります。設定が完了していない場合は、スイッチをオンにして再試行するか、**Turn off and restore Windows** を選びます。ZIP や Windows ライブラリの関連付けには **Open Fylr in Windows Default apps** を使います。

対応する「開く」「保存」「フォルダーの選択」ダイアログを置き換えるには、Fylr を起動したままにしてください。有効化する前にファイル選択を読み込んでいたアプリは、いったん閉じて開き直します。選択画面を開いたまま、Fylr で作業を続けられます。選択画面には独立したサイドバーと表示設定があり、サイドバーの幅を変えられます。**Search this PC** では、インデックスを作成済みのドライブを検索できます。**Use Windows picker** を選ぶと、Windows のファイル選択ダイアログに切り替わります。独自のダイアログや古い形式のダイアログは、元の画面を使用する場合があります。

## タスク マネージャーとアプリごとの制限

サイドバーから **Task Manager** を開きます。統合が有効な場合は **Ctrl+Shift+Esc** でも開けます。**Processes** では列の境界線をドラッグして幅を変えられます。**Download** と **Upload** に受信・送信速度が表示され、**TCP** には接続数が表示されます。対応している環境では計測が自動で始まります。Windows の承認画面のあとに速度が表示されない場合は、**Enable network rates** で再試行できます。**App limits** で制限を確認、解除できます。プロセスを右クリックすると、利用可能な CPU、メモリ、ネットワークの制限を設定できます。
