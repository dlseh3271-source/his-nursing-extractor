# HIS Nursing Extractor

> 현재 main 소스는 v0.2.7이며 `release/`의 배포 EXE는 마지막 Windows 빌드인 v0.2.5이다. v0.2.7은 Windows에서 빌드 및 회귀 테스트를 실행한 뒤 배포 파일을 갱신해야 한다.

BESTCare 2.0에 현재 선택된 환자의 간호일지를 지정한 작성 날짜 범위로 추려 XLSX에 저장하는 Windows 프로그램입니다.

1. HIS에서 환자의 간호일지를 열고 필요한 날짜를 모두 포함하도록 HIS 조회 기간을 설정합니다.
2. `HIS Nursing Extractor.exe`를 더블클릭하고 화면에 표시된 등록번호를 앞자리 0까지 입력합니다. **HIS 연결 확인**으로 일치 여부를 확인할 수 있습니다.
3. 시작일·종료일과 병원 승인 로컬 폴더를 선택한 뒤 **현재 환자 추출**을 누릅니다. 하루만 필요하면 두 날짜를 같게 지정합니다.
4. 선택한 폴더 아래 실행별 하위 폴더에서 `간호일지.xlsx`를 엽니다. XLSX와 장문 TXT는 같은 폴더에 둡니다.

프로그램은 열린 HIS 목록에서 양 끝 날짜를 포함해 추출합니다. 작성 날짜를 읽을 수 없는 항목은 건수로 표시합니다. 현재 조회 목록에 없었던 일지는 HIS에서 조회 기간을 넓힌 뒤 다시 추출해야 합니다.

v0.2.6 소스부터 EXE를 시작하면 Windows UAC 관리자 권한 승인 창이 표시됩니다. 병원이 허용한 관리자 권한으로만 승인하며 보안 정책을 변경하지 않습니다. 기존 배포 EXE에는 새 매니페스트가 아직 반영되지 않았습니다.

실행에는 Windows와 .NET Framework 4.8이 필요합니다. 개발용 `scripts/build.ps1`은 GUI EXE를 빌드하고 합성 데이터 테스트를 실행합니다.

다른 Windows PC에서는 비공개 저장소에 로그인해 [최신 EXE](release/HIS%20Nursing%20Extractor.exe)를 받거나, 저장소를 내려받은 뒤 `release/HIS Nursing Extractor.exe`를 엽니다. 새 배포본을 준비할 때는 `scripts/build.ps1 -PrepareRelease`를 사용합니다.

[개발 명세](PROJECT_SPEC.md) · [진행 현황](PROGRESS.md) · [테스트 결과](TEST_RESULTS.md) · [변경 이력](CHANGELOG.md)
