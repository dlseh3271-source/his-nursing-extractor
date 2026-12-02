using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HisNursing
{
    internal sealed class Classification
    {
        internal int Category;
        internal string Diagnosis, Text, State;
        internal int Section; // 0 flattened, 1 assessment, 2 intervention, 3 other explicit section
        internal bool Review;
        internal bool MedicationAdministration;
        internal bool PatientMovement;
    }

    internal static class Classifier
    {
        internal static readonly string[] Categories = {
            "신체보호대 적용", "PCA / 급성통증", "Pupil size / Reflex / GCS", "산소 / Ventilator",
            "Foley catheter", "Drain", "조직관류저하: 신장", "Intubation / 인공기도",
            "피부손상 / 피부손상위험", "혈관 카테터", "급성통증", "기타 간호기록"
        };

        internal const int PainCategory = 10;
        internal const int OtherCategory = 11;
        internal static IEnumerable<int> ReportCategories { get { return Enumerable.Range(0, Categories.Length).Where(x => x != PainCategory); } }
        internal static int ReportNumber(int category) { return category == OtherCategory ? 11 : category + 1; }

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex[] Rules = {
            new Regex(@"신체\s*보호대|(?<![a-z])restraints?(?![a-z])", Options),
            new Regex(@"(?<![a-z])(?:(?:IV|epidural)\s*[- ]?)?(?:PCA|PCEA)(?![a-z])|patient[\s-]*controlled\s+analgesia|자가\s*통증\s*조절|무통\s*(?:주사|주입(?:기|장치)?)", Options),
            new Regex(@"pupils?|(?<![a-z])(?:light\s*)?reflex(?:es)?(?![a-z])|동공|대광\s*반사|빛\s*반사|(?<![a-z])GCS(?![a-z])|의식\s*수준|사지\s*근력|(?:상지|하지)\s*근력|muscle\s*(?:power|strength)", Options),
            new Regex(@"room\s*air|nasal\s*cannula|simple\s*mask|reservoir\s*mask|산소|인공\s*호흡기|(?<![a-z])vent(?:ilator)?(?![a-z])|(?<![a-z])(?:HFNC|FiO[2₂]|PEEP)(?![a-z])", Options),
            new Regex(@"foley|유치\s*도뇨관|유치\s*카테터", Options),
            new Regex(@"percutaneous\s+(?:(?:catheter|pigtail)\s+)?drain(?:age)?|(?<![a-z])(?:JP\s*[- ]?\s*drain(?:age)?|drains?|hemo\s*[- ]?\s*vac|EVD|PCD)(?![a-z])|배액\s*관", Options),
            new Regex(@"(?:신장|신조직|renal).{0,18}(?:조직\s*)?관류|조직\s*관류.{0,20}(?:신장|신조직|renal)", Options),
            new Regex(@"endotracheal\s*tube|(?<![a-z])(?:E[- ]?tube|ETT|intubation|tracheostomy|T[- ]?cannula)(?![a-z])|인공\s*기도|기관\s*(?:내\s*(?:관|튜브)|삽관|절개관)|cuff\s*pressure", Options),
            new Regex(@"(?<![a-z])(?:erosions?|redness|erythema|abrasions?|excoriations?|lacerations?|blisters?|skin\s*(?:tears?|denudation)|wounds?|crust(?:s|ing|ed)?|scabs?|eschar|maceration|fissures?|ecchymosis|bruis(?:e|es|ing))(?![a-z])|미란|발적|홍반|찰과상|열상|피부\s*(?:찢어짐|벗겨짐|균열|박리)|수포|물집|욕창|상처|가피|딱지|짓무름|피부\s*손상(?!\s*(?:위험|목록|부위))|pressure\s*(?:injur(?:y|ies)|ulcer)", Options),
            new Regex(@"중심\s*정맥\s*관|동맥\s*(?:관|라인|카테터)|혈관\s*카테터|central\s*(?:line|venous\s*catheter)|(?:arterial|artery)\s*(?:line|catheter)|(?<![a-z])(?:CVC|PICC|[AC][- ]?line)(?![a-z])", Options)
        };
        private static readonly Regex Diagnosis = new Regex(@"^\s*[\[<(\x3008]*\s*(?:간호\s*진단(?:명)?|진단(?:명)?)\s*(?:(?:[:：\]>)\x3009]\s*)+|$)(.*)$");
        private static readonly Regex Assessment = new Regex(@"^\s*[\[<(]*\s*(?:간호\s*)?사정\s*(?:[:：\]>)]\s*|$)");
        private static readonly Regex Intervention = new Regex(@"^\s*[\[<(]*\s*(?:간호\s*(?:행위|중재|수행|계획|교육|평가|목표)|중재)\s*(?:[:：\]>)]\s*|$)");
        private static readonly Regex SentenceBoundary = new Regex(@"[\r\n]+|(?<=[.!?。])(?<!\bLt\.)(?<!\bRt\.)(?<!\bNo\.)(?<!\bDr\.)\s+|(?<![\s\[<])(?=[ \t]*[\[<]?[ \t]*간호\s*(?:진단(?:명)?|사정|행위|중재|수행|계획|교육|평가|목표)\s*[:：\]>])", Options);
        internal static IEnumerable<string> SplitStatements(string body)
        {
            body = body ?? "";
            int depth = 0, start = 0, scanned = 0;
            foreach (Match boundary in SentenceBoundary.Matches(body))
            {
                for (; scanned < boundary.Index; scanned++)
                {
                    char ch = body[scanned];
                    if (ch == '(' || ch == '（') depth++;
                    else if ((ch == ')' || ch == '）') && depth > 0) depth--;
                }
                if (depth != 0) continue;
                if (boundary.Index > start) yield return body.Substring(start, boundary.Index - start);
                start = boundary.Index + boundary.Length;
                scanned = start;
            }
            if (start < body.Length) yield return body.Substring(start);
        }

        private const string FallRiskLabel = @"낙상\s*(?:의\s*)?위험(?:성)?";
        private static readonly Regex FallRisk = new Regex(FallRiskLabel);
        private static readonly Regex BareFallRiskDiagnosis = new Regex(@"^[\s\[<(•·-]*" + FallRiskLabel + @"[\s\]>)。.]*$");
        private static readonly Regex RelatedFallRiskDiagnosis = new Regex(@"^.{1,120}관련된\s*" + FallRiskLabel + @"[\s。.]*$");
        private static readonly Regex FallRiskNarrative = new Regex(@"평가|점수|위험도|예방|교육|낮음|없음|제외|해제|사정|설명|안내|유의");
        private static readonly Regex CatheterDetail = new Regex(@"^\s*[(\[]?\s*(?:(?:카테터\s*|삽입\s*)?(?:종류|위치|부위|깊이|길이|규격|크기|직경|삽입일|고정\s*상태)(?:\s*[:：=]|\s+(?=\S))|(?:(?:lt|rt|left|right)\.?\s*)?(?:internal\s+|external\s+)?(?:jugular|subclavian|femoral|radial|brachial|IJV?)\b)", Options);
        private static readonly Regex RenalContext = new Regex(@"신기능|신장|소변\s*량|투석|(?<![a-z])(?:HD|CRRT)(?![a-z])", Options);
        private static readonly Regex AcutePainHeading = new Regex(@"^\s*[\[<(]*\s*급성\s*통증\s*[\]>)]*\s*[.。]?\s*$");
        private static readonly Regex AcutePain = new Regex(@"급성\s*통증");
        private static readonly Regex Clamp = new Regex(@"(?<![a-z])clamp(?:ing|ed|s)?(?![a-z])|클램프|클램핑", Options);
        private static readonly Regex SkinPresent = new Regex(@"있음|있었음|관찰\s*(?:됨|함)|확인됨|생김|생겼|생긴|발생\s*(?:함|됨)|보임|\bpresent\b|양성|\(\s*\+\s*\)", Options);
        private static readonly Regex SkinLocation = new Regex(@"(?:부위|위치|크기)\s*[:：]", Options);
        private static readonly Regex SkinAbsent = new Regex(@"없음|미관찰|관찰되지|발견되지|\b(?:no|without|absent|negative|none)\b|\(\s*-\s*\)", Options);
        private static readonly Regex SkinPrevention = new Regex(@"예방|(?:상처|욕창)\s*(?:발생\s*)?위험|발생\s*위험|관찰\s*(?:예정|계획)|교육|주의|\brisk\b", Options);
        private static readonly Regex SkinCare = new Regex(@"드레싱|소독|\bdressing\b", Options);
        private static readonly Regex MedicationGiven = new Regex(@"(?:투여|투약|복용)\s*(?:함|했|하였|시행|중임|됨|드림|완료)|\b(?:given|administered|nebulized|nebulised)\b", Options);
        private static readonly Regex Nebulizer = new Regex(@"네[뷸블]\s*(?:라이[저져]|러이[저져])|(?<![a-z])(?:nebul(?:iz|is)(?:er|ation|ed)|neb)(?![a-z])", Options);
        private static readonly Regex NebulizerGiven = new Regex(@"시행\s*(?:함|했|하였|됨|중)|실시\s*(?:함|했|하였|됨)|적용\s*(?:함|했|하였|중)|흡입\s*(?:함|했|하였|중)|\b(?:given|administered|nebulized|nebulised)\b", Options);
        private static readonly Regex MedicationClue = new Regex(@"약물|약제|항생제|진통제|해열제|진정제|수액|주사|\b(?:antibiotic|medication)\b|\d(?:\.\d+)?\s*(?:mg|mcg|µg|g|IU|units|mL)\b", Options);
        private static readonly Regex MedicationNotGiven = new Regex(@"미\s*(?:투여|투약|시행)|(?:투여|투약|복용|시행|흡입|적용)\s*(?:하지\s*않|안\s*함|예정|계획|교육|보류|금지)|\b(?:held|not\s+given|not\s+administered|not\s+nebulized)\b", Options);
        private static readonly Regex Negated = new Regex(@"미\s*적용|미\s*유지|미\s*삽입|적용\s*(?:하지\s*)?않|없음|not\s+(?:started|applied|in\s+place)|\bno\s+(?:PCA|Foley|drain|restraint)", Options);
        private static readonly Regex Planned = new Regex(@"예정|계획|\bplan(?:ned)?\b", Options);
        private static readonly Regex Removed = new Regex(@"제거(?:함|됨|하였|했|한|[.。]|\s*$)|발관(?:함|됨|[.。]|\s*$)|\b(?:removed|discontinued|extubated)\b", Options);
        private static readonly Regex Maintained = new Regex(@"유지\s*중|유지\s*함|유지\s*됨|적용\s*중|in\s+place|running", Options);
        private static readonly Regex Applied = new Regex(@"삽입(?:함|됨|했)|적용(?:함|됨|했)|\b(?:inserted|started|applied)\b", Options);


        // Suppress only the requested routine wording in the derived views.
        // The original Note.Body / ElementText are never edited.
        private static readonly Regex RoutineDiagnosis = new Regex(
            @"^(?:감염(?:위험(?:성)?)?|피부손상(?:위험(?:성)?)?|낙상위험(?:성)?|조직관류저하[:：]뇌|비효율적기도청결|비효과적기도청결|장폐색증?위험(?:성)?|출혈위험(?:성)?)$", Options);
        private static readonly Regex RoutineWithoutResult = new Regex(
            @"^(?:의식수준(?:을)?사정함|의식수준(?:의)?변화(?:가있는지)?관찰함|동공크기(?:를)?확인함|감염증상(?:이있는지)?확인함|bedridden상태임|시트(?:의)?주름(?:을)?펴줌|시트(?:를)?이용하여환자(?:를)?들어옮겨줌|욕창(?:을)?사정함|침대에발뒤꿈치(?:가)?닿지않게해줌|이동시팔꿈치(?:나|와|및)발꿈치(?:가)?끌리지않도록함|피부상태(?:를)?관찰함|피부(?:를)?깨끗하게해줌|욕창예방용매트리스(?:를)?적용해줌|엉덩이에바람통하게해줌|낙상고위험팔찌(?:를)?착용해줌|안전간호(?:를)?제공함|안전한환경(?:을)?제공함|침대난간(?:을)?올려줌|낙상위험(?:도)?(?:을)?(?:사정|평가|확인)함|glasgowcomascale(?:를)?측정함|chlorhexidinegargle(?:을)?해줌|침상안정중임|움직임(?:이)?제한됨|젖은기저귀(?:를)?갈아줌|욕창위험요인(?:이있는지)?확인함)$", Options);
        private static readonly Regex RoutineWithRequestedDetails = new Regex(
            @"^(?:(?:arterial|artery)line삽입부위(?:를)?관찰함|체온(?:을)?측정함|whitebloodcelldifferentialcount검사결과(?:를)?확인함|c[-‐–]?reactiveprotein검사결과(?:를)?확인함|자세(?:를)?변경해줌|젤패드(?:를)?적용함)(?:\([^\r\n]*\))?$", Options);
        private static readonly Regex RoutineIntracranialCheck = new Regex(
            @"^뇌내압상승증상(?:\([^)]*\))?(?:이)?있는지확인함$", Options);

        // Standalone diagnosis titles delimit the flattened BESTCare record.
        private static readonly Regex OtherDiagnosisTitle = new Regex(
            @"^(?:비효율적기도청결|비효과적기도청결|비효율적호흡양상|가스교환장애|출혈위험(?:성)?|조직관류저하(?::|：)?(?:뇌|신장|말초|심장)|신체기동성장애|활동지속성장애|영양불균형|배뇨장애|변비|설사|흡인위험(?:성)?|불안|만성통증|수면양상장애|고체온|저체온|체액과다|체액부족|자가간호결핍)(?:[.。])?$", Options);
        private static readonly Regex BareDiagnosisSuffix = new Regex(
            @"^(?:[가-힣]{1,35}(?:[:：][가-힣]{1,12})?)(?:위험(?:성)?|장애|결핍|불균형|저하|부족|과다|통증|감염)$", Options);

        private static bool IsBareDiagnosisTitle(string text)
        {
            string label = CompactRoutineText(text).Trim('[', ']', '<', '>', '(', ')', '-', '·', '•');
            return RoutineDiagnosis.IsMatch(label) || OtherDiagnosisTitle.IsMatch(label) ||
                BareDiagnosisSuffix.IsMatch(label);
        }

        private static readonly Regex PainEvidence = new Regex(
            @"급성\s*통증|진통제|통증\s*(?:사정|평가|완화|조절|호소|점수|강도|재평가|부위|확인)|(?<![a-z])(?:NRS|VAS|CPOT|analgesic[s]?)(?![a-z])", Options);
        private static readonly Regex MovementPlace = new Regex(
            @"혈관\s*조영실|희망관|(?:[A-Z]\s*[-‐–]\s*)?CT(?:\s*실)?|MRI|검사실|수술실|내시경실|투석실|영상의학과|(?:병실|병동|중환자실|응급실|회복실)|(?:[가-힣]{1,12}실)(?:로|에서|에)", Options);
        private static readonly Regex MovementVerb = new Regex(
            @"보냄|보내(?:줌|었|함)|돌아\s*옴|복귀(?:함|함을|됨)|귀실(?:함|됨)|(?:이동|전동|이송)(?:함|됨|하였|했|시행)|(?:검사|수술)\s*후\s*옴", Options);
        private static readonly Regex SpecimenMovement = new Regex(
            @"(?:검체|채혈\s*검체|혈액\s*검체|소변\s*검체|물품|약품)(?:를|을)?\s*(?:[^.!?\r\n]{0,35})?(?:보냄|보내|이송)", Options);
        internal static bool IsPatientMovement(string text)
        {
            return MovementVerb.IsMatch(text) && !SpecimenMovement.IsMatch(text) &&
                (MovementPlace.IsMatch(text) || Regex.IsMatch(text, @"환자.{0,40}(?:보냄|이송|이동)|(?:검사|수술).{0,30}(?:보냄|돌아\s*옴|복귀)|돌아\s*옴|귀실", Options));
        }

        // Requested boilerplate only: actual numeric findings and different event text remain visible.
        private static readonly Regex AdditionalRoutineWithoutResult = new Regex(
            @"^(?:가래있음|비효율적기도청결|tidalvolume확인함|suction시행함|secretion양상관찰함|폐음청진함|호흡수를측정함|호흡양상관찰함|흉부물리요법시행함|ABGA검사결과확인함|흉부X-ray영상확인함|욕창dressing함|젖은시트를갈아줌|젖은환의를갈아줌|장루가지고있음|장루통해gasout됨|장폐색증위험|장루주위피부상태관찰함|장루관찰함|장루합병증이있는지확인함|복부X-ray영상확인함|복부팽만감이있는지확인함|수술상처dressing상태임|출혈위험|활력징후측정함|출혈증상이있는지확인함|수술상처출혈이있는지확인함|배액량측정함|배액양상확인함|completebloodcount검사결과확인함|coagulationpanel검사결과확인함|호흡수(?:를)?측정함|호흡양상(?:을)?관찰함|분비물양상(?:을)?관찰함|secretion양상(?:을)?관찰함|흉부물리요법(?:을)?시행함|욕창(?:을)?드레싱함|젖은시트(?:를)?갈아줌|젖은환의(?:를)?갈아줌|장루(?:를)?가지고있음|장루(?:를)?통해gasout됨|장루주위피부상태(?:를)?관찰함|장루(?:를)?관찰함|장루합병증(?:이)?있는지확인함|복부팽만감(?:이)?있는지확인함|수술상처드레싱상태임|활력징후(?:를)?측정함|출혈증상(?:이)?있는지확인함|수술상처출혈(?:이)?있는지확인함|배액량(?:을)?측정함|배액양상(?:을)?확인함|(?:흉부|복부)x[-‐–]?ray영상(?:을)?확인함)$", Options);

        private static string CompactRoutineText(string text)
        {
            return Regex.Replace((text ?? "").Trim().TrimEnd('.', '。', '!', '?'), @"\s+", "");
        }

        internal static bool IsRoutineExcluded(string text)
        {
            string compact = CompactRoutineText(text);
            return RoutineDiagnosis.IsMatch(compact) || RoutineWithoutResult.IsMatch(compact) ||
                RoutineWithRequestedDetails.IsMatch(compact) || RoutineIntracranialCheck.IsMatch(compact) ||
                AdditionalRoutineWithoutResult.IsMatch(compact);
        }

        internal static bool HasFallRiskDiagnosis(string body)
        {
            bool inDiagnosis = false;
            bool sawSection = false;
            foreach (string source in SplitStatements(body))
            {
                string text = source.Trim();
                if (text.Length == 0) continue;
                Match heading = Diagnosis.Match(text);
                if (heading.Success)
                {
                    inDiagnosis = true;
                    sawSection = true;
                    text = heading.Groups[1].Value;
                    if (FallRisk.IsMatch(text) && !FallRiskNarrative.IsMatch(text)) return true;
                    continue;
                }
                else if (Assessment.IsMatch(text) || Intervention.IsMatch(text))
                {
                    inDiagnosis = false;
                    sawSection = true;
                    continue;
                }
                // The flattened BESTCare view presents these diagnosis titles as standalone sentences.
                if ((!sawSection || inDiagnosis) && BareFallRiskDiagnosis.IsMatch(text)) return true;
                if (inDiagnosis && RelatedFallRiskDiagnosis.IsMatch(text) && !FallRiskNarrative.IsMatch(text)) return true;
            }
            return false;
        }

        private static readonly Regex Transfusion = new Regex(@"수\s*혈|(?<![a-z])transfus(?:e[ds]?|ing|ions?)(?![a-z])", Options);

        internal static bool IsTransfusionChart(string text)
        {
            return text != null && Transfusion.IsMatch(text);
        }

        internal static IEnumerable<Classification> Classify(string body, bool omitOther = false)
        {
            omitOther = omitOther || IsTransfusionChart(body);
            return ClassifyStatements(body).Where(item => !omitOther || item.Category != OtherCategory);
        }

        private static readonly Regex InfectionDiagnosis = new Regex(
            @"^(?:(?:.{1,120}관련된\s*)?감염\s*(?:(?:의\s*)?위험(?:성)?)?)$", Options);
        private static readonly Regex AntibioticDocumented = new Regex(
            @"항생제\s*(?:를|을|가|은|는)?\s*(?:투여|투약)\s*(?:중(?:임|이다|에\s*있음)?|함|했(?:음|다)|하였(?:음|다)|시행\s*함|완료(?:함|됨)?|됨)(?=\s|[.。!?,;(:：)]|$)", Options);
        private static readonly Regex AntibioticNotOngoing = new Regex(
            @"(?:투여|투약)\s*중\s*(?:단|지|아님|아니|이지\s*않)|(?:투여|투약)\s*(?:안\s*함|하지\s*않|보류|예정|계획|금지)|미\s*(?:투여|투약)|항생제.{0,30}(?:중단|중지|D\s*/\s*C|discontinued|held)", Options);
        private static readonly Regex ExplicitIntervention = new Regex(
            @"^\s*[\[<(]*\s*(?:간호\s*(?:행위|중재|수행)|중재)\s*(?:[:：\]>)]\s*|$)", Options);
        private static readonly Regex ExplicitNonIntervention = new Regex(
            @"^\s*[\[<(]*\s*(?:간호\s*(?:계획|교육|평가|목표)|사정|간호\s*사정)\s*(?:[:：\]>)]\s*|$)", Options);

        // A missing marker belongs to the derived report, never the original chart.
        // BESTCare may flatten diagnosis and intervention labels; section 0 accepts
        // actual administration or ongoing statements beneath an identified diagnosis, but not assessments.
        // A note gets one missing marker only if no eligible infection intervention was documented.
        internal static IEnumerable<Classification> AntibioticChecks(string body)
        {
            string infection = null;
            string firstInfection = null;
            bool found = false;
            int section = 0; // 0 flattened/unknown, 1 intervention, 2 other explicit section
            bool pendingHeading = false;
            foreach (string source in SplitStatements(body))
            {
                string trimmed = source.Trim();
                if (trimmed.Length == 0) continue;
                Match heading = Diagnosis.Match(trimmed);
                string label = (heading.Success ? heading.Groups[1].Value : trimmed).Trim().Trim('[', ']', '<', '>', '(', ')', '.', '。', ' ', '-', '·', '•');
                bool bareInfection = InfectionDiagnosis.IsMatch(label);
                bool boundary = heading.Success || pendingHeading || bareInfection ||
                    AcutePainHeading.IsMatch(trimmed) || IsBareDiagnosisTitle(trimmed);
                if (boundary)
                {
                    infection = bareInfection ? label : null;
                    if (infection != null && firstInfection == null) firstInfection = infection;
                    section = 0;
                    pendingHeading = heading.Success && label.Length == 0;
                    continue;
                }
                Match action = ExplicitIntervention.Match(trimmed);
                Match other = ExplicitNonIntervention.Match(trimmed);
                if (action.Success) section = 1;
                else if (other.Success) section = 2;
                if (infection == null || section == 2) continue;
                string content = action.Success ? trimmed.Substring(action.Length) : trimmed;
                if (AntibioticDocumented.IsMatch(content) && !AntibioticNotOngoing.IsMatch(content) &&
                    !MedicationNotGiven.IsMatch(content))
                {
                    found = true;
                    yield return new Classification { Category = OtherCategory, Diagnosis = infection, Text = source,
                        State = "", MedicationAdministration = true };
                }
            }
            if (firstInfection != null && !found) yield return MissingAntibiotic(firstInfection);
        }

        private static Classification MissingAntibiotic(string diagnosis)
        {
            return new Classification { Category = OtherCategory, Diagnosis = diagnosis,
                Text = "항생제 투여: 기재없음", State = "자동 점검 표시 (원문 없음)", Review = true };
        }

        internal static Classification[] ClassifyForReport(string body, bool omitOther)
        {
            var items = Classify(body, omitOther).ToList();
            // Merge the pain category, avoiding only cross-category duplicates.
            // Repeated original statements within a single category are preserved.
            var originalPca = items.Where(x => x.Category == 1).ToList();
            foreach (var item in items.Where(x => x.Category == PainCategory).ToArray())
            {
                if (AcuteDiagnosisTitle.IsMatch(item.Text.Trim().TrimEnd('.', '。')) || Diagnosis.IsMatch(item.Text.Trim()))
                {
                    items.Remove(item);
                    continue;
                }
                var existing = originalPca.FirstOrDefault(x => x.Text == item.Text &&
                    x.Diagnosis == item.Diagnosis && x.Section == item.Section);
                if (existing != null)
                {
                    existing.MedicationAdministration |= item.MedicationAdministration;
                    existing.Review |= item.Review;
                    originalPca.Remove(existing);
                    items.Remove(item);
                }
                else item.Category = 1;
            }
            foreach (var check in AntibioticChecks(body))
            {
                // The positive statement is usually already in Other. Preserve it
                // verbatim, and only add an extra entry when it was not emitted.
                if (check.Review || !items.Any(x => x.Category == OtherCategory && x.Text == check.Text))
                    items.Add(check);
            }
            return items.ToArray();
        }

        private static readonly Regex PressureSiteCheck = new Regex(@"^\s*욕창\s*(?:부위|위치)(?:를|을)?\s*(?:확인|사정|관찰)\s*함(?:\s*[.。]|\s*\(|\s*$)", Options);
        private static readonly Regex AcuteDiagnosisTitle = new Regex(@"^(?:(?:.{1,120}관련된\s*)?급성\s*통증)$", Options);

        private static readonly Regex PainSpecificMain = new Regex(
            @"(?:급성\s*통증|통증\s*(?:이|을|의)?\s*(?:있음|없음|양상|사정|평가|완화|조절|호소|점수|강도|재평가|부위|확인|인정|관찰)|진통제|(?<![a-z])(?:NRS|VAS|CPOT|analgesic[s]?)(?![a-z])|안위\s*(?:를)?\s*제공)", Options);
        internal static bool IsPainSpecific(string text)
        {
            string main = ShiftComparison.MainText(text);
            return PainSpecificMain.IsMatch(main) || PainEvidence.IsMatch(main);
        }

        private static readonly Regex GenericPainMedication = new Regex(
            @"처방에\s*의해\s*(?:약물|약제)(?:을|를)?\s*(?:투여|투약)", Options);
        internal static bool IsContextSensitiveMedication(string text)
        {
            return GenericPainMedication.IsMatch(ShiftComparison.MainText(text));
        }

        private static bool NextDiagnosisIsPain(string[] statements, int index)
        {
            for (int i = index + 1; i < statements.Length; i++)
            {
                string text = statements[i].Trim();
                var heading = Diagnosis.Match(text);
                string label = (heading.Success ? heading.Groups[1].Value : text).Trim().Trim('[', ']', '<', '>', '(', ')', '.', '。', ' ');
                if (heading.Success && label.Length == 0) continue;
                if (AcuteDiagnosisTitle.IsMatch(label)) return true;
                if (heading.Success || IsBareDiagnosisTitle(text)) return false;
            }
            return false;
        }

        private static IEnumerable<Classification> ClassifyStatements(string body)
        {
            string diagnosis = "";
            int section = 0;
            int position = 0, lastPca = -10, lastAcute = -10;
            bool catheterContext = false;
            bool pendingHeading = false;
            string[] statements = SplitStatements(body).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            bool precedingPainAssessment = false;
            for (int statementIndex = 0; statementIndex < statements.Length; statementIndex++)
            {
                string source = statements[statementIndex];
                position++;
                string text = source;
                string trimmed = text.Trim();
                var heading = Diagnosis.Match(trimmed);
                string title = (heading.Success ? heading.Groups[1].Value : trimmed).Trim().Trim('<', '>', '[', ']', '(', ')', '.', '。', ' ', '-', '·', '•');
                bool isHeading = heading.Success || pendingHeading || AcuteDiagnosisTitle.IsMatch(title) ||
                    InfectionDiagnosis.IsMatch(title) || IsBareDiagnosisTitle(trimmed);
                if (isHeading)
                {
                    diagnosis = title;
                    pendingHeading = heading.Success && title.Length == 0;
                    section = 0;
                    lastPca = -10;
                    lastAcute = AcuteDiagnosisTitle.IsMatch(diagnosis) ? position : -10;
                    catheterContext = false;
                    precedingPainAssessment = false;
                    if (pendingHeading) continue;
                }
                var assessment = Assessment.Match(trimmed);
                var intervention = Intervention.Match(trimmed);
                var explicitAction = ExplicitIntervention.Match(trimmed);
                if (assessment.Success) section = 1;
                else if (explicitAction.Success) section = 2;
                else if (intervention.Success) section = 3;
                string content = assessment.Success ? trimmed.Substring(assessment.Length) :
                    intervention.Success ? trimmed.Substring(intervention.Length) :
                    heading.Success ? heading.Groups[1].Value : trimmed;
                if (content.Length == 0) continue;
                string main = ShiftComparison.MainText(content);
                bool painSpecific = IsPainSpecific(main);
                bool nextPain = !isHeading && section != 2 && section != 3 &&
                    (painSpecific || (precedingPainAssessment && IsContextSensitiveMedication(main))) &&
                    NextDiagnosisIsPain(statements, statementIndex);
                if (!isHeading) precedingPainAssessment = painSpecific && nextPain;
                // Filter before both category and Other emission; retain heading context above.
                if (IsRoutineExcluded(content) || IsTransfusionChart(text)) continue;
                // Patient transfers are events, not part of a preceding pain diagnosis.
                if (IsPatientMovement(content))
                {
                    yield return new Classification { Category = OtherCategory, Text = text, Diagnosis = diagnosis, Section = section,
                        State = "", PatientMovement = true };
                    continue;
                }
                var matches = new List<int>();
                for (int i = 0; i < Rules.Length; i++)
                    if (i != 8 && Rules[i].IsMatch(main)) matches.Add(i);
                if (catheterContext && matches.Count == 0 && CatheterDetail.IsMatch(content)) matches.Add(9);
                if (content.Length != 0) catheterContext = matches.Contains(9);
                if (!heading.Success && Rules[6].IsMatch(diagnosis) && RenalContext.IsMatch(text) && !matches.Contains(6))
                    matches.Add(6);
                if (matches.Contains(1)) lastPca = position;
                bool contextualPca = !matches.Contains(1) && Clamp.IsMatch(text) &&
                    (position - lastPca <= 2 || position - lastAcute <= 3 || AcutePain.IsMatch(text)) &&
                    !matches.Any(category => category == 4 || category == 5 || category == 7 || category == 9);
                if (contextualPca) matches.Add(1);
                bool nebulizer = Nebulizer.IsMatch(text);
                bool medication = !MedicationNotGiven.IsMatch(text) &&
                    ((nebulizer && NebulizerGiven.IsMatch(text)) ||
                    (MedicationGiven.IsMatch(text) && (nebulizer || !matches.Contains(3) || MedicationClue.IsMatch(text))));
                string[] skin = !isHeading && PressureSiteCheck.IsMatch(content)
                    ? new[] { text }
                    : !isHeading && section != 2 && section != 3
                    ? ObservedSkin(assessment.Success ? trimmed.Substring(assessment.Length) : text, section == 1).ToArray()
                    : new string[0];
                bool review = matches.Count + (skin.Length == 0 ? 0 : 1) > 1;
                // Keep device-specific findings in their original category; pain medication
                // and pain interventions belong to the dedicated pain section.
                bool acute = AcuteDiagnosisTitle.IsMatch(diagnosis);
                bool pain = (acute || nextPain) && section != 3 &&
                    (painSpecific || (medication && matches.Count == 0 && skin.Length == 0) ||
                        (section == 2 && matches.Count == 0 && skin.Length == 0 &&
                            !Rules[8].IsMatch(main) && !Regex.IsMatch(main, @"Levin|금식|oozing|경관영양|장음|기도흡인", Options)));
                if (painSpecific && (acute || nextPain)) matches.Remove(2);
                if (pain)
                    yield return new Classification { Category = PainCategory, Text = text, Diagnosis = diagnosis, Section = section, State = "", MedicationAdministration = medication };
                else if (medication)
                    yield return new Classification { Category = OtherCategory, Text = text, Diagnosis = diagnosis, Section = section, State = "", MedicationAdministration = true };
                if (!pain && !medication && matches.Count == 0 && skin.Length == 0)
                {
                    yield return new Classification { Category = OtherCategory, Text = text, Diagnosis = diagnosis, Section = section, State = "",
                        Review = (trimmed.StartsWith("간호진단", StringComparison.Ordinal) && !heading.Success) ||
                            (!intervention.Success && (RenalContext.IsMatch(text) || text.IndexOf("catheter", StringComparison.OrdinalIgnoreCase) >= 0)) };
                    continue;
                }
                foreach (string finding in skin)
                    yield return new Classification { Category = 8, Text = finding, Diagnosis = diagnosis, Section = section, State = "", Review = review };
                foreach (int category in matches)
                {
                    string state = "";
                    if (category != 6 && category != 2 && matches.Count == 1)
                        state = ReadExplicitState(text);
                    yield return new Classification { Category = category, Text = text, Diagnosis = diagnosis, Section = section, Review = review || contextualPca, State = state };
                }
            }
        }

        private static bool OutsideDetails(string text, int index)
        {
            int depth = 0;
            for (int i = 0; i < index; i++)
            {
                if (text[i] == '(' || text[i] == '（') depth++;
                else if ((text[i] == ')' || text[i] == '）') && depth > 0) depth--;
            }
            return depth == 0;
        }

        private static IEnumerable<string> ObservedSkin(string text, bool isAssessment)
        {
            var findings = Rules[8].Matches(text).Cast<Match>().Where(m => OutsideDetails(text, m.Index)).ToArray();
            for (int i = 0; i < findings.Length; i++)
            {
                int start = i == 0 ? 0 : findings[i].Index;
                int end = i + 1 == findings.Length ? text.Length : findings[i + 1].Index;
                string fragment = text.Substring(start, end - start).Trim(' ', '\t', ',', ';', '·');
                if (SkinAbsent.IsMatch(fragment) || SkinPrevention.IsMatch(fragment)) continue;
                if (SkinPresent.IsMatch(fragment) || (!SkinCare.IsMatch(fragment) && (isAssessment || SkinLocation.IsMatch(fragment))))
                    yield return fragment;
            }
        }

        private static string ReadExplicitState(string text)
        {
            var evidence = new List<string>();
            if (Negated.IsMatch(text)) evidence.Add("부정 표현");
            if (Planned.IsMatch(text)) evidence.Add("예정 표현");
            if (Removed.IsMatch(text)) evidence.Add("제거 표현");
            if (Maintained.IsMatch(text)) evidence.Add("유지 표현");
            if (!Negated.IsMatch(text) && Applied.IsMatch(text)) evidence.Add("적용 표현");
            if (evidence.Count == 1) return evidence[0];
            return evidence.Count > 1 ? "상태 표현 확인 필요" : "";
        }

        internal static int Shift(DateTime stamp)
        {
            TimeSpan time = stamp.TimeOfDay;
            if (time < TimeSpan.FromHours(7) || time >= TimeSpan.FromMinutes(22 * 60 + 30)) return 0;
            return time < TimeSpan.FromHours(15) ? 1 : 2;
        }
    }
}
