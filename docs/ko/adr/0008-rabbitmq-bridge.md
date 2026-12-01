# ADR 0008: 두 번째 검토된 의존성이 있는 RabbitMQ 브리지

- 상태: 승인됨
- 날짜: 2026-11-25

## 배경

ADR 0007은 Kafka 브리지용으로 `Confluent.Kafka`를 승인했습니다. 운영자는 RabbitMQ도 사용하며 MQTT 토픽을 topic exchange로 보내고 싶어 합니다. AMQP 0-9-1(프레임, 채널, exchange 선언, publisher confirm, 하트비트)을 직접 작성하는 것은 NATS 텍스트 프로토콜보다 훨씬 오류가 나기 쉽습니다.

## 결정

1. `RabbitMQ.Client` 7.3.0(`Apache-2.0 OR MPL-2.0`)을 추가합니다. 프로젝트는 **Apache-2.0**으로 사용하며 저장소 라이선스와 같아 추가 의무가 없습니다.
2. 브리지는 NATS, Kafka와 같은 형태를 따릅니다: 토픽 필터, 유계 큐, 백그라운드 워커, 클러스터에서는 원본 노드만 전달.
3. 메시지는 durable `topic` exchange에 `BasicProperties.Persistent = true`와 **publisher confirm 활성화**로 발행하며 RabbitMQ가 수락한 뒤에만 전달로 집계합니다.
4. 브로커가 없어도 시작을 막지 않습니다. 워커는 2초마다 재시도하고 재연결 시 exchange를 다시 선언합니다.
5. Kafka와 RabbitMQ는 함께 켤 수 있고 둘 다 선택 사항이며 독립적입니다.

## 영향

런타임 NuGet 의존성이 두 개가 되며 둘 다 NOTICE와 `docs/legal/third-party-licenses.md`에 기록합니다. 라우팅 키는 NATS와 같아(`/` → `.`, 안전하지 않은 문자 → `_`) 하나의 모델로 모든 브리지를 이해할 수 있습니다. RabbitMQ 재시작 시 durable exchange와 persistent 메시지로 큐 데이터가 남지만 큐 바인딩은 소비자가 관리합니다.

## 후속

1. 패키지와 라이선스 행을 추가합니다.
2. `Integrations:Rabbit`을 문서화합니다.
3. 실제 브로커로 필요할 때 확인할 수 있도록 보호된 스모크 테스트(`NEXTMQTT_RABBIT_URL`)를 유지합니다.
