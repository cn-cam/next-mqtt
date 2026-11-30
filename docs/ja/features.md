# 機能一覧

このページは現在のリリースにおける実装の契約です。完全に実装済みのもの、一部のみ、
計画中のものを分けて示すので、導入判断を宣伝文句に頼らずに行えます。

凡例：✅ 実装済み · ⚠️ 一部実装または文書化された制限あり · ❌ 未実装

## プロトコルとトランスポート

| 機能 | 状態 | 補足 |
| --- | --- | --- |
| MQTT 3.1.1（レベル 4） | ✅ | コーデック、フラグ、CONNACK 戻り値 |
| MQTT 5.0（レベル 5） | ✅ | 主要パケットとプロパティ |
| TCP リスナー | ✅ | 既定ポート 1883 |
| TLS リスナー | ✅ | 任意の PFX/PEM 証明書、TLS 1.2/1.3 |
| WebSocket リスナー | ✅ | `/mqtt`、サブプロトコル `mqtt` |
| セキュア WebSocket | ✅ | Kestrel HTTPS エンドポイント + `/mqtt` |
| QoS 0/1/2 | ✅ | 双方向、再送、重複排除 |
| Retained メッセージ | ✅ | ワイルドカード取得、期限、削除 |
| 遺言と遺言遅延 | ✅ | 正常な DISCONNECT では抑制 |
| セッション期限 | ✅ | MQTT 5 の interval、DISCONNECT での更新 |
| セッション乗っ取り | ✅ | 前の接続は `0x8E` を受け取る |
| オフラインキュー | ✅ | 永続セッションごとに有界 |
| 共有サブスクリプション | ✅ | `$share/{group}/{filter}`、メッセージごとにグループ内の 1 メンバー |
| 購読オプション | ✅ | `noLocal`、`retainAsPublished`、retain handling |
| トピックエイリアス | ✅ | 双方向。送信はクライアントの Topic Alias Maximum で制限 |
| 拡張認証（`AUTH`） | ✅ | 差し替え可能なプロバイダーとのチャレンジ/レスポンス。組み込み `nextmqtt-jwt` |
| サーバー側 receive-maximum の適用 | ⚠️ | 自身の inflight ウィンドウを広告して制限 |
| 配信時のクライアント最大パケット | ⚠️ | 受信は制限、送信の切り詰めは未対応 |
| MQTT over QUIC | ❌ | 調査項目 |
| HTTP webhook ブリッジ | ✅ | ルール単位の有界キュー、再試行、起点ノードのみ送信 |
| プラグインホスト | ✅ | マニフェスト + 回収可能なロードコンテキスト、認証器/認可器の選択 |
| ルールエンジンのアクション | ✅ | 保存前にトピックフィルタで `drop`、接頭辞 `rewrite` |
| NATS ブリッジ | ✅ | テキストプロトコル出版、有界キュー、自動再接続 |
| Kafka ブリッジ | ✅ | Confluent.Kafka プロデューサー、NATS と同じフィルタと上限 |
| RabbitMQ ブリッジ | ✅ | durable な topic 交換機、publisher confirm、自動再接続 |

## セッションと配信

| 機能 | 状態 | 補足 |
| --- | --- | --- |
| Clean Start / Session Present | ✅ | MQTT 3.1.1 と 5.0 のセマンティクス |
| 永続セッション | ✅ | 既定はメモリ、任意でディスクへスナップショット |
| セッション期限の巡回 | ✅ | バックグラウンドの保守ループ |
| QoS 1/2 inflight ウィンドウ | ✅ | セッションごとに設定可能 |
| パケット ID の割当 | ✅ | inflight 中の ID を避ける |
| オフラインキューの上限 | ✅ | 最古を破棄して計数 |
| 重複購読の集約 | ✅ | クライアントごとに最大 QoS で 1 回配信 |
| 再起動後の状態保持 | ✅ | retained ジャーナルとセッション/レプリカのスナップショット。未確認メッセージはスナップショットから再送 |
| セッションのバックアップ/復元 | ✅ | `GET`/`POST /api/v1/backup` で retained とセッションを入出力 |
| 正常停止時のドレイン | ✅ | `Server:DrainTimeoutSeconds` まで inflight の確認を待つ |
| ノード間のセッション移行 | ✅ | `CleanStart=false` で所有者または最新レプリカから引き継ぐ |

