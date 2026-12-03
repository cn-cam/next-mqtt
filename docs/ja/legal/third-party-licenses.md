# サードパーティライセンス

コア Broker、プロトコルコーデック、HTTP API は .NET 10 プラットフォームのみを使います。Kafka と RabbitMQ ブリッジは、レビュー済みの任意のランタイム依存を 2 つ追加します。両方を無効にすれば Broker にサードパーティ NuGet 依存はありません。

## ビルドとテストツール

ランタイムには配布しません：

| コンポーネント | バージョン | ライセンス | 範囲 |
| --- | --- | --- | --- |
| xunit | 2.9.x | Apache-2.0 | テストのみ |
| xunit.runner.visualstudio | 3.1.x | Apache-2.0 | テストのみ |
| Microsoft.NET.Test.Sdk | 18.x | MIT | テストのみ |
| coverlet.collector | 10.x | MIT | テストのみ |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.x | MIT | テストのみ |
| dotnet-reportgenerator-globaltool | 5.6.x | Apache-2.0 | カバレッジレポート生成 |
| Vue | 3.5.x | MIT | ダッシュボード |
| Vue Router | 4.x | MIT | ダッシュボード |
| Pinia | 3.x | MIT | ダッシュボード |
| Vite | 7.x | MIT | ダッシュボードビルド |
| VitePress | 1.6.x | MIT | ドキュメントサイト |

## ランタイムとともに配布

ダッシュボードは静的バンドルです。以下のサーバー側パッケージは Broker プロセスが読み込み、JavaScript パッケージはバンドルにコンパイルされます。

| コンポーネント | バージョン | ライセンス | 用途 |
| --- | --- | --- | --- |
| Vue | 3.5.x | MIT | UI フレームワーク |
| Vue Router | 4.x | MIT | クライアント側ルーティング |
| Pinia | 3.x | MIT | セッションと UI 状態 |
| Confluent.Kafka | 2.6.x | Apache-2.0 | 任意の Kafka ブリッジ用サーバー側プロデューサー（ADR 0007） |
| RabbitMQ.Client | 7.3.x | Apache-2.0（Apache-2.0 OR MPL-2.0 から選択） | 任意の RabbitMQ ブリッジ（ADR 0008） |
| mqtt (MQTT.js) | 5.16.x | MIT | デバッガーが使うブラウザー MQTT 3.1.1 / 5.0 クライアント |
| mqtt-packet | 9.x | MIT | パケットのエンコードとデコード |
| readable-stream | 4.x | MIT | ストリーム実装 |
| ws | 8.x | MIT | WebSocket トランスポート（ブラウザービルド） |
| worker-timers | 8.x | MIT | バックグラウンドタブの間引きに耐える keep-alive タイマー |
| buffer / process / events | 6.x / 0.11.x / 3.x | MIT | ブラウザーポリフィル |
| ieee754 | 1.2.x | BSD-3-Clause | `buffer` が使う数値ヘルパー |
| split2 | 4.x | ISC | ストリームのフレーミング |
| lru-cache | 10.x | ISC | クライアントのキャッシュ |

`web/package-lock.json` の残りの推移的パッケージは MIT、ISC、BSD-2-Clause、BSD-3-Clause、0BSD のいずれかで、すべて Apache-2.0 と互換です。`typescript`（Apache-2.0）と Vite ツールチェーンはビルド時のみで、再配布しません。

コンテナのベースイメージ（`mcr.microsoft.com/dotnet/...`、`node:...`、使用する場合は `nginx`）はそれぞれのライセンスで配布され、本リポジトリには内包しません。

依存を追加するときはこの表を更新し、Apache-2.0 と互換であることを確認してください。
