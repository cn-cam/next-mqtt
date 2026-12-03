# 서드파티 라이선스

핵심 Broker, 프로토콜 코덱, HTTP API는 .NET 10 플랫폼만 사용합니다. Kafka와 RabbitMQ 브리지는 검토된 선택적 런타임 의존성 두 개를 추가하며, 둘 다 끄면 Broker에 서드파티 NuGet 의존성이 없습니다.

## 빌드 및 테스트 도구

런타임에 배포하지 않습니다:

| 구성 요소 | 버전 | 라이선스 | 범위 |
| --- | --- | --- | --- |
| xunit | 2.9.x | Apache-2.0 | 테스트 전용 |
| xunit.runner.visualstudio | 3.1.x | Apache-2.0 | 테스트 전용 |
| Microsoft.NET.Test.Sdk | 18.x | MIT | 테스트 전용 |
| coverlet.collector | 10.x | MIT | 테스트 전용 |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.x | MIT | 테스트 전용 |
| dotnet-reportgenerator-globaltool | 5.6.x | Apache-2.0 | 커버리지 보고서 생성 |
| Vue | 3.5.x | MIT | 대시보드 |
| Vue Router | 4.x | MIT | 대시보드 |
| Pinia | 3.x | MIT | 대시보드 |
| Vite | 7.x | MIT | 대시보드 빌드 |
| VitePress | 1.6.x | MIT | 문서 사이트 |

## 런타임과 함께 배포

대시보드는 정적 번들입니다. 아래 서버 측 패키지는 Broker 프로세스가 로드하고, JavaScript 패키지는 번들에 컴파일됩니다.

| 구성 요소 | 버전 | 라이선스 | 용도 |
| --- | --- | --- | --- |
| Vue | 3.5.x | MIT | UI 프레임워크 |
| Vue Router | 4.x | MIT | 클라이언트 라우팅 |
| Pinia | 3.x | MIT | 세션과 UI 상태 |
| Confluent.Kafka | 2.6.x | Apache-2.0 | 선택적 Kafka 브리지의 서버 측 프로듀서(ADR 0007) |
| RabbitMQ.Client | 7.3.x | Apache-2.0(Apache-2.0 OR MPL-2.0에서 선택) | 선택적 RabbitMQ 브리지(ADR 0008) |
| mqtt (MQTT.js) | 5.16.x | MIT | 디버거가 쓰는 브라우저 MQTT 3.1.1 / 5.0 클라이언트 |
| mqtt-packet | 9.x | MIT | 패킷 인코딩과 디코딩 |
| readable-stream | 4.x | MIT | 스트림 구현 |
| ws | 8.x | MIT | WebSocket 전송(브라우저 빌드) |
| worker-timers | 8.x | MIT | 백그라운드 탭 스로틀에서도 동작하는 keep-alive 타이머 |
| buffer / process / events | 6.x / 0.11.x / 3.x | MIT | 브라우저 폴리필 |
| ieee754 | 1.2.x | BSD-3-Clause | `buffer`가 쓰는 숫자 헬퍼 |
| split2 | 4.x | ISC | 스트림 프레이밍 |
| lru-cache | 10.x | ISC | 클라이언트 캐시 |

`web/package-lock.json`의 나머지 전이 패키지는 MIT, ISC, BSD-2-Clause, BSD-3-Clause 또는 0BSD이며 모두 Apache-2.0과 호환됩니다. `typescript`(Apache-2.0)와 Vite 도구 체인은 빌드 시에만 실행되고 재배포되지 않습니다.

컨테이너 베이스 이미지(`mcr.microsoft.com/dotnet/...`, `node:...`, 사용 시 `nginx`)는 각 라이선스로 배포되며 이 저장소에 내장되지 않습니다.

의존성을 추가할 때 이 표를 갱신하고 Apache-2.0과 호환되는지 확인하십시오.
