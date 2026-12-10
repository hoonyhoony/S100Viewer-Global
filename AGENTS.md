# S100Viewer-Global 개발 지침

이 저장소는 NEXORA 공개 C ABI를 사용하는 별도 Windows x64 C# WPF 지구본 앱이다. 사용자와의 소통과 저장소 개발 문서는 한국어로 작성한다.

- 지구본, 카메라, S-101 연동 작업에는 [.agents/skills/s100viewer-global-development/SKILL.md](.agents/skills/s100viewer-global-development/SKILL.md)를 읽는다.
- 구현과 빌드 산출물은 이 프로젝트 안에 둔다. NEXORA, S100Viewer, M-TRIS는 동작과 API를 확인할 때 읽기 전용으로 다룬다.
- 빌드 출력과 시험·배포 검증은 표준 `Debug`와 `Release` 폴더(`bin\Debug`, `bin\Release`)만 사용한다. `bin\` 아래에 별도 `*-Preview` 폴더나 임시 테스트 폴더를 생성하지 않고, 정식 `Release`/`Debug` 빌드 산출물로 직접 테스트한다.
- 기존 `NEXORA.dll`의 공개 API를 사용한다. 이 프로젝트 작업으로 SDK 소스·헤더·빌드·원본 바이너리를 수정해서는 안 된다. 공개 API에 없는 기능은 제한을 기록한다.
- SDK 런타임과 ENC 입력은 실행 시 로컬 경로로 전달한다. Permit, 키, 보호 해도 원본은 저장소와 로그에 넣지 않는다.
- 빌드와 지구본 실행 방법, 현재 구현 범위는 [README.md](README.md)에서 확인한다.
- [로드맵](docs/S100Viewer-Global-Roadmap.ko.md)과 [1단계 작업지시서](docs/S100Viewer-Global-Work-Order.ko.md)에 다음 구현 범위와 시험 기준을 둔다.
