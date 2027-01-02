# 0134 REPLのヘルプとチュートリアル

Status: Accepted
Date: 2027-01-01 JST
Adopted: 2027-01-01 JST, ユーザー「チュートリアルとヘルプを実装」。置き場所、コマンド、対応言語は実装時に決めました。
Related: 0013（REPL）、0133（文書の形式）。
Files: `Documents/en/Aloe-tutorial.md`、`Documents/en/Aloe-help.md`、`Documents/ja/Aloe-tutorial.md`、`Documents/ja/Aloe-help.md`、`AloeRepl.Core/AloeReplGuide.cs`、`AloeRepl.Core/AloeReplSession.Guide.cs`、`AloeRepl.Core/AloeReplSession.cs`、`AloeRepl.Native/Program.cs`、`AloeRepl.Wasm/App.razor`、`AloeRepl.Wasm/wwwroot/app.css`、`Test_CompilerLib/AloeReplGuideTests.cs`。

## 問題

初めての人が順に学べる文書がありませんでした。REPLの `:help` はコマンドの一覧だけで、言語の説明は初期の機能しか挙げていませんでした。

## 決定

1. チュートリアル（13課）とヘルプ（機能ごとの項目）を、英語と日本語のMarkdown文書として `Documents/en` と `Documents/ja` に置きます。
2. REPLの共通エンジン `AloeRepl.Core` は、この4文書を埋め込んで表示します。REPL用の文章を別に持ちません。コンソール版とブラウザー版で同じ内容になります。
3. コマンドは次のとおりです。
   - `:help` はコマンドと項目の一覧、`:help <項目>` は項目の説明です。項目の名前でない単語には、その単語の説明がある項目の名前を返します。
   - `:tutorial`、`:tutorial list`、`:tutorial <番号>`、`:next`、`:back` で課を表示します。
   - `:try` は、今の課の例を専用の新しいセッションで実行します。利用者のセッションは変わりません。VMの設定（Host APIの許可など）は引き継ぎます。
   - `:lang en`、`:lang ja` で言語を変えます。最初の言語は、画面の言語が日本語なら日本語、それ以外は英語です。コンソールの文字コードで日本語を表せない時は、英語で始めます。
4. ブラウザー版には、ヘルプとチュートリアルのボタンを付けます。ボタンはコマンドと同じ動作です。
5. 文書の書き方を決めます。`## ` の見出しが1つの課（`## 1. 題名`）または項目（`## name: 題名`）です。`aloe` のフェンスはREPLへの入力、直後の `text` のフェンスはその出力です。
6. テストは、両言語のすべての例をREPLで実行して出力を文書と比べ、両言語の構成と例が同じことを確かめます。
7. 課の説明は、題名から操作の案内までを `=` 60文字の線で上下から囲みます（2027-01-02追加、ユーザー「チュートリアルの文章はセパレータで囲んでわかりやすくして」「色も変えられると良い」）。線は共通エンジンが出力に含めます。色は `AloeReplResult.IsLesson` を見て各ホストが付け、コンソール版は `DarkCyan`、ブラウザー版は `app.css` の `.lesson` です。利用者の入力、`:try` の結果、ヘルプ、課の一覧には付けません。

## 採用しなかった案

- REPLの文章をC#や `.resx` に書く: 文書と内容がずれます。
- `:try` を利用者のセッションで実行する: 同じ名前の変数やクラスがあると失敗します。
- 練習の答えを自動で判定する: 答えの書き方が1つに決まりません。

## 影響

- `AloeReplSession.HelpText` はなくなりました。`AloeReplSession` のコンストラクターに、省略できる引数 `guideLanguage` が増えました。
- 言語の構文とVMは変わりません。機能を変えた時は、例のテストが古い説明を見つけます。
- 外部への通信やファイルの読み書きは増えません。
