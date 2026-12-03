# REST API

관리 API는 `Server:Http:Port`(기본 8080)의 `/api/v1`에서 제공됩니다. 대시보드도
같은 엔드포인트를 사용합니다. **System → API console** 페이지에서 로그인한 세션으로
아래 모든 엔드포인트를 호출할 수 있습니다.

## 인증

공개 엔드포인트:

- `GET /healthz`, `GET /readyz`
- `GET /api/v1/health`, `GET /api/v1/ready`, `GET /api/v1/version`
- `POST /api/v1/auth/login`
- `Admin:MetricsRequireAuth=false`일 때 `GET /metrics`

나머지는 다음 중 하나가 필요합니다:

```http
Authorization: Bearer <token>
```

```http
X-API-Key: <api-key>
```

토큰은 로그인으로 발급되며 `Admin:TokenLifetimeMinutes`에 따라 만료됩니다. API
키는 SHA-256 다이제스트로 대조합니다.

### 로그인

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

### 오류

오류 형식은 고정입니다:

```json
{ "code": "unauthorized", "message": "A valid bearer token or API key is required." }
```

| 상태 | 의미 |
| --- | --- |
| 400 | 요청 본문 또는 토픽이 잘못됨 |
| 401 | 토큰 또는 API 키가 없거나 유효하지 않음 |
| 404 | 리소스 없음 |
| 409 | 이미 처리된 클러스터 메시지 |
| 413 | 요청 본문이 너무 큼 |
| 500 | 처리되지 않은 서버 오류 |

## 엔드포인트

| 메서드 | 경로 | 설명 |
| --- | --- | --- |
| GET | `/api/v1/health` | 버전과 생존 상태 |
| GET | `/api/v1/ready` | 준비 상태와 세션 수 |
| GET | `/api/v1/version` | 제품, 런타임, 환경 |
| POST | `/api/v1/auth/login` | 대시보드 토큰 발급 |
| GET | `/api/v1/auth/me` | 현재 주체 |
| GET | `/api/v1/stats` | 카운터와 60초 발행 계열 |
| GET | `/api/v1/clients` | 페이지 단위 클라이언트/세션 |
| GET | `/api/v1/clients/{clientId}` | 단일 클라이언트 |
| DELETE | `/api/v1/clients/{clientId}` | 클라이언트 연결 끊기 |
| GET | `/api/v1/subscriptions` | 페이지 단위 구독 |
| GET | `/api/v1/retained` | 페이지 단위 retained 메시지 |
| DELETE | `/api/v1/retained?topic=...` | retained 메시지 삭제 |
| POST | `/api/v1/publish` | Broker를 통해 발행 |
| GET | `/api/v1/cluster` | 멤버십 스냅숏 |
| GET | `/api/v1/logs` | 최근 로그, 레벨과 문자열로 필터 |
| GET | `/api/v1/plugins` | 로드된 플러그인과 활성 훅 |
| POST | `/api/v1/plugins/reload` | 디렉터리를 다시 검색하고 훅 교체 |
| GET | `/api/v1/users` | MQTT 사용자 이름/비밀번호 계정 목록 |
| POST | `/api/v1/users` | MQTT 계정 생성 |
| PUT | `/api/v1/users/{username}` | MQTT 계정 수정 |
| DELETE | `/api/v1/users/{username}` | MQTT 계정 삭제 |
| GET | `/api/v1/acl` | 기본 정책과 순서가 있는 ACL 규칙 조회 |
| PUT | `/api/v1/acl` | 기본 정책과 순서가 있는 ACL 규칙 교체 |
| GET | `/api/v1/config` | 적용 중인 안전 설정 |
| GET | `/metrics` | Prometheus 형식 |

### 로그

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

`level`은 `trace`, `debug`, `information`/`info`, `warning`/`warn`, `error`,
`critical`/`fatal`을 받습니다. 항목은 유계 메모리 링에 보관되므로 `total`이
`capacity`보다 클 수 있습니다.

### 플러그인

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

`POST /api/v1/plugins/reload`는 구성의 `Plugins` 구역을 다시 읽고 새 호스트를 엄격
모드로 로드합니다. 매니페스트, 계약 버전, 어셈블리, 초기화 중 하나라도 실패하면 새
호스트를 버리고 이전 호스트와 훅을 유지하며, `failedReloads`와 `lastError`로 이유를
반환합니다. 성공하면 인증기와 인가기를 교체한 뒤 이전 호스트를 폐기하고 언로드합니다.
디스크에서 사라진 플러그인은 다음 성공한 리로드에서 내장 구현으로 돌아가며, 처리 중인
요청은 이전 인스턴스에서 완료됩니다.

`IPluginLifecycle`을 구현한 플러그인은 생성 후 `Initialize(PluginContext)`를, 로드
컨텍스트 언로드 전에 `Dispose()`를 받으므로 파일, 스레드, 소켓을 확실히 해제할 수
있습니다. 두 콜백은 `LifecycleTimeoutSeconds`로 제한되며, 시간 초과한 플러그인은
거부되고 컨텍스트가 해제됩니다. 다만 동기 콜백은 강제 중단할 수 없습니다. 시작 시
`Initialize`가 예외를 던진 플러그인은 건너뛰고 로그를 남기며, 리로드 시에는 해당 리로드
전체를 실패시킵니다.

