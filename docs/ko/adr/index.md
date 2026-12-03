# 아키텍처 결정

| ADR | 결정 |
| --- | --- |
| [0001](0001-modular-monolith.md) | 모듈형 모놀리스, 런타임 NuGet 의존성 없음 |
| [0002](0002-cluster-transport.md) | 서명 HTTP gossip, 합의 저장소 없음 |
| [0003](0003-in-memory-state.md) | 0.1은 메모리 상태 |
| [0004](0004-dashboard-stack.md) | Vue 3, UI 프레임워크 없음 |
| [0005](0005-extension-interfaces.md) | 확장 인터페이스, 플러그인 ABI 없음 |
| [0006](0006-extension-host.md) | 자사 확장 호스트 |
| [0007](0007-kafka-bridge.md) | Kafka 브리지, 검토된 클라이언트 의존성 하나 |
| [0008](0008-rabbitmq-bridge.md) | RabbitMQ 브리지, 검토된 두 번째 의존성 |
| [0009](0009-integration-client-dependencies.md) | 통합 클라이언트는 고정 패키지로 유지, 소스 내장 안 함 |
| [0010](0010-otlp-traces.md) | 추적 SDK 없는 OTLP 추적과 JSON 로그 |
| [0011](0011-consistency.md) | 일관성과 실패 의미 |
| [0012](0012-storage-format-versioning.md) | 모든 디스크 형식에 버전 부여 |
| [0013](0013-plugin-reload.md) | 플러그인 원자적 리로드와 제한된 수명 콜백 |
| [0014](0014-dashboard-managed-users.md) | 대시보드 관리 계정과 파일 사용자 저장소 |
| [0015](0015-dashboard-managed-acl.md) | 대시보드 관리 ACL과 라이브 스냅숏 |

영어 ADR이 기준입니다. 각 ADR 요약은 같은 구조를 유지합니다.
