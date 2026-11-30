# 데모 환경

프로덕션 배포 없이 NextMQTT를 사용해 보기 위한 단일 노드의 권한이 제한된 인스턴스입니다.
익명 클라이언트는 `demo/#`만 사용할 수 있고, 대시보드에는 관리자 비밀번호가 필요하며,
저장소는 메모리 전용이므로 컨테이너를 다시 만들면 모든 데이터가 사라집니다.

## GitHub Codespaces

[저장소를 Codespace에서 열기](https://codespaces.new/cn-cam/next-mqtt).
Devcontainer가 첫 부팅 시 `deploy/demo/docker-compose.yml`을 빌드하고 실행합니다.

- 대시보드: 전달 포트 8080, 사용자 `admin`, 비밀번호 `nextmqtt-demo`.
- MQTT over WebSocket: 포트 8083, 경로 `/mqtt`.
- MQTT over TCP: 포트 1883, Codespace 터미널 안에서만 접근할 수 있습니다.

Codespace 외부에서 연결하려면 Ports 탭에서 8083의 전달 주소를 복사해
`wss://<주소>/mqtt`를 사용합니다. Codespaces 포트는 기본적으로 비공개입니다. 공개해도
되는 데모일 때만 public으로 바꾸십시오.

## 실행 내용

| 포트 | 용도 |
| --- | --- |
| 1883 | MQTT over TCP, Codespace 또는 Docker 네트워크 내부 전용 |
| 8080 | 대시보드와 관리 API |
| 8083 | MQTT over WebSocket, 경로 `/mqtt` |

익명 접근은 ACL과 속도 제한으로 제한됩니다.

- 발행과 구독은 `demo/#`만 가능하며 나머지는 거부됩니다.
- IP당 초당 CONNECT 10회, 버스트 20.
- 클라이언트당 초당 PUBLISH 20건, 버스트 40.
- 최대 패킷 64 KiB, 세션당 대기 메시지 200건.

## 사용해 보기

대시보드를 열고 Debugger 페이지에서 임의의 클라이언트 ID로 `wss://<주소>/mqtt`에
연결합니다. `demo/#`를 구독한 뒤 `demo/hello`로 발행합니다.

Codespace 터미널에서는 NextMQTT CLI도 사용할 수 있습니다.

```bash
curl -L -o nextmqtt.tar.gz \
  https://github.com/cn-cam/next-mqtt/releases/latest/download/nextmqtt-linux-x64.tar.gz
tar -xzf nextmqtt.tar.gz -C .
./cli/nextmqtt sub --host 127.0.0.1 --topic 'demo/#' --qos 1
./cli/nextmqtt pub --host 127.0.0.1 --topic demo/hello --message hi --qos 1
```

## 공개 데모

브로커 포트를 공개하지 않고 MQTT over WebSocket만 노출하려면 공개용 오버라이드를
사용합니다. Caddy가 TLS를 종료하고 `/mqtt`를 WebSocket 리스너로 전달합니다. 대시보드는
호스트 루프백에 남아 SSH 터널로 접근합니다.

```bash
DEMO_HOST=demo.example.com \
NEXTMQTT_ADMIN_PASSWORD='<strong-password>' \
docker compose -f deploy/demo/docker-compose.yml \
               -f deploy/demo/docker-compose.public.yml up -d
```

호스트 방화벽에서는 80/443(과 SSH)만 허용합니다. 대시보드는 호스트의
`http://127.0.0.1:8080`에서 열 수 있으며, 예를 들어
`ssh -L 8080:127.0.0.1:8080 user@host`를 사용합니다.

## 보안 참고

- 데모는 프로덕션용으로 강화되지 않았습니다. 메모리 저장, 익명 접근, 공개된 기본
  비밀번호를 사용합니다.
- 외부에 노출하기 전에 `NEXTMQTT_ADMIN_PASSWORD`를 변경하십시오. 공개용 오버라이드는
  이 변수가 없으면 시작하지 않습니다.
- 포트 8080을 공개하지 마십시오. 관리 API는 클라이언트를 끊고 브로커 상태를 바꿀 수
  있습니다.
- Codespaces 포트는 가시성을 바꾸기 전까지 비공개입니다.
