# ADR 0007: 클라이언트 의존성이 있는 Kafka 브리지

- 상태: 승인됨
- 날짜: 2026-11-25

## 배경

ADR 0001은 런타임 NuGet 패키지에 ADR과 라이선스 검토를 요구합니다. NATS 브리지는 텍스트 명령 프로토콜이라 의존성이 필요 없었습니다. Kafka는 버전 협상, 메타데이터 검색, 배치, 압축이 있는 바이너리 프로토콜이며 프로듀서를 직접 정확히 구현하는 것은 몇 주의 작업과 유지 부담입니다.

## 결정

1. `Confluent.Kafka`(Apache-2.0)를 유일한 런타임 NuGet 의존성으로 추가하고 `NextMqtt.Broker`의 Kafka 브리지에서만 사용합니다.
2. 브리지는 기존 통합 형태를 따릅니다: 토픽 필터, 유계 큐, 단일 백그라운드 프로듀서, 클러스터에서는 원본 노드만 전달, webhook/NATS와 같은 카운터와 로그.
3. 설정은 `Integrations:Kafka`(`BootstrapServers`, `TopicPrefix`, `Filter`, `MaxQueue`, `ClientId`, `LingerMs`, `Compression`)에 둡니다.
4. `Enabled`가 false이거나 클라이언트가 클러스터에 닿지 못해도 Broker는 시작하고 브리지가 백그라운드에서 재시도합니다.
5. 이미지 크기는 약 3 MB 늘어납니다. 허용 범위로 `docs/legal/third-party-licenses.md`에 기록합니다.

## 영향

"런타임 의존성 없음"은 "Kafka 브리지에 검토된 의존성 하나"로 바뀌며 NOTICE와 라이선스 목록에 올려야 합니다. 브리지는 선택 사항이라 켜지 않으면 이미지 크기 외 비용이 없습니다. Kafka 프로토콜 업그레이드는 클라이언트 라이브러리에 맡기고, 의존성이 유지되지 않으면 Broker 코어를 건드리지 않고 브리지를 제거할 수 있습니다.

## 후속

1. 패키지와 라이선스 표 항목을 추가합니다.
2. NATS와 같은 점/밑줄 규칙으로 MQTT 토픽을 Kafka 토픽에 매핑하는 프로듀서를 구현합니다.
3. `NEXTMQTT_KAFKA_BOOTSTRAP`로 보호되는 통합 테스트와 설정·토픽 매핑 단위 테스트를 추가합니다.
