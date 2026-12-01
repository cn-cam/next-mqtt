# ADR 0008: 2 つ目のレビュー済み依存を持つ RabbitMQ ブリッジ

- ステータス: 承認済み
- 日付: 2026-11-25

## 背景

ADR 0007 は Kafka ブリッジ用に `Confluent.Kafka` を承認しました。運用担当者は RabbitMQ も使っており、MQTT トピックを topic exchange に流したいと考えています。AMQP 0-9-1（フレーム、チャネル、exchange 宣言、publisher confirm、ハートビート）を手書きするのは、NATS のテキストプロトコルよりはるかに誤りやすくなります。

## 決定

1. `RabbitMQ.Client` 7.3.0（`Apache-2.0 OR MPL-2.0`）を追加します。プロジェクトは **Apache-2.0** として採用し、リポジトリのライセンスと一致するため追加義務はありません。
2. ブリッジは NATS と Kafka と同じ形にします：トピックフィルター、有界キュー、バックグラウンドワーカー、クラスタでは起点ノードのみ転送。
3. メッセージは durable な `topic` exchange に `BasicProperties.Persistent = true` かつ **publisher confirm 有効**で publish し、RabbitMQ が受け付けた後だけ転送済みに数えます。
4. Broker 不在でも起動をブロックしません。ワーカーは 2 秒ごとに再試行し、再接続時に exchange を再宣言します。
5. Kafka と RabbitMQ は同時に有効化でき、どちらも任意で独立しています。

## 影響

ランタイム NuGet 依存が 2 つになり、どちらも NOTICE と `docs/legal/third-party-licenses.md` に記録します。ルーティングキーは NATS と同じ（`/` → `.`、安全でない文字 → `_`）で、1 つのモデルで全ブリッジを理解できます。RabbitMQ 再起動時は durable exchange と persistent message でキュー内データが残りますが、キューバインディングは利用者が管理します。

## フォローアップ

1. パッケージとライセンス行を追加する。
2. `Integrations:Rabbit` を文書化する。
3. 実ブローカーで必要時に確認できるよう、保護されたスモークテスト（`NEXTMQTT_RABBIT_URL`）を維持する。
