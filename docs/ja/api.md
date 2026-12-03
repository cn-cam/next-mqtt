# REST API

管理 API は `Server:Http:Port`（既定 8080）の `/api/v1` で提供されます。
ダッシュボードも同じエンドポイントを使います。**System → API console** ページから、
サインイン中のセッションで以下の全エンドポイントを送信できます。

## 認証

公開エンドポイント：

- `GET /healthz`、`GET /readyz`
- `GET /api/v1/health`、`GET /api/v1/ready`、`GET /api/v1/version`
- `POST /api/v1/auth/login`
- `Admin:MetricsRequireAuth=false` のときの `GET /metrics`

それ以外は次のいずれかが必要です：

```http
Authorization: Bearer <token>
```

```http
X-API-Key: <api-key>
```

トークンはログインで発行され、`Admin:TokenLifetimeMinutes` に従って失効します。
API キーは SHA-256 ダイジェストで照合します。

### ログイン

```bash
TOKEN=$(curl -s http://localhost:8080/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"change-me-now"}' | jq -r .token)
```

```json
{
  "token": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-11-24T13:00:00Z",
  "username": "admin"
}
```

### エラー

エラーの形は固定です：

```json
{ "code": "unauthorized", "message": "A valid bearer token or API key is required." }
```

| ステータス | 意味 |
| --- | --- |
| 400 | リクエスト本文またはトピックが不正 |
| 401 | トークンまたは API キーがない/無効 |
| 404 | リソースが存在しない |
| 409 | クラスタメッセージが処理済み |
| 413 | リクエスト本文が大きすぎる |
| 500 | 未処理のサーバーエラー |

## エンドポイント

| メソッド | パス | 説明 |
| --- | --- | --- |
| GET | `/api/v1/health` | バージョンと稼働状態 |
| GET | `/api/v1/ready` | 準備状態とセッション数 |
| GET | `/api/v1/version` | 製品、ランタイム、環境 |
| POST | `/api/v1/auth/login` | ダッシュボードトークンの発行 |
| GET | `/api/v1/auth/me` | 現在のプリンシパル |
| GET | `/api/v1/stats` | カウンターと 60 秒の公開系列 |
| GET | `/api/v1/clients` | ページングされたクライアント/セッション |
| GET | `/api/v1/clients/{clientId}` | 単一クライアント |
| DELETE | `/api/v1/clients/{clientId}` | クライアントを切断 |
| GET | `/api/v1/subscriptions` | ページングされた購読 |
| GET | `/api/v1/retained` | ページングされた retained |
| DELETE | `/api/v1/retained?topic=...` | retained を削除 |
| POST | `/api/v1/publish` | Broker 経由で公開 |
| GET | `/api/v1/cluster` | メンバーシップのスナップショット |
| GET | `/api/v1/logs` | 最近のログ。レベルと文字列で絞り込み |
| GET | `/api/v1/plugins` | 読み込み済みプラグインと有効なフック |
| POST | `/api/v1/plugins/reload` | ディレクトリを再走査してフックを差し替え |
| GET | `/api/v1/users` | MQTT のユーザー名/パスワード口座を一覧 |
| POST | `/api/v1/users` | MQTT 口座を作成 |
| PUT | `/api/v1/users/{username}` | MQTT 口座を更新 |
| DELETE | `/api/v1/users/{username}` | MQTT 口座を削除 |
| GET | `/api/v1/acl` | 既定ポリシーと順序付き ACL ルールを取得 |
| PUT | `/api/v1/acl` | 既定ポリシーと順序付き ACL ルールを置換 |
| GET | `/api/v1/config` | 有効な安全設定 |
| GET | `/metrics` | Prometheus 形式 |

### ログ

```http
GET /api/v1/logs?level=Warning&search=cluster&limit=200
```

```json
{
  "entries": [
    {
      "timestamp": "2026-11-25T20:00:52.123+00:00",
      "level": "Warning",
      "category": "NextMqtt.Broker.Clustering.ClusterRouter",
      "message": "Cluster node node-b timed out and was removed",
      "exception": null
    }
  ],
  "total": 42,
  "capacity": 2000,
  "level": "Warning"
}
```

`level` は `trace`、`debug`、`information`/`info`、`warning`/`warn`、`error`、
`critical`/`fatal` を受け付けます。エントリは有界のメモリリングに保持されるため、
`total` が `capacity` を超えることがあります。

