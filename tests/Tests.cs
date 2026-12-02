using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace HisNursing
{
    internal static class Tests
    {
        private static int assertions;
        [STAThread]
        internal static int Main(string[] args)
        {
            try
            {
                if (args.SequenceEqual(new[] { "--gui-smoke" })) return GuiSmoke();
                if (args.SequenceEqual(new[] { "--his-probe" }))
                {
                    Console.WriteLine(System.Threading.Tasks.Task.Run((Func<string>)HisReader.Connection).GetAwaiter().GetResult());
                    return 0;
                }
                ParseNotes();
                VerifyDateRangeAndRegistration();
                ClassifyNotes();
                CompareShifts();
                WriteWorkbook();
                WriteComparisonWorkbook();
                Console.WriteLine("PASS {0} assertions", assertions);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        private static int GuiSmoke()
        {
            var app = new System.Windows.Application();
            var window = new MainWindow();
            var deadline = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            deadline.Tick += delegate { deadline.Stop(); app.Shutdown(2); };
            window.ContentRendered += delegate
            {
                deadline.Stop();
                Console.WriteLine("PASS WPF window ContentRendered");
                app.Shutdown(0);
            };
            deadline.Start();
            return app.Run(window);
        }

        private static void ParseNotes()
        {
            var note = NoteParser.Parse(new[] { "작성일: 2026-11-02", "작성시간: 6:59:30", "작성자: 가상간호사", "소속: 예시병동",
                "간호진단: 낙상 위험", "  GCS 4/T/4\r\n 원문  ", "Foley catheter 제거함." });
            Assert(note != null && note.Stamp == new DateTime(2026, 11, 2, 6, 59, 30), "separate date and time");
            Assert(note.Author == "가상간호사" && note.Unit == "예시병동", "author and unit");
            Assert(note.Body == "간호진단: 낙상 위험\n  GCS 4/T/4\r\n 원문  \nFoley catheter 제거함.", "preserve field content and whitespace");
            Assert(note.Regular, "fall-risk marker");
            Assert(Classifier.HasFallRiskDiagnosis("보행 도움 제공함. 낙상위험. 침상난간 올림."), "BESTCare standalone fall-risk diagnosis");
            Assert(Classifier.HasFallRiskDiagnosis("[간호진단]\n- 보행 불안정과 관련된 낙상 위험성.\n간호행위: 보행 보조함."),
                "structured nursing diagnosis on a separate line");
            Assert(!Classifier.HasFallRiskDiagnosis("간호진단: 급성통증. 간호사정: 낙상위험 점수 확인. 간호행위: 낙상위험 교육."), "assessment and education do not qualify");
            Assert(!Classifier.HasFallRiskDiagnosis("간호행위: 수혈을 시행함. 낙상위험 예방교육함."), "transfusion stays an event without a fall-risk diagnosis");
            Assert(!Classifier.HasFallRiskDiagnosis("간호행위: 예방교육함. 낙상위험."), "a standalone term inside an identified intervention is not a diagnosis");
            Assert(NoteParser.Parse(new[] { "2026.11.2. 22:30", "작성자", "부서", "PCA 유지 중" }) != null, "combined date and time");
            Assert(NoteParser.Parse(new[] { "2026-02-30 22:30", "가상", "가상병동", "기타" }) == null, "invalid calendar date");
            Assert(NoteParser.Parse(new[] { "2026-02-20 25:00", "가상", "가상병동", "기타" }) == null, "invalid time");
            Assert(NoteParser.Parse(new[] { "2026-02-20 05:00", "", "가상병동", "기타" }) == null, "missing author");
            var bestCare = NoteParser.Parse(new[] { "2026-02-20 05:00", "응급", "가상간호사", "예시병동", "예시 제목", "본문" });
            Assert(bestCare != null && bestCare.Author == "가상간호사" && bestCare.Unit == "예시병동" &&
                bestCare.Body == "예시 제목\n본문" && bestCare.ElementText.Contains("\n응급\n"), "BESTCare visit label does not shift author or body");
            var bestCareStaff = NoteParser.Parse(new[] { "2026-02-20 05:00", "응급", "수정", "예시구분",
                "가상작성자  [ X1234 / SICU ]", "원문 문장." });
            Assert(bestCareStaff != null && bestCareStaff.Author == "가상작성자" && bestCareStaff.Unit == "SICU" &&
                bestCareStaff.Body == "원문 문장." && bestCareStaff.ElementText.Contains("\n수정\n예시구분\n"),
                "read the person from the staff banner and preserve edit metadata in the UI text");
            Assert(NoteParser.Parse(new[] { "2026-02-20 05:00", "응급", "수정", "예시구분", "본문" }) == null,
                "do not guess a writer from an edit control or adjacent label");
            var namedDepartment = NoteParser.Parse(new[] { "2026-02-20 05:00", "입원", "등록",
                "가상작성자 [ X1000 / 예시병동 ]", "원문" });
            Assert(namedDepartment != null && namedDepartment.Author == "가상작성자" && namedDepartment.Unit == "예시병동",
                "a department in the staff banner stays separate from the writer");
            Assert(Classifier.Shift(new DateTime(2026, 1, 2, 0, 0, 0)) == 0, "midnight retains date and stays Night");
            Assert(Classifier.Shift(new DateTime(2026, 1, 2, 6, 59, 59)) == 0, "end of Night");
            Assert(Classifier.Shift(new DateTime(2026, 1, 2, 7, 0, 0)) == 1, "Day begins 07:00");
            Assert(Classifier.Shift(new DateTime(2026, 1, 2, 15, 0, 0)) == 2, "Evening begins 15:00");
            Assert(Classifier.Shift(new DateTime(2026, 1, 2, 22, 30, 0)) == 0, "Night begins 22:30");
        }

        private static void VerifyDateRangeAndRegistration()
        {
            var date = new DateTime(2026, 11, 2);
            var range = new CaptureOptions("00123456", date, date.AddDays(2));
            Assert(range.Includes(date) && range.Includes(date.AddDays(2).AddHours(23)), "both calendar days are inclusive");
            Assert(!range.Includes(date.AddTicks(-1)) && !range.Includes(date.AddDays(3)), "exclude outside the selected range");
            var single = new CaptureOptions("00123456", date, date);
            Assert(single.Includes(date.AddHours(23)) && !single.Includes(date.AddDays(1)), "equal dates select one calendar day");
            bool reversed = false;
            try { new CaptureOptions("00123456", date.AddDays(1), date); }
            catch (CaptureException) { reversed = true; }
            Assert(reversed, "reject a reversed period");
            Assert(HisReader.ReadRegistration("가상 환자 [ 예시 / 00123456 ]") == range.Patient, "registration retains leading zeroes");
            Assert(HisReader.ReadRegistration("2026년") == null, "reject unrelated title");
            Assert(HisReader.ReadRegistration("가상 환자 [ 예시 / 00123456 ] 추가 00012345") == null, "require the title's registration slot");
        }

        private static void ClassifyNotes()
        {
            string[] examples = { "신체보호대 손목 적용 중임.", "IV PCA 적용하지 않음.", "Pupil 3/3 mm, GCS 4/T/4.",
                "Ventilator FiO2 0.4, PEEP 5.", "Foley catheter 제거함.", "JP drain 유지 중.",
                "간호진단: 조직관류저하: 신장\nCRRT 예정", "E-tube ID 7.5, cuff pressure 22.",
                "간호사정: redness 있음", "PICC 삽입함.", "약물 투여 및 교육함." };
            for (int i = 0; i < examples.Length; i++)
                Assert(Classifier.Classify(examples[i]).All(c => c.Category == (i == 10 ? Classifier.OtherCategory : i)), "primary category " + (i + 1));
            Assert(Classifier.Classify("PCA 적용하지 않음").Single().State == "부정 표현", "negation");
            Assert(Classifier.Classify("Foley catheter 제거함").Single().State == "제거 표현", "removal");
            Assert(Classifier.Classify("JP drain 유지 중").Single().State == "유지 표현", "maintenance");
            Assert(Classifier.Classify("PCA 적용 예정").Single().State == "예정 표현", "planned");
            Assert(Classifier.Classify("피부손상위험").All(x => x.Category != 8), "risk title is not a skin finding");
            Assert(Classifier.Classify("간호사정: redness 있음 (부위: 예시A). erosion 있음 (부위: 예시B). 발적 없음.\n[간호행위] 드레싱 및 욕창 예방 교육.")
                .Where(x => x.Category == 8).Select(x => x.Text).SequenceEqual(new[] {
                    "redness 있음 (부위: 예시A).", "erosion 있음 (부위: 예시B)." }), "skin summary contains actual assessment findings and locations only");
            Assert(Classifier.Classify("피부손상위험. redness 있음, erosion 없음").Count(x => x.Category == 8) == 1,
                "negation is limited to its own skin finding");
            Assert(Classifier.Classify("기관내관유지중임 7").Single().Category == 7, "Korean ETT wording");
            foreach (string tube in new[] { "percutaneous drainage", "JP drain", "Hemovac" })
                Assert(Classifier.Classify(tube + " 유지 중").Single().Category == 5, "drain " + tube);
            Assert(Classifier.Classify("urine drainage").Single().Category == Classifier.OtherCategory, "generic drainage is not automatically a surgical drain");
            Assert(Classifier.Classify("급성통증. 무통주사 clamping 함.").Any(x => x.Category == 1 && x.Text.Contains("clamping")),
                "recorded pain-pump clamp");
            Assert(Classifier.Classify("간호사정: patient-controlled analgesia 유지 중. 간호행위: clamping 함.")
                .Count(x => x.Category == 1) == 2, "full English PCA term carries to the adjacent intervention");
            Assert(Classifier.Classify("간호진단: 급성통증\n간호행위: clamping 실시.").Any(x => x.Category == 1 && x.Review),
                "contextual clamping is retained and flagged");
            Assert(Classifier.Classify("급성통증. JP drain clamping 실시.").All(x => x.Category != 1), "drain clamping stays out of PCA");
            var catheter = Classifier.Classify("중심정맥관 유지중임 (종류: Lt. jugular). arterial line 유지 중 (위치: Rt. radial).").ToArray();
            Assert(catheter.Length == 2 && catheter.All(x => x.Category == 9 && x.State == "유지 표현") &&
                catheter[0].Text.Contains("Lt. jugular") && catheter[1].Text.Contains("Rt. radial"), "vascular lines keep laterality and insertion site");
            Assert(Classifier.Classify("중심정맥관 유지 중. 종류 Lt jugular. 부위 확인.").All(x => x.Category == 9),
                "catheter type and site can follow in separate fragments");
            Assert(Classifier.Classify("jugular 피부 확인.").All(x => x.Category != 9), "site alone does not imply a catheter");
            var medications = Classifier.Classify("처방에 의해 항생제를 투여함. 산소 공급 중 nebulizer 시행함 (약제: 예시). 수액 투여함.").ToArray();
            Assert(medications.Count(x => x.Category == Classifier.OtherCategory && x.MedicationAdministration) == 3 &&
                medications.Any(x => x.Category == 3), "antibiotic, nebulizer and fluids stay visible in Other alongside respiratory classification");
            Assert(Classifier.Classify("네뷸라이저 시행 예정. 산소 투여함. 항생제 투여하지 않음.").All(x => !x.MedicationAdministration),
                "scheduled or held medication and oxygen alone are not medication administrations");
            var skinEvidence = Classifier.Classify("간호사정: crust 생김 (부위: 예시A). 찰과상 보임 (부위: 예시B). 짓무름 관찰됨. 상처 없음. 욕창 예방. wound dressing 시행함.")
                .Where(x => x.Category == 8).Select(x => x.Text).ToArray();
            Assert(skinEvidence.Length == 3 && skinEvidence[0].Contains("예시A") && skinEvidence[1].Contains("예시B") &&
                skinEvidence[2].Contains("짓무름"), "observed crust and other skin changes include findings and sites");
            Assert(Classifier.Classify("crust생김").Single().Category == 8, "compact mixed Korean and English finding");
            Assert(Classifier.Classify("PICC").Single().State == "", "unspecified state");
            Assert(Classifier.Classify("Pupil 3/3 mm, GCS 4/T/4.").Single().Text.EndsWith("4/T/4.", StringComparison.Ordinal), "score unchanged");
            Assert(Classifier.Classify("간호진단: 감염위험\n소변량 확인함").Last().Category == Classifier.OtherCategory, "renal diagnosis required");
            Assert(Classifier.Classify("간호진단: 조직관류저하: 신장\nCRRT 시행").Last().Diagnosis == "조직관류저하: 신장", "diagnosis retained");
            var mixed = Classifier.Classify("Ventilator FiO2 35% 및 ETT 7.5 유지").ToArray();
            Assert(mixed.Length == 2 && mixed[0].Category == 3 && mixed[1].Category == 7 &&
                mixed.All(x => x.Review && x.State == ""), "shared sentence linked without ambiguous state assignment");
            Assert(Classifier.Classify("간호진단 감염위험").Single().Review, "ambiguous heading preserved");
            Assert(Classifier.Classify("  알 수 없는 문장  ").Single().Text == "  알 수 없는 문장  ", "uncategorized wording retained");

            string[] routine = {
                "의식수준을 사정함.", "의식수준 변화가 있는지 관찰함.", "동공크기 확인함.",
                "arterial line 삽입부위 관찰함 (부위: 예시).", "artery line 삽입부위 관찰함.",
                "뇌내압 상승 증상(의식변화, 맥박분당 60회미만, 혈압상승, 불규칙한호흡)이 있는지 확인함.",
                "감염위험.", "체온 측정함 (부위 : 예시 , 체온(℃) : 36.5 ℃).",
                "감염 증상이 있는지 확인함.", "White Blood Cell differential count 검사결과 확인함 (상세내용 : 예시).",
                "bed   ridden 상태임.", "피부손상.", "자세 변경해줌 (종류 : Lt. lateral ).",
                "시트의 주름을 펴줌.", "시트를 이용하여 환자를 들어 옮겨 줌.", "욕창 사정함.",
                "젤 패드 적용함 (부위 : 예시).", "침대에 발뒤꿈치가 닿지 않게 해줌.",
                "이동시 팔꿈치나 발꿈치가 끌리지 않도록 함.", "피부 상태를 관찰함.", "피부를 깨끗하게 해줌.",
                "욕창예방용 매트리스 적용해줌.", "엉덩이에\u00a0 바람 통하게 해줌.",
                "낙상위험.", "낙상고위험 팔찌 착용해줌.", "안전간호를 제공함.",
                "안전한 환경 제공함.", "침대 난간을 올려줌."
            };
            foreach (string phrase in routine)
                Assert(!Classifier.Classify(phrase).Any(), "routine wording omitted from all derived categories");
            var neuro = Classifier.Classify("빛반사 평가함 (Rt : Prompt, Lt : Sluggish).\n사지 근력 평가함 (예시: IV).\n의식수준을 사정함.\nGCS 4/T/4.").ToArray();
            Assert(neuro.Length == 3 && neuro.All(x => x.Category == 2) &&
                neuro.Any(x => x.Text.Contains("Sluggish")) && neuro.Any(x => x.Text.Contains("IV")),
                "light reflex and extremity strength retain results only in neurological category");
            Assert(Classifier.Classify("빛반사 평가함. 사지근력평가함.").All(x => x.Category == 2) &&
                Classifier.Classify("빛반사 평가함. 사지근력평가함.").Count() == 2,
                "bare reflex and strength phrases stay in neurological category");
            var pain = Classifier.Classify("급성통증. 진통제의 효과를 확인함. 진통제의 부작용이 있는지 확인함. bed ridden 상태임.").ToArray();
            Assert(pain.Length == 3 && pain.All(x => x.Category == Classifier.PainCategory), "pain heading, analgesic effect and adverse effects retained");
            Assert(Classifier.Classify("artery line 유지 중 (위치: 예시).").Single().Category == 9, "artery line maintenance retained");
            Assert(Classifier.Classify("의식수준 변화 관찰함. GCS 3/T/5. 검사실 보냄.").Count() == 2,
                "routine filter must not drop adjacent findings or events");
            Assert(Classifier.Classify("동공크기 확인함 (예시: 3/3 mm).").Any(x => x.Category == 2),
                "pupil measurement with actual values is not generic boilerplate");
            Assert(Classifier.HasFallRiskDiagnosis("낙상위험. 침대 난간을 올려줌."), "filter does not change regular note detection");

            foreach (string phrase in new[] { "조직관류저하:뇌.", "Glasgow Coma Scale 측정함.",
                "Chlorhexidine gargle해줌.", "침상안정 중임.", "C-reactive protein 검사결과 확인함.",
                "움직임 제한됨.", "젖은 기저귀를 갈아줌.", "욕창 위험요인이 있는지 확인함." })
                Assert(!Classifier.Classify(phrase).Any(), "additional routine omission");
            var movement = Classifier.Classify("급성통증. 혈관조영실로 보냄. B-CT에서 돌아옴. 희망관 CT실로 이동함.").ToArray();
            Assert(movement.Count(x => x.PatientMovement && x.Category == Classifier.OtherCategory) == 3,
                "patient movement belongs to Other even in pain context");
            Assert(!Classifier.IsPatientMovement("검체를 검사실로 보냄."), "specimen is not patient movement");
            string timed = Workbook.CategoryLines(movement.Where(x => x.PatientMovement).Take(1),
                new DateTime(2026, 11, 2, 10, 31, 42)).Single();
            Assert(timed.StartsWith("[작성 2026-11-02 10:31:42] "), "movement uses exact chart timestamp including recorded seconds");
            Assert(Classifier.Categories[Classifier.PainCategory] == "급성통증" &&
                Classifier.Categories[Classifier.OtherCategory] == "기타 간호기록", "pain and Other order");
            var painBlock = Classifier.Classify("급성통증. 진통제 투여함. 통증 재평가함. 안위를 제공함. 비효율적 기도청결. 항생제 투여함.").ToArray();
            Assert(painBlock.Any(x => x.Category == Classifier.PainCategory && x.MedicationAdministration && x.Text.Contains("진통제")) &&
                painBlock.Any(x => x.Category == Classifier.PainCategory && x.Text.Contains("안위")) &&
                painBlock.Any(x => x.Category == Classifier.OtherCategory && x.Text.Contains("항생제")) &&
                !painBlock.Any(x => x.Category == Classifier.PainCategory && x.Text.Contains("항생제")),
                "pain block stops at next diagnosis and routes medication and interventions");
            Assert(Classifier.Classify("GCS 4/T/5.").Single().Category == 2, "retain actual GCS value");

            string[] newRoutine = {
                "가래 있음.",
                "비효율적기도청결.",
                "tidal   volume 확인함.",
                "suction 시행함.",
                "secretion   양상 관찰함.",
                "폐음 청진함.",
                "호흡수를   측정함.",
                "호흡양상 관찰함.",
                "흉부 물리요법   시행함.",
                "ABGA 검사결과 확인함.",
                "흉부 X-ray   영상 확인함.",
                "욕창   dressing함.",
                "젖은 시트를 갈아줌.",
                "젖은 환의를   갈아줌.",
                "장루 가지고 있음.",
                "장루 통해   gas out 됨.",
                "장폐색증위험.",
                "장루 주위 피부   상태 관찰함.",
                "장루 관찰함.",
                "장루 합병증이   있는지 확인함.",
                "복부 X-ray 영상 확인함.",
                "복부 팽만감이   있는지 확인함.",
                "수술상처   dressing 상태임.",
                "출혈위험.",
                "활력징후   측정함.",
                "출혈 증상이 있는지 확인함.",
                "수술상처 출혈이   있는지 확인함.",
                "배액량 측정함.",
                "배액양상   확인함.",
                "complete blood   count 검사결과 확인함.",
                "coagulation   panel 검사결과 확인함."
            };
            foreach (string phrase in newRoutine)
            {
                Assert(!Classifier.Classify(phrase).Any(), "requested routine phrase omitted");
                Assert(!Classifier.Classify("간호행위: " + phrase).Any(), "routine phrase with intervention label omitted");
            }
            var retained = Classifier.Classify("급성통증. 진통제 투여함. 장폐색증위험. 장루 관찰함. 검사실로 보냄. JP drain 유지 중. Ventilator FiO2 40%.").ToArray();
            Assert(retained.Any(x => x.Category == Classifier.PainCategory && x.Text.Contains("진통제")) &&
                retained.Any(x => x.Category == Classifier.OtherCategory && x.PatientMovement) &&
                retained.Any(x => x.Category == 5 && x.Text.Contains("JP drain")) &&
                retained.Any(x => x.Category == 3 && x.Text.Contains("FiO2")) &&
                !retained.Any(x => x.Category == Classifier.PainCategory && x.Text.Contains("장루")),
                "routine omission retains pain, transfers, actual devices and oxygen");
            Assert(Classifier.Classify("suction 시행함 (가상 소견: 혈성 분비물).").Any(), "distinct clinical findings preserved");
            Assert(Classifier.Classify("배액량 측정함 (가상: 25 mL).").Any(), "actual drainage measurement preserved");
            Assert(!Classifier.Classify("수혈 시작 전 확인함. 이상 반응 없음. 수혈을 완료함.").Any(),
                "the whole transfusion chart is absent from Other, including continuation lines");
            Assert(!Classifier.Classify("Blood transfusion started.\nNo reaction noted.").Any() &&
                !Classifier.Classify("수 혈 예정임.").Any(), "English and spaced transfusion terms");
            var regularWithTransfusion = Classifier.Classify("간호진단: 낙상위험. 수혈 중 Ventilator FiO2 40%. JP drain 유지 중. 보호자에게 설명함.").ToArray();
            Assert(regularWithTransfusion.Length == 1 && regularWithTransfusion[0].Category == 5,
                "preserve a separate named finding but remove the transfusion sentence and all Other for that chart");
            Assert(!Classifier.Classify("이상 반응 없음.", true).Any(), "transfusion in the chart title also suppresses Other");

            string abx = "처방에 의해 항생제 투여중임.";
            var infectionOk = Classifier.ClassifyForReport("감염위험. " + abx + " 낙상위험.", false);
            Assert(infectionOk.Count(x => x.Text == abx) == 1 &&
                !infectionOk.Any(x => x.Text.Contains("항생제 투여: 기재없음")), "ongoing antibiotic retained verbatim without duplication");
            foreach (string phrase in new[] { "처방에 의해 항생제를 투여함.", "처방에 의해 항생제 투여함.",
                "처방에 의해 항생제를 투여 중임.", "항생제 투약함.", "항생제를 투여하였음." })
            {
                var actual = Classifier.ClassifyForReport("감염위험.\n간호중재: " + phrase + "\n낙상위험.", false);
                Assert(actual.Count(x => x.Text.Contains(phrase)) == 1 &&
                    !actual.Any(x => x.Text == "항생제 투여: 기재없음"), "documented antibiotic without false missing marker");
            }
            Assert(!Classifier.AntibioticChecks("감염위험. 감염 증상 확인함. 감염. 처방에 의해 항생제를 투여함.").Any(x => x.Review),
                "one eligible positive in same note suppresses missing marker");
            Assert(Classifier.AntibioticChecks("감염위험. 감염. 체온 측정함.").Count(x => x.Review) == 1,
                "one missing marker per note");
            Assert(Classifier.AntibioticChecks("감염위험. 항생제 투여 예정임.").Single().Review, "planned is not documented administration");
            Assert(Classifier.AntibioticChecks("감염위험. 항생제 투여하지 않음.").Single().Review, "negated is not documented administration");

            var infectionMissing = Classifier.ClassifyForReport("감염. 체온 측정함. 낙상위험.", false);
            Assert(infectionMissing.Count(x => x.Text == "항생제 투여: 기재없음" && x.Review && x.Category == Classifier.OtherCategory) == 1,
                "infection diagnosis missing marker even if other sentences filtered");
            Assert(!Classifier.AntibioticChecks("간호진단: 감염 위험성\n간호중재: 항생제 투여함.\n간호진단: 급성통증\n항생제 투여중임.").Single().Review,
                "documented administration in infection intervention satisfies check");
            Assert(Classifier.AntibioticChecks("감염위험. 감염 증상 확인함. 급성통증. 항생제 투여함.").Single().Review,
                "administration under unrelated diagnosis does not satisfy infection check");
            Assert(Classifier.AntibioticChecks("감염위험.\n간호사정: 항생제 투여중임.\n간호중재: 감염 증상 확인함.").Single().Review,
                "assessment does not satisfy intervention requirement");
            Assert(Classifier.AntibioticChecks("[간호진단]\n감염위험.\n[간호중재]\n처방에 의해 항생제 투여 중임.").Single().Text.Contains("투여 중임"),
                "explicit section headings");
            Assert(Classifier.AntibioticChecks("감염위험. 항생제 투여 중단함.").Single().Review,
                "discontinued antibiotic is not ongoing");
            Assert(!Classifier.AntibioticChecks("낙상위험. 감염 증상이 있는지 확인함.").Any(),
                "no infection diagnosis does not create a missing marker");
            Assert(Classifier.ClassifyForReport("감염위험. 수혈 중임. 낙상위험.", true).Any(x => x.Text == "항생제 투여: 기재없음"),
                "infection check remains visible in a mixed regular note");




            foreach (int category in new[] { 0, 1, 3, 4, 5, 7, 9 })
            {
                string subject = examples[category].Split(' ')[0];
                if (category == 1) subject = "PCA";
                if (category == 5) subject = "JP drain";
                Assert(Classifier.Classify(subject + " 유지 중").Single().State == "유지 표현", "maintained " + subject);
                Assert(Classifier.Classify(subject + " 제거함").Single().State == "제거 표현", "removed " + subject);
                Assert(Classifier.Classify(subject).Single().State == "", "unspecified " + subject);
            }
        }

        private static void CompareShifts()
        {
            var pain = Classifier.ClassifyForReport("급성통증.\n간호사정: 통증 점수 3.\n간호중재: 처방에 의해 약물 투여함.\nPCA 유지중임.\n간호교육: 진통제 교육함.\n간호진단: 감염위험\n간호중재: 처방에 의해 약물 투여함.\n낙상위험.", false);
            Assert(pain.Any(x => x.Category == 1 && x.Text.Contains("통증 점수")) &&
                pain.Count(x => x.Category == 1 && x.Text.Contains("처방에 의해 약물 투여함")) == 1 &&
                pain.Count(x => x.Category == Classifier.OtherCategory && x.Text.Contains("처방에 의해 약물 투여함")) == 1 &&
                !pain.Any(x => x.Category == 1 && x.Text.Contains("교육")) &&
                !pain.Any(x => x.Category == Classifier.PainCategory),
                "merge pain assessment and intervention only; non-pain medication stays in Other");
            Assert(Classifier.ClassifyForReport("감염위험. 처방에 의해 항생제를 투여함. 낙상위험.", false)
                .All(x => x.Category != 1), "infection medicine does not enter PCA");
            Assert(Classifier.ClassifyForReport("급성통증. PCA 유지중임. 낙상위험.", false)
                .Count(x => x.Category == 1 && x.Text.Contains("PCA")) == 1, "PCA does not duplicate in merged category");

            Func<string, Classification[]> read = text => Classifier.ClassifyForReport(text, false);
            var line = ShiftComparison.Align(new[] { read("A-line 유지중임."), read("A-line 유지중임(위치 Lt dorsalis)."),
                read("Aline 유지중임.") }, new[] { true, true, true }).Single();
            Assert(line.Items.All(x => x != null) && line.Different && line.Suggestion.Contains("N·E: A-line 부위 추가(Lt dorsalis)"),
                "A-line variants aligned with missing-site hint for N and E");
            var skin = ShiftComparison.Align(new[] { read("욕창 부위 확인함."), read("욕창부위확인함(위치 sacrum)."),
                read("욕창부위확인함.") }, new[] { true, true, true }).Single();
            Assert(skin.Items.All(x => x != null && x.Category == 8) && skin.Different &&
                skin.Suggestion.Contains("N·E: 욕창 부위 추가(sacrum)"), "pressure-site check stays in category 9 and suggests site");
            var vent = ShiftComparison.Align(new[] { read("Ventilator 유지중임."), read("Ventilator 유지중임 (mode PC/AC, FiO2 40%)."),
                read("Ventilator 유지중임 (FiO2 35%).") }, new[] { true, true, true }).Single();
            Assert(vent.Items.All(x => x != null) && vent.Suggestion.Contains("N·E: Vent mode 추가(PC/AC)") &&
                !vent.Suggestion.Contains("FiO2"), "vent mode only");
            var conflict = ShiftComparison.Align(new[] { read("A-line 유지중임(위치 Lt radial)."),
                read("A-line 유지중임(위치 Rt radial)."), read("Aline 유지중임.") }, new[] { true, true, true }).Single();
            Assert(conflict.Different && conflict.Suggestion.Contains("상이") && !conflict.Suggestion.Contains("추가("),
                "conflicting sites require manual verification");
            var ordered = ShiftComparison.Align(new[] {
                read("항생제를 투여함. 보호자 교육함."), read("보호자 교육함. 항생제를 투여함."),
                read("항생제를 투여함. 보호자 교육함.") }, new[] { true, true, true });
            Assert(ordered.Length == 2 && ordered.All(x => x.Items.All(y => y != null) && !x.Different),
                "identical statements align despite different source order");
            // Synthetic examples: nested unit parentheses and site lists are details,
            // not separate main statements or patient-specific source records.
            string ulcerA = "욕창 있음 (부위 : Lt. heel, 가로(Cm) : 3 cm, 세로(Cm) : 2 cm, 깊이(Cm) : 1 cm, 상세내용 : 예시).";
            string ulcerB = "욕창 있음 (부위 : Lt.heel, 가로(Cm) : 3 cm, 세로(Cm) : 2 cm, 상세내용 : 예시).";
            Assert(ShiftComparison.MainKey(ulcerA) == ShiftComparison.MainKey(ulcerB) &&
                ShiftComparison.MainKey(ulcerA) == ShiftComparison.MainKey("욕창 있음."),
                "nested units do not change the main key");
            var ulcerRows = ShiftComparison.Align(new[] { read(ulcerA), read(ulcerB), read(ulcerA) }, new[] { true, true, true });
            Assert(ulcerRows.Length == 1 && ulcerRows[0].Items.All(x => x != null) &&
                ulcerRows[0].Different && ulcerRows[0].Suggestion.Contains("D: 욕창 깊이 추가(1 cm)"),
                "same ulcer statement aligned; actual missing depth marked for review");
            var bruises = ShiftComparison.Align(new[] {
                read("ecchymosis 있음 (부위 : Lt. arm, thigh)."),
                read("redness 있음 (부위 : Rt. heel). ecchymosis 있음 (부위 : Lt. arm)."),
                read("ecchymosis 있음 (부위 : Lt. arm).") }, new[] { true, true, true });
            var bruiseRow = bruises.Single(x => x.Items.Any(y => y != null && y.Text.Contains("ecchymosis")));
            Assert(bruises.Length == 2 && bruiseRow.Items.All(x => x != null) && bruiseRow.Different &&
                bruiseRow.Suggestion.Contains("부위 상이") && !bruiseRow.Suggestion.Contains("추가("),
                "same bruising main statement aligns; different site lists are not copied; redness remains separate");
            var repeated = ShiftComparison.Align(new[] {
                read("욕창 있음 (부위 : Lt. heel). 욕창 있음 (부위 : Rt. heel)."),
                read("욕창 있음 (부위 : Rt. heel, 가로(Cm) : 2 cm). 욕창 있음 (부위 : Lt. heel, 가로(Cm) : 1 cm)."),
                read("욕창 있음 (부위 : Lt. heel). 욕창 있음 (부위 : Rt. heel).") }, new[] { true, true, true });
            Assert(repeated.Length == 2 && repeated.All(x => x.Items.All(y => y != null)) &&
                repeated.All(x => x.Items.All(y => y.Text.Contains("Lt. heel")) ||
                    x.Items.All(y => y.Text.Contains("Rt. heel"))),
                "repeated same-main wounds pair by unique site before other variants");
            var generic = ShiftComparison.Align(new[] {
                read("처방에 의해 약물 투여함 (상세내용 : 가상A)."),
                read("처방에 의해 약물 투여함 (상세내용 : 가상B)."),
                read("처방에 의해 약물 투여함.") }, new[] { true, true, true });
            Assert(generic.Length == 1 && generic[0].Items.All(x => x != null) && generic[0].Different,
                "main matching works even for non-device medication statements");
            Assert(ShiftComparison.MainKey("검사 (가상) 시행함.") != ShiftComparison.MainKey("검사 시행함."),
                "internal parentheses are not stripped");
            var spelling = ShiftComparison.Align(new[] {
                read("arterial line 유지 중임 (부위 : Lt dorsalis )."),
                read("arterial line 유지 중임 (부위 : LT.dorslis )."),
                read("arterial line 유지 중임 (부위 : Lt.dorsal ).") }, new[] { true, true, true }).Single();
            Assert(!spelling.Different && string.IsNullOrEmpty(spelling.Suggestion),
                "arterial location spelling aliases do not cause bold or suggestion");
            Assert(ShiftComparison.Canonical("Lt. dorsalis") == ShiftComparison.Canonical("LT dorsalis") &&
                ShiftComparison.Canonical("Lt. dorsalis") != ShiftComparison.Canonical("Rt dorsalis"),
                "laterality retained while punctuation and case ignored");
            var whole = ShiftComparison.Align(new[] {
                read("Foley catheter 유지 중임 (Fr : 18 Fr)."), read("Foley catheter 유지 중임."),
                read("Foley catheter 유지 중임 (Fr : 18 Fr).") }, new[] { true, true, true }).Single();
            Assert(!whole.Suggestion.Contains("실제 확인"), "suggestion has no redundant suffix");
            Assert(whole.Different && whole.Suggestion.Contains("D: Foley catheter 유지 중임 (Fr : 18 Fr) 추가 필요"),
                "whole missing parentheses get the full matching detail suggestion");
            var wholeConflict = ShiftComparison.Align(new[] {
                read("Foley catheter 유지 중임 (Fr : 16 Fr)."), read("Foley catheter 유지 중임."),
                read("Foley catheter 유지 중임 (Fr : 18 Fr).") }, new[] { true, true, true }).Single();
            Assert(wholeConflict.Suggestion.Contains("상세내용 추가 필요") && wholeConflict.Suggestion.Contains("상이") &&
                !wholeConflict.Suggestion.Contains("16 Fr") && !wholeConflict.Suggestion.Contains("18 Fr"),
                "conflicting other shifts are not treated as a factual replacement");
            var ventWhole = ShiftComparison.Align(new[] {
                read("Ventilator 유지중임 (mode PC/AC, FiO2 40%)."), read("Ventilator 유지중임."),
                read("Ventilator 유지중임 (mode PC/AC, FiO2 40%).") }, new[] { true, true, true }).Single();
            Assert(ventWhole.Suggestion.Contains("D: Vent mode 추가(PC/AC)") && !ventWhole.Suggestion.Contains("FiO2"),
                "whole missing vent detail retains mode-only rule");
            Assert(ShiftComparison.Canonical("GCS 3.0") != ShiftComparison.Canonical("GCS 30"),
                "decimal points are not discarded");
            var bruisingSpell = ShiftComparison.Align(new[] {
                read("ecchymosis 있음 (부위 : both arms)."), read("ecchymosis 있음 (부위 : Both arm)."),
                read("ecchymosis 있음 (부위 : both arm).") }, new[] { true, true, true }).Single();
            Assert(!bruisingSpell.Different, "unambiguous bilateral plural spelling does not cause bold");
            // Synthetic regression cases for the structural failures found in XLSX review.
            var parsed = Classifier.SplitStatements("산소 흡입 중임 (경로 : 가상 cath. ). 기도흡인위험. 30도로 머리 올려줌. nebulizer 적용함 (약명 : 가상A. 가상B ).").ToArray();
            Assert(parsed.Length == 4 && parsed[0].EndsWith("cath. ).") && parsed[1] == "기도흡인위험." &&
                parsed[2] == "30도로 머리 올려줌." && parsed[3].EndsWith("가상A. 가상B )."),
                "parenthetical periods stay inside the statement, numeric next sentence splits");
            Assert(ShiftComparison.MainKey("통증 있음 (강도(점) : 2 점).") ==
                ShiftComparison.MainKey("통증 있음 (강도(점) : 3 점)\"가상 호소\".") &&
                ShiftComparison.MainKey("중심정맥관 유지 중임 (종류 : 가상A).") ==
                ShiftComparison.MainKey("중심정맥관 유지 중임 (종류 : 가상B) 가상 설명."),
                "trailing narrative after details does not alter main key");
            Assert(ShiftComparison.MainKey("의식수준 : (eye(GCS) : 4).") ==
                ShiftComparison.MainKey("의식수준 (eye(GCS) : 3)."), "main colon does not split rows");
            var routed = read("급성통증. Levin tube 유지 중임. 기도흡인위험. 30도로 머리 올려줌. 금식 중임. 욕창 없음.");
            Assert(!routed.Any(x => x.Category == 1 && (x.Text.Contains("Levin") || x.Text.Contains("금식") ||
                x.Text.Contains("욕창") || x.Text.Contains("머리"))), "unrelated flattened observations do not leak into pain");
            var painBefore = read("조직관류저하:뇌. 통증 평가 불가능함 (상세내용 : GCS 4/T/5). 처방에 의해 약물 투여함 (약명 : 가상A). 급성통증. 진통제의 효과를 확인함. 낙상위험.");
            Assert(painBefore.Any(x => x.Category == 1 && x.Text.Contains("통증 평가")) &&
                painBefore.Any(x => x.Category == 1 && x.Text.Contains("약물 투여함")) &&
                !painBefore.Any(x => x.Category == 2 && x.Text.Contains("통증 평가")),
                "pain assessment preceding its diagnosis stays in pain, detail GCS does not route it to neuro");
            var oxy = read("산소 흡입 중임 (경로 : E-tube).");
            Assert(oxy.Length == 1 && oxy[0].Category == 3, "detail-only airway word does not duplicate oxygen category");
            var display = ShiftComparison.ReconcileCategories(new[] {
                new[] { new Classification { Category = 2, Text = "통증 평가 불가능함 (상세내용 : GCS 3/T/5)." } },
                new[] { new Classification { Category = Classifier.OtherCategory, Text = "통증 평가 불가능함 (상세내용 : 가상)." } },
                new[] { new Classification { Category = 1, Text = "통증 평가 불가능함." } } });
            Assert(display.SelectMany(x => x).All(x => x.Category == 1) &&
                ShiftComparison.Align(display, new[] { true, true, true }).Single().Items.All(x => x != null),
                "same main is reconciled across display categories");
            var repeats = ShiftComparison.Align(new[] {
                read("ecchymosis 있음 (부위 : 가상A). ecchymosis 있음 (부위 : 가상B)."),
                read("ecchymosis 있음 (부위 : 가상C). ecchymosis 있음 (부위 : 가상D)."),
                read("ecchymosis 있음 (부위 : 가상E). ecchymosis 있음 (부위 : 가상F).") }, new[] { true, true, true });
            Assert(repeats.Length == 2 && repeats.All(x => x.Items.All(y => y != null)),
                "repeated main rows use stable matching without dropping occurrences");
            var numeric = ShiftComparison.Align(new[] { read("GCS 3/T/5."), read("GCS 4/T/5."), read("GCS 3/T/5.") },
                new[] { true, true, true });
            Assert(numeric.Any(x => x.Different) && numeric.All(x => string.IsNullOrEmpty(x.Suggestion)),
                "different clinical scores are not suggested as corrections");
            Assert(!Classifier.ReportCategories.Contains(Classifier.PainCategory) &&
                Classifier.ReportNumber(Classifier.OtherCategory) == 11, "eleven visible categories after merge");
        }

        private static void WriteComparisonWorkbook()
        {
            string root = Path.Combine(Path.GetTempPath(), "his-nursing-compare-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                DateTime date = new DateTime(2026, 11, 2);
                var capture = new Capture { Patient = "0012345", StartDate = date, EndDate = date, FullListEnumerated = true };
                string common = "낙상위험. 감염위험. 처방에 의해 항생제를 투여함.";
                capture.Notes.Add(new Note { Stamp = date.AddHours(2), Author = "가상N", Body = common + " A-line 유지중임. 욕창부위확인함. Ventilator 유지중임." });
                capture.Notes.Add(new Note { Stamp = date.AddHours(9), Author = "가상D", Body = common + " Ventilator 유지중임 (mode PC/AC, FiO2 40%). A-line 유지중임(위치 Lt dorsalis). 욕창부위확인함(위치 sacrum)." });
                capture.Notes.Add(new Note { Stamp = date.AddHours(18), Author = "가상E", Body = common + " 욕창부위확인함. Aline 유지중임. Ventilator 유지중임." });
                string file = Workbook.Save(root, capture);
                using (var zip = ZipFile.OpenRead(file))
                {
                    XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var sheet = Read(zip, "xl/worksheets/sheet1.xml");
                    var rows = sheet.Descendants(s + "row").ToArray();
                    var line = rows.Single(row => row.Elements(s + "c").Any(x => x.Value.Contains("A-line 부위 추가")));
                    Assert(line.Elements(s + "c").Count(x => x.Value.Contains("유지중임") && (string)x.Attribute("s") == "11") == 3 &&
                        line.Elements(s + "c").Any(x => ((string)x.Attribute("r")).StartsWith("E") && x.Value.Contains("N·E:")),
                        "bold all three differing records and put target-specific hint in right-hand column");
                    var abx = rows.Single(row => row.Elements(s + "c").Count(x => x.Value == "처방에 의해 항생제를 투여함.") == 3);
                    Assert(abx.Elements(s + "c").Where(x => x.Value.Contains("항생제")).All(x => (string)x.Attribute("s") != "11"),
                        "same antibiotic phrase is aligned and not bold");
                    var styles = Read(zip, "xl/styles.xml");
                    Assert((string)styles.Root.Element(s + "cellXfs").Attribute("count") == "13" &&
                        (string)styles.Root.Element(s + "cellXfs").Elements(s + "xf").ElementAt(11).Attribute("fontId") == "3",
                        "difference style references bold font");
                    Assert(Read(zip, "xl/worksheets/sheet2.xml").Descendants(s + "t").Any(x => x.Value == capture.Notes[1].Body),
                        "original note remains exactly unchanged");
                }
            }
            finally { Directory.Delete(root, true); }
        }

        private static void WriteWorkbook()
        {
            string root = Path.Combine(Path.GetTempPath(), "his-nursing-synthetic-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                DateTime date = new DateTime(2026, 11, 2);
                var capture = new Capture { Patient = "0012345", StartDate = date, EndDate = date.AddDays(1),
                    ElementCount = 2, FullListEnumerated = true, Elapsed = TimeSpan.FromMilliseconds(1200) };
                string shortBody = "=  가상 텍스트 _x000D_\r\nPupil 3/3 mm. GCS 4/T/4.\n간호진단: 낙상 위험.";
                string longBody = new string('가', 33000) + "🥼";
                capture.Notes.Add(new Note { Stamp = date.AddHours(9), Author = "가상C", Unit = "예시",
                    Body = "JP drain 유지 중. 보호자 교육함. 항생제를 투여함. 네뷸라이저 시행함." });
                capture.Notes.Add(new Note { Stamp = date.AddDays(1).AddMinutes(15), Author = "가상D", Unit = "예시", Body = "낙상위험. PCA 유지 중." });
                capture.Notes.Add(new Note { Stamp = date.AddDays(1).AddHours(3).AddMinutes(30), Author = "가상E", Unit = "예시",
                    Body = "간호사정: 낙상위험 평가함. crust 생김.", ElementText = "수혈 일지\n간호사정: 낙상위험 평가함. crust 생김." });
                capture.Notes.Add(new Note { Stamp = date.AddDays(1).AddHours(9).AddMinutes(5), Author = "가상F", Unit = "예시", Body = "[간호진단] 낙상 위험. arterial line 유지 중." });
                capture.Notes.Add(new Note { Stamp = date.AddDays(1).AddHours(19), Author = "가상A", Unit = "예시", Body = shortBody });
                capture.Notes.Add(new Note { Stamp = date.AddDays(1).AddHours(19), Author = "가상B", Unit = "예시", Body = longBody });
                Assert(capture.Status == "현재 목록에서 추출 완료", "complete extraction from the loaded list");
                Assert(new Capture { FullListEnumerated = true }.Status == "현재 목록에 해당 일지 없음", "empty loaded list");
                Assert(new Capture().Status == "부분추출", "unknown list is not confirmed empty");
                Assert(new Capture { FullListEnumerated = true, UnknownDates = 1 }.Status == "부분추출", "unknown date downgrades status");
                capture.Unparsed.Add(new System.Collections.Generic.KeyValuePair<DateTime, string>(date, "가상 파싱 실패 원문"));
                Assert(capture.Status == "부분추출", "unparsed item must downgrade status");
                string file = Workbook.Save(root, capture);
                Assert(!Directory.GetFiles(Path.GetDirectoryName(file), "*.part").Any(), "no partial workbook after successful write");
                Assert(Directory.GetFiles(Path.GetDirectoryName(file), "*.txt").Any(x => File.ReadAllText(x) == longBody), "oversize body round trips exactly");
                using (var zip = ZipFile.OpenRead(file))
                {
                    XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var sheets = Read(zip, "xl/workbook.xml").Descendants(s + "sheet").ToArray();
                    Assert(sheets.Length == 4 && (string)sheets[0].Attribute("name") == "항목별 정리", "four named sheets");
                    var raw = Read(zip, "xl/worksheets/sheet2.xml");
                    var rows = raw.Descendants(s + "row").ToArray();
                    Assert(rows.Length == 8, "same timestamp notes and the unparsed row retained");
                    var overview = Read(zip, "xl/worksheets/sheet1.xml");
                    var id = overview.Descendants(s + "c").Single(x => (string)x.Attribute("r") == "A2");
                    Assert(id.Value == "0012345" && (string)id.Attribute("t") == "inlineStr", "patient id stored as text");
                    var body = rows[1].Elements(s + "c").Single(x => (string)x.Attribute("r") == "F2");
                    Assert(body.Value == shortBody.Replace("_x000D_", "_x005F_x000D_").Replace("\r", "_x000D_") &&
                        (string)body.Attribute("t") == "inlineStr" && !raw.Descendants(s + "f").Any(), "exact text escaping and no formula");
                    Assert(raw.Descendants(s + "hyperlink").Any(x => (string)x.Attribute("ref") == "F3"), "link to complete TXT");
                    Assert(rows[7].Elements(s + "c").Single(x => (string)x.Attribute("r") == "A8").Value ==
                        date.ToOADate().ToString(CultureInfo.InvariantCulture), "unparsed target day retained");
                    Assert(raw.Descendants(s + "pane").Any() && raw.Descendants(s + "autoFilter").Any(), "freeze and filter");
                    var summaryRows = overview.Descendants(s + "row").ToArray();
                    Assert(summaryRows[3].Elements(s + "c").Select(x => x.Value)
                        .SequenceEqual(new[] { "항목", "N · 나이트", "D · 데이", "E · 이브닝", "수정 제안" }), "category and three adjacent shift columns");
                    var noteHeaders = summaryRows.Skip(4).SelectMany(x => x.Elements(s + "c")).Where(cell =>
                        System.Text.RegularExpressions.Regex.IsMatch(cell.Value, @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}  ·  ")).ToArray();
                    string[][] expectedHeaders = {
                        new[] { "2026-11-03 00:15  ·  가상D" },
                        new[] { "2026-11-03 09:05  ·  가상F", "2026-11-02 09:00  ·  가상C" },
                        new[] { "2026-11-03 19:00  ·  가상A", "2026-11-03 19:00  ·  가상B" }
                    };
                    Assert(noteHeaders.Length == 5, "each visible note header is emitted once");
                    for (int shift = 0; shift < 3; shift++)
                        Assert(noteHeaders.Where(cell => ((string)cell.Attribute("r"))[0] == 'B' + shift)
                            .Select(cell => cell.Value).SequenceEqual(expectedHeaders[shift]), "newest first within shift " + shift);
                    Assert(summaryRows[5].Elements(s + "c").Skip(1).All(x => x.Value == "정규일지 · 1건") &&
                        summaryRows[6].Elements(s + "c").Skip(1).Select(cell => cell.Value).SequenceEqual(expectedHeaders.Select(x => x[0])),
                        "regular notes for all three shifts start on the same row");
                    Assert(summaryRows.Any(row => row.Elements(s + "c").Skip(1).Select(cell => cell.Value)
                        .SequenceEqual(new[] { "기타 일지 · 0건", "기타 일지 · 0건", "기타 일지 · 1건" })),
                        "other notes share a section and exclude the entire transfusion event");
                    var detail = Read(zip, "xl/worksheets/sheet3.xml");
                    Assert(!detail.Descendants(s + "t").Any(x => x.Value == "가상E" || x.Value.Contains("수혈")),
                        "excluded transfusion event does not leak into classification detail");
                    Assert(raw.Descendants(s + "t").Any(x => x.Value == "수혈 일지\n간호사정: 낙상위험 평가함. crust 생김."),
                        "excluded transfusion event remains intact in the original notes");
                    Assert(summaryRows[7].Elements(s + "c").Select(cell => cell.Value)
                        .SequenceEqual(new[] { "1. 신체보호대 적용", "기재없음", "기재없음", "기재없음" }),
                        "missing observations are explicit in all duties");
                    Assert(summaryRows[8].Elements(s + "c").Select(cell => cell.Value)
                        .SequenceEqual(new[] { "2. PCA / 급성통증", "PCA 유지 중.", "기재없음", "기재없음" }),
                        "PCA occupies the same row for all duties");
                    Assert(summaryRows[9].Elements(s + "c").Select(cell => cell.Value)
                        .SequenceEqual(new[] { "3. Pupil size / Reflex / GCS", "기재없음", "기재없음", "Pupil 3/3 mm." }) &&
                        summaryRows[10].Elements(s + "c").Select(x => x.Value).SequenceEqual(new[] { "기재없음", "기재없음", "GCS 4/T/4." }),
                        "multiline findings continue without shifting subsequent categories");
                    Assert(rows[1].Elements(s + "c").Single(x => (string)x.Attribute("r") == "E2").Value == "정규" &&
                        rows[3].Elements(s + "c").Single(x => (string)x.Attribute("r") == "E4").Value == "정규",
                        "raw notes flag only fall-risk diagnoses as regular");
                    var summaryText = overview.Descendants(s + "t").Select(x => x.Value).ToList();
                    var segments = summaryText.Where(x => x.StartsWith("가가", StringComparison.Ordinal)).ToArray();
                    Assert(segments.All(x => x.Length <= 320) && string.Concat(segments) == longBody,
                        "long findings remain visible in multiple narrow-column rows");
                    int antibioticRow = summaryText.IndexOf("항생제를 투여함.");
                    int nebulizerRow = summaryText.IndexOf("네뷸라이저 시행함.");
                    int educationRow = summaryText.IndexOf("보호자 교육함.");
                    Assert(antibioticRow >= 0 && nebulizerRow >= 0 && antibioticRow < educationRow && nebulizerRow < educationRow,
                        "Other shows medication and nebulizer before general notes");
                    Assert(sheets.Select((_, i) => Read(zip, "xl/worksheets/sheet" + (i + 1) + ".xml")).All(x =>
                        !x.Descendants(s + "t").Any(y => System.Text.RegularExpressions.Regex.IsMatch(y.Value, @"^[NU]\d{6}$"))), "synthetic IDs removed");
                    Assert(sheets.Select((_, i) => Read(zip, "xl/worksheets/sheet" + (i + 1) + ".xml")).All(x => !x.Descendants(s + "f").Any()), "zero formulas in four tabs");
                }
                string sample = Environment.GetEnvironmentVariable("HIS_SYNTHETIC_SAMPLE");
                if (!string.IsNullOrEmpty(sample)) Workbook.Save(sample, capture);
                Directory.CreateDirectory(Path.Combine(root, ".git"));
                bool rejected = false;
                try { Workbook.Save(root, capture); }
                catch (CaptureException) { rejected = true; }
                Assert(rejected, "refuse results inside a git working tree");
            }
            finally { Directory.Delete(root, true); }
        }

        private static XDocument Read(ZipArchive zip, string path)
        {
            using (var stream = zip.GetEntry(path).Open()) return XDocument.Load(stream);
        }

        private static void Assert(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("FAIL " + name);
            assertions++;
        }
    }
}
