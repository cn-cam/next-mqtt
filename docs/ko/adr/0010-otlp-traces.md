# ADR 0010: 추적 SDK 없는 OTLP 추적과 JSON 로그

- 상태: 승인됨
- 날짜: 2026-11-30

## 배경

운영자는 CONNECT부터 라우팅, 로컬 전달, 클러스터 전달까지 메시지 하나를 추적해야 합니다. 감사 목록은 OpenTelemetry 추적, `clientId`, `nodeId`, `messageId`로 상관된 구조화 로그, 플러그인 수명 시간을 요구합니다. 저장소 규칙은 런타임 프로젝트가 서드파티 NuGet을 추가하기 전에 ADR을 요구합니다(ADR 0001). OpenTelemetry .NET SDK는 큰 의존성 트리와 자체 내보내기를 갖지만 Broker에 필요한 것은 세 가지뿐입니다: 부모/자식 링크와 표준 ID가 있는 스팬, 수집기로의 OTLP 내보내기, 샘플링 스위치와 배치 큐. `System.Diagnostics.ActivitySource`가 첫째를 제공하고 OTLP/HTTP JSON은 OpenTelemetry 명세의 안정된 부분입니다.

## 결정

내장 `ActivitySource`로 계측하고 OTLP/HTTP JSON을 `/v1/traces`로 POST하는 작은 배치 내보내기를 직접 제공합니다. OpenTelemetry SDK나 내보내기 패키지는 참조하지 않습니다. 추적은 기본적으로 꺼져 있고 `Tracing:Enabled`가 리스너를 등록합니다. 내보내기는 유계 큐를 쓰고 수집기가 느리면 스팬을 버리며 발행을 막지 않습니다. 컨텍스트는 클러스터 발행 메시지의 선택적 `traceParent`로 전파하고 trace id 기반 헤드 샘플링을 합니다. 구조화 로그는 `ILogger` 스코프와 내장 JSON 콘솔 포매터를 사용합니다.

## 영향

추적 SDK를 패치하거나 라이선스 검토할 필요가 없고 내보내기는 자체 테스트로 보호합니다. ASP.NET Core, HTTP 클라이언트, 런타임 라이브러리 자동 계측은 없고 Broker가 `BrokerTracing.Source`를 호출하는 곳에만 스팬이 생깁니다. OTLP/gRPC와 protobuf는 지원하지 않으며 수집기는 OTLP/HTTP JSON을 받아야 합니다. JSON은 protobuf보다 크지만 배치는 유계이고 역압 대신 폐기합니다. 나중에 전체 SDK가 필요하면 이음새는 내보내기입니다.

## 후속

1. Broker에 데이터베이스/클라이언트 호출이 생길 때만 계측을 추가합니다.
2. 내보내기 폐기 카운터를 `/metrics`에 노출합니다.
3. JSON 양이 문제가 되면 protobuf나 gRPC를 재검토합니다.
