# S100Viewer-Global 1단계 작업지시서

## 이번 작업의 완료 상태

`C:\Projects\[Private]\S100Viewer-Global`에서 새 앱을 실행해 비보호 S-101 단일 셀을 연다. 기존 NASA 영상 지구본 위에 **그 셀의 실제 해안선과 부표**가 표시되고, 확대·회전 시 같은 해역에 붙어 움직여야 한다. 코드 경로와 검증 로그로 시연 결과를 재현할 수 있어야 한다.

**작업 경계**  
`AGENTS.md`, `.agents/skills/s100viewer-global-development/SKILL.md`, [로드맵](S100Viewer-Global-Roadmap.ko.md)을 읽는다. 기존 NEXORA SDK 소스, 헤더, 빌드 설정, 바이너리와 S100Viewer·M-TRIS를 수정하지 않는다. 로컬 복사된 SDK 및 공개 C ABI만 사용한다. 외부 네트워크 호출·온라인 지도·원격 서버는 추가하지 않는다. 이번에는 비보호 단일 셀, 해안선과 대표 부표, SDK 진단과 표시 확인을 구현한다. 기울이기, 일반 객체 클릭, 수심 숫자, 자동 다중 셀·S-102 이상과 보호 자료는 후속 단계다.

## 시작 자료

| 항목 | 위치 |
|---|---|
| 실행 DLL | 이 프로젝트의 `runtime/nexora/win-x64/` 및 빌드가 복사한 EXE 옆 `runtime/nexora/win-x64/` |
| ABI 계약 | `C:\Projects\[Private]\NEXORA\NEXORA\include\nexora.h` |
| 객체 JSON 계약 | `C:\Projects\[Private]\NEXORA\docs\NEXORA-Chart-Safety-Query.ko.md` |
| 비보호 시험 셀 후보 | `C:\Projects\[Private]\NEXORA\NEXORA\data\S101\S101_ROOT_US\S-101\DATASET_FILES\101US3SC10M\101US3SC10M.000` |
| FC | SDK의 `data/FC/101_Feature_Catalogue/S-101/CATALOGUES/101_Feature_Catalogue_2.0.0.xml` |
| PC | SDK의 `data/PC/101_Portrayal_Catalogue/S-101/CATALOGUES/101_Portrayal_Catalogue_2.0.0/PortrayalCatalog/portrayal_catalogue.xml` |

샘플 후보의 해안선과 부표가 실제로 반환되는지 먼저 확인한다. 한 객체 유형이 없다면 동일 범위의 다른 비보호 셀을 골라 실제 사용한 셀 ID와 경위를 기록한다. 자료를 소스에 고정하거나 복제하지 않는다. 실행 파일 옆 `S100Viewer-Global.settings`의 `[S101]`에 FC·PC·단일 셀 경로를 넣고 기존 `GlobalSettings.S101`을 사용한다. 사용자에게 입력 UI를 제공하는 경우에도 두 번째 설정 형식이나 중복 파서를 만들지 않는다.

## 구현 순서

1. **Interop 최소 경로를 구현한다.** 이미 있는 `NexoraRuntime`의 로컬 DLL 로딩과 ABI 확인을 재사용한다. `nxCreateContext`, `nxOpenChart`, `nxQueryLoadedChartObjects`, `nxCloseChart`, `nxDestroyContext` 등 사용 API의 C ABI를 헤더와 대조한다. 함수 호출 규약, `struct_size`, 고정 폭 자료형, UTF-8, 오류 메시지 버퍼를 확인한다. DLL 핸들이 살아 있는 동안에만 함수 포인터를 호출하고 Context는 생성 스레드에서 닫고 파괴한다.
2. **작은 실제 장면을 먼저 연다.** 설정에서 FC·PC·셀 세 경로를 받아 SDK가 실제 셀을 열게 한다. 보호 플래그가 켜져 있으면 이 단계에서 지원하지 않는 입력으로 알린다. 전 지구 조회 대신 대상 셀 또는 작은 해역을 조회한다. 크기 질의 후 버퍼를 할당하고, 실패·상한·필요 크기 변동을 반환 코드로 처리한다. 조회 결과에서 지원 형상과 `unavailable`·`nonspatial`을 구분한다.
3. **WPF 지구본에 ENC 레이어를 추가한다.** 영상에 사용한 경위도→3D 위치 계산을 지도 객체에도 공유한다. 해안선은 곡면을 따라 그리고 부표는 해당 좌표에 표시한다. 같은 지표를 두 번 그릴 때 깊이 충돌로 깜빡이지 않고 구 뒤쪽의 객체가 앞쪽으로 새어 보이지 않는지 확인한다. 셀·원본 객체 ID와 속성을 관리 모델에 유지한다. 화면 스타일은 첫 단계의 단순 표현으로 명시한다.
4. **화면에서 확인할 수 있게 한다.** 사용한 셀과 표시한 객체 수, 잘못된 경로·SDK 로드 실패·빈 객체 결과를 구별해 상태를 보여준다. 원본 자료가 잘못되었을 때 다음 정상 Open이 성공해야 한다. 새 장면이 실패하면 이미 표시 중인 장면을 어떻게 처리했는지 기록한다. 현 단계에서 큰 SDK 호출이 UI를 막으면 소유 스레드 경계를 유지한 작업자 배치를 검토한다.

## 검증 및 제출

| 검증 | 판정 기준 |
|---|---|
| Debug·Release x64 | 솔루션 빌드 성공, EXE 옆에 배치된 세 DLL의 SHA-256과 로드된 NEXORA 경로 확인 |
| 오프라인 | 네트워크 차단 상태에서 첫 실행 후 NASA 배경과 로컬 S-101 열기 성공 |
| 실해도 일치 | 해안선과 부표의 원본 좌표·객체 ID를 로그로 대조하고, 평면 기준 화면과 3D 캡처에 같은 해역·객체가 표시됨을 확인 |
| 카메라 | 회전·확대로 해안선과 부표가 표면에 고정되고, 뒷면 객체가 비치지 않음 |
| 실패 및 회복 | 잘못된 셀 또는 FC/PC 경로 안내, 정상 입력 재시도와 종료 성공 |
| 외부 프로젝트 보존 | NEXORA·S100Viewer·M-TRIS에 변경 사항이 생기지 않음 |

이 폴더 아래에 실행 경로, 변경 목록, 사용한 데이터셋 ID와 자료 판본, 테스트 명령·결과, 화면 캡처, 확인하지 못한 항목을 제출한다. 다른 프로젝트의 배포 폴더에는 복사하지 않는다. 실제 ENC가 그려지지 않았거나 원본 위치를 확인하지 못했다면 완료로 보고하지 않는다.