## セキュリティ

| 機能 | 状態 | 補足 |
| --- | --- | --- |
| PBKDF2-SHA256 パスワード | ✅ | バージョン付き形式、210k 回 |
| HS256 JWT | ✅ | `exp`、`nbf`、issuer、audience、roles |
| 匿名アクセス | ✅ | 明示的な有効化のみ |
| トピック ACL | ✅ | 順序付きルール、ID プレースホルダー、glob |
| retained 読み取り ACL | ✅ | 配信時に再確認 |
| TLS | ✅ | MQTT、ダッシュボード/WSS |
| ダッシュボードのトークン認証 | ✅ | HS256 Bearer |
| API キー | ✅ | SHA-256 ダイジェストの許可リスト |
| ロールベースの管理権限 | ❌ | 現状は管理者ロールのみ |
| 接続/メッセージのレート制限 | ✅ | リモートアドレス単位とクライアント単位のトークンバケット |
| トピック単位の公開クォータ | ✅ | フィルタごとに 1 つのバケットをクライアント間で共有 |
| 送信トピックエイリアス | ✅ | クライアントの Topic Alias Maximum 内で接続ごとに割当 |
| 購読識別子クォータ | ✅ | `MaxSubscriptionIdentifiersPerClient` で識別子付き購読を制限 |
| mTLS ポリシー | ⚠️ | 任意のクライアント証明書要求、検証はプラットフォーム既定 |

## クラスタ

| 機能 | 状態 | 補足 |
| --- | --- | --- |
| Gossip メンバーシップ | ✅ | heartbeat、seed 発見、suspect/dead |
| 署名付きノード通信 | ✅ | HMAC-SHA256、5 分のタイムスタンプ窓 |
| ノード間ルーティング | ✅ | 一致フィルタを広告したノードにのみ転送 |
| Retained レプリケーション | ✅ | 元のタイムスタンプ、last-write-wins、削除の墓標 |
| メッセージ重複排除 | ✅ | 有界の既視キャッシュ |
| ループ防止 | ✅ | リモート公開は再転送しない |
| グローバル共有サブスクリプション | ✅ | メッセージごとに共有グループへ 1 ノードを選択 |
| 再接続時のセッション引き継ぎ | ✅ | `CleanStart=false` で前のノードからオフラインキューと未完了の受信 QoS 2 ごと取得 |
| セッションレプリカの永続化 | ✅ | 任意のファイルストアでクラスタ全体の再起動にも耐える |
| ノード間 QoS 保証 | ❌ | 転送はベストエフォート HTTP |
| 再起動なしのクラスタ鍵ローテーション | ❌ | 導入ごとに 1 つの共有鍵 |
| 大規模フィルタ集合のルーティング | ⚠️ | heartbeat ごとに全量、上限 10,000 |

## 運用と管理

| 機能 | 状態 | 補足 |
| --- | --- | --- |
| REST 管理 API | ✅ | クライアント、購読、retained、公開、クラスタ、ログ、プラグイン、設定 |
| Vue 3 ダッシュボード | ✅ | 英語/中国語、ダーク/ライト、ライブポーリング、プラグインとログ画面 |
| MQTT デバッガー | ✅ | ブラウザーから WebSocket：3.1.1 / 5.0、QoS 0–2、MQTT 5 プロパティ、購読、パケットトレース、ログ出力 |
| プラグインのホットリロード | ✅ | `POST /api/v1/plugins/reload` が設定を読み直し、ディレクトリを再走査して認証と認可を差し替え |
| プラグインのライフサイクル | ✅ | `IPluginLifecycle` がアンロード前に `Initialize` と `Dispose` を受け取る |
| Prometheus メトリクス | ✅ | `/metrics`、カウンター、ゲージ、ヒストグラム |
| JSON 統計 | ✅ | 60 秒の公開系列、破棄理由、レイテンシヒストグラム |
| ヘルス/レディネス | ✅ | `/healthz`、`/readyz` |
| 構造化ログ | ✅ | stdout、レベル設定可。任意の JSON で `clientId`、`nodeId`、`messageId` スコープ |
| OpenTelemetry トレース | ✅ | OTLP/HTTP JSON 出力、サンプリング可、既定で無効 |
| CLI | ✅ | `pub`、`sub`、`request`、`bench`、`hash-password` |
| Docker イメージ | ✅ | マルチアーキ、非 root、ヘルスチェック |
| Compose 単体/3 ノード | ✅ | `docker-compose.yml`、`deploy/compose` |
| Kustomize マニフェスト | ✅ | StatefulSet、PDB、HPA、Ingress、NetworkPolicy |
| Helm チャート | ✅ | プローブ、オートスケール、Ingress、既存シークレット |
| 永続ストレージ | ✅ | retained ジャーナル、セッションスナップショット、セッションレプリカ |
| 分散トレーシング | ❌ | ロードマップ |