### プラグイン

```http
GET /api/v1/plugins
```

```json
{
  "enabled": true,
  "directory": "plugins",
  "contractVersion": 1,
  "authenticator": "ProbeAuth.DenyAllAuthenticator",
  "authorizer": null,
  "authenticatorLoaded": true,
  "authorizerLoaded": false,
  "instances": 1,
  "reloads": 0,
  "failedReloads": 0,
  "lastError": null,
  "plugins": [
    { "name": "probe-auth", "version": "1.0.0", "directory": "/app/plugins/probe-auth", "assembly": "ProbeAuth" }
  ]
}
```

`POST /api/v1/plugins/reload` は構成の `Plugins` セクションを読み直し、新しいホストを
厳格モードで読み込みます。マニフェスト、契約バージョン、アセンブリ、初期化のいずれかが
失敗すると新しいホストを破棄し、以前のホストとフックを維持したまま `failedReloads` と
`lastError` で理由を返します。成功時は認証器と認可器を差し替え、その後で旧ホストを破棄
してアンロードします。ディスクから消えたプラグインは次の成功したリロードで組み込み実装に
戻り、処理中のリクエストは旧インスタンスで完了します。

`IPluginLifecycle` を実装するプラグインは、構築後に `Initialize(PluginContext)`、
ロードコンテキストのアンロード前に `Dispose()` を受け取るため、ファイル、スレッド、
ソケットを確実に解放できます。両コールバックは `LifecycleTimeoutSeconds` で制限され、
タイムアウトしたプラグインは拒否してコンテキストを解放しますが、同期コールバックは強制
中断できません。起動時に `Initialize` が例外を投げたプラグインはログに残して飛ばし、
リロード時はその回のリロード全体を失敗させます。

### ユーザー

ユーザー API は MQTT のユーザー名/パスワード口座を管理します。TCP、WebSocket、TLS
は同じ口座を共有します。ダッシュボードの **システム → ユーザー** ページも同じ API を
使います。

```http
GET /api/v1/users
```

```json
[
  {
    "username": "device-1",
    "roles": ["devices"],
    "isSuperuser": false,
    "enabled": true,
    "createdAt": "2026-12-03T09:00:00+00:00",
    "updatedAt": "2026-12-03T09:00:00+00:00"
  }
]
```

口座の作成には 8 文字以上のパスワードが必要です。

```http
POST /api/v1/users
Content-Type: application/json

{
  "username": "device-1",
  "password": "a-long-password",
  "roles": ["devices"],
  "isSuperuser": false,
  "enabled": true
}
```

`PUT /api/v1/users/{username}` はパスワード、ロール、スーパーユーザー、有効状態を
更新します。省略したフィールドは変更されず、空のパスワードは現在の値を維持します。
ユーザー名は大文字小文字を区別し、変更できず、スラッシュも使えません。削除しても
確立済みのセッションは
切断されませんが、その口座での新規ログインは失敗します。

口座は `Storage:Users:Path`（既定 `data/users.json`）に保存され、認証器が CONNECT
のたびに読むため、再起動なしで反映されます。パスワードハッシュは返しません。クラスタ
では変更を処理したノードが署名付きクラスタ経路で全口座をオンラインピアへ送ります。

### ACL

ACL エンドポイントは組み込み認可器が使う公開・購読ルールを管理します。ダッシュボード
の **システム → ACL** ページも同じ API を使います。

```http
GET /api/v1/acl
```

```json
{
  "defaultPolicy": "deny",
  "rules": [
    {
      "effect": "allow",
      "action": "both",
      "topic": "devices/${clientid}/#",
      "username": "device-*"
    }
  ]
}
```

`PUT /api/v1/acl` はドキュメント全体を一度に置換し、順序を決定的に保ちます：

```http
PUT /api/v1/acl
Content-Type: application/json

{
  "defaultPolicy": "deny",
  "rules": [
    { "effect": "deny", "action": "publish", "topic": "audit/#" },
    { "effect": "allow", "action": "both", "topic": "devices/${username}/#" }
  ]
}
```

ルールは上から順に評価され、最初に一致したルールが適用されます。どれも一致しない場合は
既定ポリシーを使います。`effect` は `allow` または `deny`、`action` は `publish`、
`subscribe`、`both` で、トピックには `${username}` と `${clientid}` を使えます。
ユーザー名とクライアント ID は `*` と `?` の glob に対応し、最大 1,000 ルールです。