### 사용자

사용자 API는 MQTT 사용자 이름/비밀번호 계정을 관리합니다. TCP, WebSocket, TLS가 같은
계정을 사용합니다. 대시보드의 **시스템 → 사용자** 페이지도 같은 API를 호출합니다.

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

계정을 만들려면 8자 이상의 비밀번호가 필요합니다.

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

`PUT /api/v1/users/{username}`은 비밀번호, 역할, 슈퍼사용자, 활성 상태를 수정합니다.
생략한 필드는 그대로 유지되고 빈 비밀번호는 현재 값을 유지합니다. 사용자 이름은
대소문자를 구분하며 변경할 수 없고 슬래시도 포함할 수 없습니다. 계정을 삭제해도 이미
연결된 세션은 끊기지
않지만 해당 계정의 새 로그인은 실패합니다.

계정은 `Storage:Users:Path`(기본 `data/users.json`)에 저장되고 인증기가 CONNECT마다
읽으므로 재시작 없이 적용됩니다. 비밀번호 해시는 반환하지 않습니다. 클러스터에서는
변경을 처리한 노드가 서명된 클러스터 경로로 전체 계정을 온라인 피어에 전송합니다.

### ACL

ACL 엔드포인트는 내장 인가자가 사용하는 발행·구독 규칙을 관리합니다. 대시보드의
**시스템 → ACL** 페이지도 같은 API를 호출합니다.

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

`PUT /api/v1/acl`은 문서 전체를 한 번에 교체하여 순서를 결정적으로 유지합니다:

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

규칙은 위에서 아래로 평가되며 첫 번째 일치 규칙이 적용됩니다. 모두 일치하지 않으면 기본
정책을 사용합니다. `effect`는 `allow` 또는 `deny`, `action`은 `publish`, `subscribe`,
`both`이며 토픽에는 `${username}`과 `${clientid}`를 사용할 수 있습니다. 사용자 이름과
클라이언트 ID는 `*`와 `?` glob을 지원하고 최대 1,000개 규칙을 허용합니다.

ID glob `*`는 익명 클라이언트에도 일치합니다. 규칙을 교체하면 기존 구독을 다시 검사하고
더 이상 허용되지 않는 구독을 제거합니다.

문서는 `Storage:Acl:Path`(기본 `data/acl.json`)에 저장되고 인가자는 검사할 때마다 최신
스냅숏을 읽으므로 재시작 없이 적용됩니다. 클러스터에서는 변경을 처리한 노드가 서명된
경로로 전체 규칙을 온라인 피어에 전송합니다. 사용자 플러그인 인가자가 로드되어 있는
동안에는 플러그인이 우선하며, 언로드 후 내장 규칙이 다시 적용됩니다.

### 클라이언트 목록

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

검색은 클라이언트 ID, 사용자 이름, 원격 주소와 일치합니다. 페이지 크기는 1–200으로
제한됩니다.

### 클라이언트 연결 끊기

```bash
curl -X DELETE http://localhost:8080/api/v1/clients/device-1 \
  -H "Authorization: Bearer $TOKEN"
```

찾으면 `204`, 없으면 `404`를 반환합니다.

### 구독

```http
GET /api/v1/subscriptions?search=sensors&page=1&pageSize=100
```

각 항목은 `clientId`, `filter`, `sharedGroup`, `qos`, `noLocal`,
`retainAsPublished`, `retainHandling`, `identifier`를 포함합니다.

### retained 메시지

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

쿼리 매개변수로 삭제합니다(토픽에 `/`가 있으므로 인코딩 필요):

```bash
curl -X DELETE "http://localhost:8080/api/v1/retained?topic=sensors%2Fdemo" \
  -H "Authorization: Bearer $TOKEN"
```

### 발행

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

- `encoding`은 `plain`(UTF-8) 또는 `base64`입니다.
- `qos`는 0, 1, 2 중 하나여야 합니다.
- `retain`은 마지막 값으로 저장합니다.
- 관리용 발행이므로 클라이언트 ACL 규칙이 적용되지 않습니다.

### 클러스터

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

### 통계

`stats`에는 단조 카운터, 게이지, `messagesPerSecond`(1초 버킷 60개의 배열)가
들어 있습니다. `collectedAt`은 서버 타임스탬프입니다. `droppedByReason`은 폐기를
안정적인 레이블로 나누고, `deliveryLatency`와 `authenticationLatency`는 히스토그램
스냅숏(경계, 누적 개수, 개수, 합계)입니다. 세션 인수, 복제본 복구, 복제본 전송
카운터도 포함됩니다.

## 클러스터 내부 API

아래는 노드 간 전용이며 `X-NextMQTT-Timestamp`와 `X-NextMQTT-Signature`
(`timestamp.body`에 대한 16진 HMAC-SHA256)로 서명됩니다:

- `POST /internal/cluster/heartbeat`
- `POST /internal/cluster/publish`
- `POST /internal/cluster/leave`
- `POST /internal/cluster/retained`
- `POST /internal/cluster/session/claim`

관리자 토큰 인증 대상이 아니므로 에지에서 차단해야 합니다.