## 検証

上記の主張はリポジトリのテストと CI で検証しています：

| チェック | 場所 |
| --- | --- |
| パケット往復と不正入力 | `tests/NextMqtt.Core.Tests` |
| トピック一致と retained トライ | `tests/NextMqtt.Core.Tests` |
| セッション、QoS、キュー、ACL、認証、クラスタルーティング | `tests/NextMqtt.Broker.Tests` |
| 実 TCP の CONNECT/SUBSCRIBE/PUBLISH/QoS | `tests/NextMqtt.Server.Tests` |
| ダッシュボードの型検査と本番ビルド | CI `Dashboard` ジョブ |
| ドキュメントビルド | CI `Documentation` ジョブ |
| Helm lint/render と Kustomize render | CI `Kubernetes manifests and Helm chart` ジョブ |
| コンテナビルド + ヘルス/ログインのスモーク | CI `Container image` ジョブ |
| CodeQL | `codeql.yml` |

現在 **219 テスト**（Core 63、Broker 113、Server 43）が通過しています。

## 拡張性

NextMQTT はプロセス内の拡張インターフェースとプラグインホストの両方を提供します。
プラグインは `plugin.json` マニフェストから契約バージョン 1 の回収可能なコンテキストへ
読み込まれます。存在しないアセンブリや異なる契約バージョンを指すマニフェストは
スキップされます。

| 拡張ポイント | インターフェース | 用途 |
| --- | --- | --- |
| クライアント認証 | `IClientAuthenticator` | ユーザー名/パスワードと API キー検証の置換・拡張 |
| トピック認可 | `ITopicAuthorizer` | クライアント単位で pub/sub を許可・拒否 |
| クラスタルーティング | `IClusterRouter` | HTTP 転送方式の置換 |
| プラグインのライフサイクル | `IPluginLifecycle` | ロードコンテキストのアンロード前にリソースを解放 |

インターフェースは DI から解決されるため、実装を直接組み込むこともできます。
プラグインは再ビルドを避けるディスク上の手段です：`Plugins:Authenticator` と
`Plugins:Authorizer` が有効化する型を指定し、`POST /api/v1/plugins/reload` が
再起動なしで反映します。プロセス外の連携にはバージョン付き REST API（`/api/v1`）と
クラスタエンドポイント（`/internal/cluster`）を使います。

## 既知の制限

- 送信 `inflight` の確認状態はノード間で移行しません。これらのメッセージはキュー、
  レプリカ、スナップショットから再送され、二重に届くことがあります。PUBREL を待つ
  受信 QoS 2 の公開はセッションと一緒に移行します。
- レプリカの新しさは `Cluster:SessionReplicaSeconds` に依存します。
  `Storage:Replicas:Mode=File` がない場合、全ノードの再起動で失われます。
- クラスタ転送はベストエフォートです。共有サブスクリプションはノード間で調整します。
- ノード間の順序保証も exactly-once もありません。
- プロセス内の拡張はソース変更と再ビルドが必要です。プラグインホストが実行時の
  代替手段です。
- 既定の設定は開発向けです。ブローカーを公開する前に必ず強化してください。