ID glob `*` は匿名クライアントにも一致します。ルールを置換すると既存の購読を再検査し、
許可されなくなった購読を削除します。

ドキュメントは `Storage:Acl:Path`（既定 `data/acl.json`）に保存され、認可器は検査の
たびに最新スナップショットを読みます。クラスタでは変更を処理したノードが署名付き経路で
全ルールをオンラインピアへ送ります。カスタムプラグイン認可器が読み込まれている間は
そちらが優先され、アンロード後に組み込みルールが再び有効になります。

### クライアント一覧

```http
GET /api/v1/clients?search=device&page=1&pageSize=50
```

```json
{
  "items": [
    {
      "clientId": "device-1",
      "username": "device-1",
      "protocolVersion": "5.0",
      "connected": true,
      "remoteAddress": "10.0.0.12:52133",
      "connectedAt": "2026-11-24T12:00:00Z",
      "lastSeen": "2026-11-24T12:00:30Z",
      "sessionExpiryInterval": 3600,
      "subscriptions": 4,
      "inflightMessages": 0,
      "queuedMessages": 0,
      "isSuperuser": false
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 50
}
```

検索はクライアント ID、ユーザー名、リモートアドレスに一致します。ページサイズは
1〜200 に丸められます。

### クライアントの切断

```bash
curl -X DELETE http://localhost:8080/api/v1/clients/device-1 \
  -H "Authorization: Bearer $TOKEN"
```

見つかれば `204`、なければ `404` を返します。

### 購読

```http
GET /api/v1/subscriptions?search=sensors&page=1&pageSize=100
```

各項目は `clientId`、`filter`、`sharedGroup`、`qos`、`noLocal`、
`retainAsPublished`、`retainHandling`、`identifier` を含みます。

### retained メッセージ

```http
GET /api/v1/retained?search=sensors&page=1&pageSize=100
```

```json
{
  "items": [
    { "topic": "sensors/demo", "payloadBytes": 4, "qoS": "AtLeastOnce", "storedAt": "..." }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

クエリパラメーターで削除します（トピックに `/` を含むためエンコードが必要）：

```bash
curl -X DELETE "http://localhost:8080/api/v1/retained?topic=sensors%2Fdemo" \
  -H "Authorization: Bearer $TOKEN"
```

### 公開

```bash
curl -X POST http://localhost:8080/api/v1/publish \
  -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{
    "topic": "devices/demo/command",
    "payload": "{\"action\":\"reboot\"}",
    "encoding": "plain",
    "qos": 1,
    "retain": false
  }'
```

```json
{ "topic": "devices/demo/command", "bytes": 18, "qos": 1, "retain": false }
```

- `encoding` は `plain`（UTF-8）または `base64`。
- `qos` は 0、1、2 のいずれか。
- `retain` は最後の値として保存します。
- 管理用の公開であり、クライアントの ACL ルールは適用されません。

### クラスタ

```json
{
  "nodeId": "node-a",
  "status": "clustered",
  "nodes": [
    {
      "nodeId": "node-a",
      "address": "http://node-a:8080",
      "status": "alive",
      "lastSeen": "2026-11-24T12:00:00Z",
      "isSelf": true
    }
  ]
}
```

### 統計

`stats` には単調カウンター、ゲージ、`messagesPerSecond`（1 秒ごとの 60 バケットの
配列）が含まれます。`collectedAt` はサーバーのタイムスタンプです。`droppedByReason`
は破棄を安定したラベルに分け、`deliveryLatency` と `authenticationLatency` は
ヒストグラムのスナップショット（境界、累計、件数、合計）です。セッション引き継ぎ、
レプリカ復元、レプリカ送信のカウンターも含まれます。

## クラスタ内部 API

以下はノード間専用で、`X-NextMQTT-Timestamp` と `X-NextMQTT-Signature`
（`timestamp.body` に対する 16 進 HMAC-SHA256）で署名されます：

- `POST /internal/cluster/heartbeat`
- `POST /internal/cluster/publish`
- `POST /internal/cluster/leave`
- `POST /internal/cluster/retained`
- `POST /internal/cluster/session/claim`

管理者トークンの認証対象外です。エッジで遮断してください。
