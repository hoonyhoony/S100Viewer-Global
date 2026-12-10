# S100Viewer-Global 3단계 구현 및 검증 보고서

## 실행 경로 및 런타임

- **솔루션**: `S100Viewer-Global.sln` (`PlatformTarget=x64`, `.NET 8.0-windows`)
- **실행 파일**:
  - Release: `src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe`
  - Debug: `src\S100Viewer.Global.App\bin\Debug\net8.0-windows\S100Viewer.Global.App.exe`
- **배치된 NEXORA 런타임** (`runtime\nexora\win-x64\`):
  - `NEXORA.dll`: `0.3.0-dev` (ABI `1`, SHA-256: `F21ADE4AC1B0F6C4C53FE3655EA7BDAC70067F76C9B1BD4445372D714BACEA33`)
  - `lua51.dll`: SHA-256: `8CB9306943CEB0819C65E089937537345C7AED2255D7460BD84ACA8B281DA976`
  - `zlib1.dll`: SHA-256: `23A0A1CE77EB05D883E3245E35861D652193BCE3D2B01D4E7B2D5CA6A8F007F6`

## 1. 영상 독립 프로세스 계측 비교 (`--bench-texture`)

| 항목 | `5,400 × 2,700` | `21,600 × 10,800` |
|---|---|---|
| 원시 32-bit 픽셀 추정 (`W×H×4`) | `55.6 MiB` | `889.9 MiB` |
| JPEG 디코딩 시간 | `41.3 ms` | `381.3 ms` |
| 첫 프레임 표시 시간 | `367.9 ms` | `796.9 ms` |
| 첫 프레임 Working Set (Peak) | `156.5 MiB` (`171.9 MiB`) | `1,011.0 MiB` (`1,026.9 MiB`) |
| 단일 셀 로드 직후 Working Set (Peak) | `201.4 MiB` (`218.9 MiB`) | `1,067.5 MiB` (`1,085.3 MiB`) |
| 팬·줌 20회 반복 후 Working Set (Peak) | `233.7 MiB` (`258.7 MiB`) | `1,080.2 MiB` (`1,118.8 MiB`) |

- `BitmapCacheOption.OnLoad` + `Freeze()` 적용으로 팬·줌 반복 시 JPEG 재디코딩이나 메모리 누적 없이 피크 `1,118.8 MiB` 내에서 안정 유지되어, 21,600px 단일 고해상도 자산을 기본 영상으로 유지했다.

## 2. 로컬 다중 셀(Exchange Set) 구현

- **설정 및 모드 전환** ([MainWindow.xaml](../../src/S100Viewer.Global.App/MainWindow.xaml), [MainWindow.xaml.cs](../../src/S100Viewer.Global.App/MainWindow.xaml.cs)):
  - `S101_data_root`와 선택적 `S101_update_data_root`를 폴더 또는 `CATALOG.XML` 경로로 해석한다.
  - 단일 셀(`S101_chart`)과 다중 셀(`S101_data_root`)이 모두 있으면 상단 `모드: 단일 셀` / `모드: 다중 셀(Exchange)` 버튼으로 전환하고 상태바에 현재 모드를 표시한다.
- **Interop 및 최종 커밋 기준** ([NexoraNative.cs](../../src/S100Viewer.Global.NexoraInterop/NexoraNative.cs), [NexoraChartSession.cs](../../src/S100Viewer.Global.NexoraInterop/NexoraChartSession.cs)):
  - `nxSelectS101Cells`, `nxLoadExchangeScene` (`NxExchangeSceneOptions` 128B, `NxSceneReport` 24B, `NxS101CellInfo` 416B), `nxGetSceneInfo`, `nxQueryLoadedChartObjects`를 전용 STA 소유 스레드에서 호출한다.
  - `nxQueryLoadedChartObjects`는 최종 커밋된 장면만 조회하며 `NX_ERROR_SCENE_LIMIT(16)` 도달 시 무자료로 오인하지 않고 상한 안내를 표시한다.
- **가시 해역 계산 및 경합 제어** ([GlobeScene.cs](../../src/S100Viewer.Global.App/GlobeScene.cs), [MainWindow.xaml.cs](../../src/S100Viewer.Global.App/MainWindow.xaml.cs)):
  - 뷰포트 `9×9` 격자 지표 교차로 가시 범위를 구해 네 모서리가 우주여도 중앙 지구를 포착한다. 날짜변경선(`±180°`)과 극지(`±89.9°`)는 `NxGeoBounds` 계약(`west <= east`)에 맞게 클램프하고 진단을 표시한다.
  - 선택 범위 여유(`+20%`) 및 축척 구간 재사용, `180 ms` 디바운스, `CancellationToken`·`_sceneGeneration`·`_pendingExchangeReload` 병합으로 빠른 이동 시 오래된 결과를 폐기한다.
  - 부표 선택은 `(dataset_id, source_feature_id, part, point)`를 모두 표시·대조해 다른 셀의 동일 RCID 혼동을 방지한다.

## 3. 다중 셀 검증 결과 (`--smoke-stage3`, 미국 로컬 카탈로그)

- **사용 자료**: Base `S101_ROOT_US\CATALOG.XML` (Update 미지정 `0건`, FC·PC `2.0.0`)
- **Area A (Hatteras, `-75.40°, 35.12°, 1.06R, 0°`)**:
  - 첫 유효 표시 시간 `3,687.7 ms`, 피크 메모리 `1,358.9 MB`
  - 로드된 셀(6개): `101US2EC02M`, `101US2EC03M`, `101US2ATLOC`, `101US3DE01M`, `101US3SC10M`, `101US5NC51M`
  - 객체 수: 전체 `1,564`개 (해안선 `249`, 부표 `28`)
  - 부표 선택 + 측심점 일치: `Cape Lookout Lighted Buoy 14 [LateralBuoy] · urn:mrn:iho:s101:US00:101US2EC02M #2181 [p0:0]`, 관측 수심 `29.2m` (`3,639.4m`, 출처 `101US2ATLOC`)
- **Area B (New York, `-74.02°, 40.68°, 1.06R, 45°` 기울임)**:
  - 로드된 셀(6개): `101US2EC03M`, `101US2EC04M`, `101US2ATLPC`, `101US2ATLPD`, `101US3NY01M`, `101US3EC09M`
  - 객체 수: 전체 `1,851`개 (해안선·부표 `24`개)
- **경계·경합·오류 복구**:
  - 광역 개요(`3.6R`): `다중 셀 대기(광역 개요)` 표시 및 ENC 레이어 비움
  - 무자료 해역(`-40.0°, 25.0°`): `nxSelectS101Cells` `NotFound` 처리 → `해당 해역에 S-101 셀 없음 (지구본만 표시)`
  - 날짜변경선(`179.9°, 52.0°` → `W=174.57, E=180.00`) 및 극지(`0.0°, 89.0°` → `S=85.60, N=89.90`) 안전 클램프 확인
  - 빠른 `A → B → A` 이동 후 최종 커밋 셀이 Area A와 정확히 일치함을 확인
  - 잘못된 카탈로그 경로 오류 시 `이전 유효 장면 유지` 후 정상 카탈로그 재시도 복구 성공

## 테스트 명령 및 화면 캡처

```powershell
dotnet build .\S100Viewer-Global.sln -c Debug
dotnet build .\S100Viewer-Global.sln -c Release
# Debug·Release 모두 --smoke, --smoke-s101, --smoke-stage2, --smoke-stage3 ExitCode=0 통과
```

- Area A (Hatteras 다중 셀): [stage3-area-a-hatteras.png](captures/stage3/stage3-area-a-hatteras.png)
- Area B (New York 45° 기울임 다중 셀): [stage3-area-b-newyork-tilt45.png](captures/stage3/stage3-area-b-newyork-tilt45.png)
- 광역 개요(`3.6R`): [stage3-global-overview.png](captures/stage3/stage3-global-overview.png)
- 무자료 해역(`-40.0°, 25.0°`): [stage3-open-ocean.png](captures/stage3/stage3-open-ocean.png)

## 확인하지 못한 항목

- 실제 사용자 마우스 드래그/휠/리사이즈/150% 물리 디스플레이 환경 및 물리적 네트워크 차단 상태의 수동 GUI 실행은 자동 스모크(`--smoke-stage3`, `--bench-texture`)로 대체 검증했다.
- Update Exchange Set(`S101_update_data_root`) 적용 건수 검증, 보호 S-101, 전체 PC/Lua 심벌 표현, S-102/104/111은 후속 단계 범위다.
