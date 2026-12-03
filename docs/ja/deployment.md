# デプロイ

NextMQTT はマルチアーキテクチャのコンテナイメージ、Kustomize マニフェスト、Helm
チャートとして提供されます。同じイメージが単体ノードにもクラスタメンバーにもなり、
クラスタリングは設定だけで有効になります。

::: warning 既定はメモリ内
retained、セッション、キューはストレージを設定しない限りメモリ内にあります。
状態を残す必要があるロールアウトの前に、retained ジャーナル、セッションスナップショット、
レプリカのファイルストアを有効にしてください。inflight の QoS ハンドシェイクは常に
クライアントが再送します。
:::

## 構成の選択

| 構成 | Docker Compose | Kubernetes | 備考 |
| --- | --- | --- | --- |
| 単体ノード | リポジトリ直下の `docker-compose.yml` | Helm：`replicaCount=1`、`cluster.enabled=false`、`autoscaling.enabled=false`、`podDisruptionBudget.enabled=false` | 最も簡単。フェイルオーバーなし |
| 3 ノードクラスタ | `deploy/compose/docker-compose.cluster.yml` | Kustomize または Helm `replicaCount=3` | セッションレプリカとクロスノードルーティング |

Kafka と RabbitMQ はどちらの構成でも任意で、同時に使えます。環境変数と Helm 値は
[連携](#連携)を参照してください。

## コンテナイメージ

```bash
docker pull ghcr.io/cn-cam/next-mqtt:latest
```

利用できるタグ：

- `latest` — `main` の最新安定ビルド
- `0.36.0`、`0.35` — リリースタグ
- `sha-<commit>` — 不変のコミットビルド

プラットフォーム：`linux/amd64`、`linux/arm64`。

### ローカルビルド

```bash
docker build -f deploy/docker/Dockerfile -t nextmqtt:local .
```

ビルドは Vue ダッシュボードをコンパイルし、.NET サーバーを発行し、バンドルを
`wwwroot` にコピーして、UID 10001 で実行します。

### 実行

```bash
docker run -d --name nextmqtt \
  -p 1883:1883 \
  -p 8080:8080 \
  -p 8083:8083 \
  -e NEXTMQTT_ADMIN_PASSWORD='change-me-now' \
  -e NEXTMQTT_ALLOW_ANONYMOUS=false \
  ghcr.io/cn-cam/next-mqtt:latest
```

イメージには `/healthz` を叩く `HEALTHCHECK` が含まれます。

| ポート | 用途 |
| --- | --- |
| 1883 | MQTT TCP |
| 8883 | MQTT TLS（`Server:Tls` で有効化） |
| 8080 | API、ダッシュボード、メトリクス |
| 8083 | MQTT WebSocket |
| 8084 | HTTPS/WSS（`Server:Http:CertificatePath` で有効化） |

MQTT TLS とダッシュボード HTTPS は、証明書と `Server:Tls` / `Server:Http` の設定が
入るまで無効です。環境変数とマウントは [TLS](/ja/tls) を参照してください。

## Docker Compose

### 単体ノード

```bash
cp .env.example .env
# NEXTMQTT_ADMIN_PASSWORD と NEXTMQTT_ADMIN_TOKEN_SECRET を編集
docker compose up -d --no-build
docker compose logs -f nextmqtt
```

Compose ファイルに `build:` はありません。`--no-build` で取得済みイメージだけを使います。
`NEXTMQTT_VERSION` は `latest` か、取得したタグに合わせてください。

### 3 ノードクラスタ

```bash
cd deploy/compose
cp .env.example .env
# パスワード、トークンシークレット、NEXTMQTT_CLUSTER_SECRET を編集
docker compose -f docker-compose.cluster.yml up -d --no-build
```

`NEXTMQTT_CLUSTER_SECRET` は全ノードで同じ値にし、16 文字以上にしてください。

クラスタ用 Compose はダッシュボードを **8080–8082**、HTTPS を **8086–8088** に
公開します（コンテナ内は 8084 のまま）。node-a は
`https://<証明書の名前>:8086/` で開きます。8084 はコンテナネットワーク内でのみ
到達できます。ホストポートの一覧は `deploy/compose/README.md` を参照してください。

ダッシュボードと REST API は**ノードローカル**です。各ノードは自分のセッションだけを
表示し、`NEXTMQTT_ADMIN_TOKEN_SECRET` が全ノードで同じ場合にだけトークンがクラスタ
全体で受け付けられます。単一の公開入口が必要な場合は dashboard override を追加します：

```bash
cd deploy/compose
docker compose -f docker-compose.cluster.yml \
               -f docker-compose.dashboard.yml up -d --no-build
```

**8443** で TLS を終端し、`ip_hash` で node-a/b/c に転送するため、ブラウザーは 1 つの
ノードに固定されます。本番ではスティッキーセッション付きの ingress かロードバランサーを
使い、8086–8088 は非公開にしてください。

メンバーシップを確認します：

```bash
curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' > /tmp/login.json

TOKEN=$(jq -r .token /tmp/login.json)
curl -s http://localhost:8080/api/v1/cluster -H "Authorization: Bearer $TOKEN" | jq .
```

`localhost:1883` で公開し、`localhost:1884` で購読するとルーティングを確認できます。

## Kubernetes（Kustomize）

マニフェストは 3 つの StatefulSet レプリカ、ピア発見用の headless サービス、MQTT と
ダッシュボードのサービス、Ingress、PodDisruptionBudget、HPA、NetworkPolicy を作成
します。

```bash
# 1. 名前空間とシークレットは自分で作る（同梱の Secret は適用しない）
kubectl create namespace nextmqtt

kubectl -n nextmqtt create secret generic nextmqtt-secrets \
  --from-literal=admin-password='change-me-now' \
  --from-literal=token-secret="$(openssl rand -base64 32)" \
  --from-literal=cluster-secret="$(openssl rand -base64 32)"

# 2. 同梱の secret.yaml を削除するか無視してから適用
kubectl apply -k deploy/kubernetes
```

同梱の `secret.yaml` をそのまま適用する場合は、先に値を変更してください。あれは
テンプレートであり、使える資格情報ではありません。

```bash
kubectl -n nextmqtt get pods,svc
kubectl -n nextmqtt port-forward svc/nextmqtt-http 8080:8080
# http://localhost:8080 を開く
```

既定の Ingress ホストは `nextmqtt.example.com` です。
`deploy/kubernetes/ingress.yaml` を編集するか Helm の値を使ってください。

### 作成されるもの

| リソース | 用途 |
| --- | --- |
| `StatefulSet/nextmqtt` | 安定した DNS 名を持つ 3 つのブローカー Pod |
| `Service/nextmqtt-headless` | ピア発見とクラスタアドレス |
| `Service/nextmqtt-mqtt` | MQTT TCP/TLS/WS、LoadBalancer |
| `Service/nextmqtt-http` | Ingress 背後のダッシュボード/API |
| `ConfigMap/nextmqtt-config` | 秘密でない設定 |
| `Secret/nextmqtt-secrets` | 管理者、トークン、クラスタ、任意の RabbitMQ パスワード |
| `Ingress` | ダッシュボードと WebSocket のルーティング |
| `PodDisruptionBudget` | 障害時も最低 2 ノードを維持 |
| `HorizontalPodAutoscaler` | CPU 70% で 3〜9 Pod |
| `NetworkPolicy` | MQTT/HTTP ポートを許可 |
| `ServiceAccount` | API トークンをマウントしない |

クラスタメンバーのアドレスは Pod DNS から導出されます：

```text
http://nextmqtt-0.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-1.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
http://nextmqtt-2.nextmqtt-headless.nextmqtt.svc.cluster.local:8080
```

## Kubernetes（Helm）

```bash
helm install nextmqtt deploy/helm/next-mqtt \
  --namespace nextmqtt --create-namespace \
  --set admin.password='change-me-now' \
  --set admin.tokenSecret="$(openssl rand -base64 32)" \
  --set cluster.secret="$(openssl rand -base64 32)" \
  --set ingress.enabled=true \
  --set ingress.host=mqtt.example.com
```

よく使う上書き：

| 値 | 既定 | 説明 |
| --- | --- | --- |
| `replicaCount` | `3` | 初期クラスタサイズ |
| `image.tag` | Chart の appVersion | イメージタグ |
| `auth.allowAnonymous` | `true` | 本番では無効化 |
| `acl.defaultPolicy` | `Allow` | 本番では `Deny` |
| `cluster.enabled` | `true` | クラスタリングの切り替え |
| `mqtt.type` | `LoadBalancer` | MQTT のサービス種別 |
| `ingress.enabled` | `false` | ダッシュボードを公開 |
| `autoscaling.enabled` | `true` | HPA を有効化 |
| `podDisruptionBudget.enabled` | `true` | 2 ノードを維持 |
| `existingSecret` | `""` | 3 つのキーを持つ自前のシークレット |

`existingSecret` を設定しない限り、Helm は `admin-password`、`token-secret`、
`cluster-secret` を持つシークレットを作成します。RabbitMQ を有効にする場合は
`rabbitmq-password` キーも必要です。

単体ノードの Kubernetes では同じチャートを使い、クラスタ用のスケール設定を無効にします：

```bash
helm install nextmqtt deploy/helm/next-mqtt \
  --namespace nextmqtt --create-namespace \
  --set replicaCount=1 \
  --set cluster.enabled=false \
  --set autoscaling.enabled=false \
  --set podDisruptionBudget.enabled=false \
  --set admin.password='change-me-now' \
  --set admin.tokenSecret="$(openssl rand -base64 32)"
```

### アップグレード

```bash
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set image.tag=0.36.0
```

ファイルストアをマウントしレプリカが新しい状態であれば、ローリング再起動でも永続
セッションは残ります。ない場合はメモリ内のセッションが失われます。ノードを 1 台ずつ
ドレインし、クライアントが再接続することを確認してください。

## 連携

Kafka と RabbitMQ は送信側のブリッジで、MQTT 配信を置き換えません。同時に動かせます。
元の公開を受け付けたノードだけが転送するため、クラスタで重複しません。フィルター、
プレフィックス、トピック変換は[設定](/ja/configuration#連携)を参照してください。

### Compose

単体ノードと 3 ノードの Compose は同じ変数を使います。Compose ファイルと同じ
ディレクトリの `.env` に書きます。

| ブリッジ | 変数 | 既定 |
| --- | --- | --- |
| Kafka | `NEXTMQTT_KAFKA_ENABLED` | `false` |
| Kafka | `NEXTMQTT_KAFKA_BOOTSTRAP` | `127.0.0.1:9092` |
| Kafka | `NEXTMQTT_KAFKA_PREFIX` | `mqtt.` |
| Kafka | `NEXTMQTT_KAFKA_FILTER` | `#` |
| RabbitMQ | `NEXTMQTT_RABBIT_ENABLED` | `false` |
| RabbitMQ | `NEXTMQTT_RABBIT_HOST` | `127.0.0.1` |
| RabbitMQ | `NEXTMQTT_RABBIT_PORT` | `5672` |
| RabbitMQ | `NEXTMQTT_RABBIT_USER` | `guest` |
| RabbitMQ | `NEXTMQTT_RABBIT_PASSWORD` | `guest` |
| RabbitMQ | `NEXTMQTT_RABBIT_EXCHANGE` | `nextmqtt` |
| RabbitMQ | `NEXTMQTT_RABBIT_FILTER` | `#` |

コンテナ内の `127.0.0.1` はコンテナ自身です。Docker ホスト上のブローカーには
`host.docker.internal`、同じ Compose プロジェクト内ならサービス名を使います。

### Helm

| 値 | 既定 | 説明 |
| --- | --- | --- |
| `integrations.kafka.enabled` | `false` | Kafka ブリッジを有効化 |
| `integrations.kafka.bootstrapServers` | `""` | Kafka bootstrap サーバー |
| `integrations.kafka.topicPrefix` | `mqtt.` | トピックプレフィックス |
| `integrations.kafka.filter` | `#` | 転送する MQTT フィルター |
| `integrations.rabbitmq.enabled` | `false` | RabbitMQ ブリッジを有効化 |
| `integrations.rabbitmq.hostName` | `""` | RabbitMQ ホスト |
| `integrations.rabbitmq.port` | `5672` | AMQP ポート |
| `integrations.rabbitmq.username` | `guest` | RabbitMQ ユーザー |
| `integrations.rabbitmq.password` | `guest` | Chart の Secret に保存 |
| `integrations.rabbitmq.exchange` | `nextmqtt` | 永続 topic exchange |
| `integrations.rabbitmq.filter` | `#` | 転送する MQTT フィルター |

```bash
# Kafka のみ
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092

# RabbitMQ のみ
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'

# 両方
helm upgrade nextmqtt deploy/helm/next-mqtt -n nextmqtt --reuse-values \
  --set integrations.kafka.enabled=true \
  --set integrations.kafka.bootstrapServers=kafka:9092 \
  --set integrations.rabbitmq.enabled=true \
  --set integrations.rabbitmq.hostName=rabbitmq \
  --set integrations.rabbitmq.password='<password>'
```

`existingSecret` を使う場合は、その Secret に `rabbitmq-password` を追加し、コマンド
ラインにパスワードを書かないでください。

### Kustomize

`deploy/kubernetes/configmap.yaml` を編集します：

```yaml
NEXTMQTT_INTEGRATIONS__KAFKA__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__KAFKA__BOOTSTRAPSERVERS: "kafka.default.svc:9092"
NEXTMQTT_INTEGRATIONS__RABBIT__ENABLED: "true"
NEXTMQTT_INTEGRATIONS__RABBIT__HOSTNAME: "rabbitmq.default.svc"
```

RabbitMQ のパスワードは `nextmqtt-secrets` の `rabbitmq-password` キーから取得します。
StatefulSet では任意キーなので、Kafka だけ有効でも起動できます。

### 組み合わせ

| Kafka | RabbitMQ | 設定 |
| --- | --- | --- |
| 無効 | 無効 | 両方の `*_ENABLED` を `false` のまま |
| 有効 | 無効 | Kafka の bootstrap を設定し、RabbitMQ は無効のまま |
| 無効 | 有効 | RabbitMQ のホスト、ユーザー、パスワードを設定し、Kafka は無効のまま |
| 有効 | 有効 | 両方を設定。フィルターは独立して評価 |

ブリッジ接続に失敗しても警告を記録するだけで、MQTT 公開はブロックされません。

## 本番チェックリスト

- [ ] `NEXTMQTT_ALLOW_ANONYMOUS=false`
- [ ] `Acl:DefaultPolicy=Deny` と明示的なルール
- [ ] 強力な `NEXTMQTT_ADMIN_PASSWORD`
- [ ] 全ノードで共有する固定の `NEXTMQTT_ADMIN_TOKEN_SECRET`
- [ ] 16 文字以上の一意な `Cluster:Secret`
- [ ] MQTT の TLS とダッシュボードの HTTPS
- [ ] Ingress を信頼できるネットワークか SSO の背後に制限
- [ ] NetworkPolicy で `/internal/cluster/*` をクライアントから遮断
- [ ] `Storage:Retained:Mode=File`、`Storage:Session:Mode=File`、
      `Storage:Replicas:Mode=File` を永続ボリューム上に置く
- [ ] トラフィックに合わせたリソースと HPA
- [ ] 監視が `/metrics` を収集し、破棄と認証失敗をアラート
- [ ] 設定と秘密情報のバックアップ

## 検証

```bash
# API
curl -fsS http://localhost:8080/healthz

# MQTT 往復
dotnet run --project src/NextMqtt.Cli -- sub --topic smoke/# --count 1 &
dotnet run --project src/NextMqtt.Cli -- pub --topic smoke/test --message ok

# クラスタ
curl -fsS http://localhost:8080/api/v1/cluster -H "Authorization: Bearer $TOKEN"
```

## アンインストール

```bash
helm uninstall nextmqtt -n nextmqtt
# または
kubectl delete -k deploy/kubernetes
kubectl delete namespace nextmqtt
```
