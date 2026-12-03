# 設計判断

| ADR | 決定 |
| --- | --- |
| [0001](0001-modular-monolith.md) | モジュラーモノリス、ランタイム NuGet 依存なし |
| [0002](0002-cluster-transport.md) | 署名 HTTP gossip、コンセンサスストアなし |
| [0003](0003-in-memory-state.md) | 0.1 はメモリ状態 |
| [0004](0004-dashboard-stack.md) | Vue 3、UI フレームワークなし |
| [0005](0005-extension-interfaces.md) | 拡張インターフェース、プラグイン ABI なし |
| [0006](0006-extension-host.md) | ファーストパーティ拡張ホスト |
| [0007](0007-kafka-bridge.md) | Kafka ブリッジ、レビュー済みクライアント依存 1 つ |
| [0008](0008-rabbitmq-bridge.md) | RabbitMQ ブリッジ、レビュー済み依存 2 つ目 |
| [0009](0009-integration-client-dependencies.md) | 統合クライアントは固定パッケージのまま、ソースを内包しない |
| [0010](0010-otlp-traces.md) | トレーシング SDK なしの OTLP トレースと JSON ログ |
| [0011](0011-consistency.md) | 一貫性と障害時の意味 |
| [0012](0012-storage-format-versioning.md) | すべてのディスク形式にバージョン |
| [0013](0013-plugin-reload.md) | プラグインの原子的リロードと有界ライフサイクル |
| [0014](0014-dashboard-managed-users.md) | ダッシュボード管理口座とファイルユーザーストア |
| [0015](0015-dashboard-managed-acl.md) | ダッシュボード管理 ACL とライブスナップショット |

英語版 ADR が正です。各 ADR の要約は同じ構成を保ちます。
