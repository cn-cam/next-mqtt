# ADR 0010: トレーシング SDK なしの OTLP トレースと JSON ログ

- ステータス: 承認済み
- 日付: 2026-11-30

## 背景

運用担当者は CONNECT からルーティング、ローカル配信、クラスタ転送まで 1 通を追跡する必要があります。監査項目は OpenTelemetry トレース、`clientId`、`nodeId`、`messageId` で相関する構造化ログ、プラグインのライフサイクル時間を求めています。リポジトリ規則ではランタイムプロジェクトがサードパーティ NuGet を追加する前に ADR が必要です（ADR 0001）。OpenTelemetry .NET SDK は大きな依存ツリーで独自のエクスポーターを持ちますが、Broker に必要なのは 3 つだけです：親子リンクと標準 ID を持つスパン、コレクターへの OTLP 出力、サンプリングとバッチキュー。`System.Diagnostics.ActivitySource` が 1 つ目を提供し、OTLP/HTTP JSON は OpenTelemetry 仕様の安定部分です。

## 決定

組み込みの `ActivitySource` で計装し、OTLP/HTTP JSON を `/v1/traces` に POST する小さなバッチエクスポーターを自前で持ちます。OpenTelemetry SDK やエクスポーターパッケージは参照しません。トレースは既定で無効で、`Tracing:Enabled` がリスナーを登録します。エクスポーターは有界キューを使い、コレクターが遅い場合はスパンを破棄して公開をブロックしません。コンテキストはクラスタ公開メッセージの任意 `traceParent` で伝播し、trace id によるヘッドサンプリングを行います。構造化ログは `ILogger` スコープと組み込み JSON コンソールフォーマッターを使います。

## 影響

トレーシング SDK のパッチやライセンス確認は不要で、エクスポーターは自前のテストで守ります。ASP.NET Core、HTTP クライアント、ランタイムライブラリの自動計装は得られず、スパンは Broker が `BrokerTracing.Source` を呼ぶ箇所だけに存在します。OTLP/gRPC と protobuf は非対応で、コレクターは OTLP/HTTP JSON を受け付ける必要があります。JSON は protobuf より大きいですが、バッチは有界でバックプレッシャーではなく破棄します。将来 SDK 全体が必要になった場合の接縫はエクスポーターです。

## フォローアップ

1. Broker にデータベースやクライアント呼び出しが増えたときだけ計装を追加する。
2. エクスポーターの破棄カウンターを `/metrics` に出す。
3. JSON 量が問題になったら protobuf か gRPC を再検討する。
