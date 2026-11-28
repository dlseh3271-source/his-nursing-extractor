using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace HisNursing
{
    internal sealed class Classification
    {
        internal int Category;
        internal string Diagnosis, Text, State;
        internal bool Review;
    }

    internal static class Classifier
    {
        internal static readonly string[] Categories = {
            "신체보호대 적용", "PCA", "Pupil size / Reflex / GCS", "산소 / Ventilator",
            "Foley catheter", "Drain", "조직관류저하: 신장", "Intubation / 인공기도",
            "피부손상 / 피부손상위험", "혈관 카테터", "기타 간호기록"
        };

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex[] Rules = {
            new Regex(@"신체\s*보호대|(?<![a-z])restraints?(?![a-z])", Options),
            new Regex(@"(?<![a-z])PCA(?![a-z])|자가\s*통증\s*조절", Options),
            new Regex(@"pupils?|light\s*reflex|동공|대광\s*반사|(?<![a-z])GCS(?![a-z])|의식\s*수준", Options),
            new Regex(@"room\s*air|nasal\s*cannula|simple\s*mask|reservoir\s*mask|산소|인공\s*호흡기|ventilator|(?<![a-z])(?:HFNC|FiO[2₂]|PEEP)(?![a-z])", Options),
            new Regex(@"foley|유치\s*도뇨관|유치\s*카테터", Options),
            new Regex(@"(?<![a-z])(?:drains?|hemovac|EVD|PCD)(?![a-z])|배액\s*관", Options),
            new Regex(@"(?:신장|신조직|renal).{0,18}(?:조직\s*)?관류|조직\s*관류.{0,20}(?:신장|신조직|renal)", Options),
            new Regex(@"endotracheal\s*tube|(?<![a-z])(?:E[- ]?tube|ETT|intubation|tracheostomy|T[- ]?cannula)(?![a-z])|인공\s*기도|기관\s*(?:삽관|절개관)|cuff\s*pressure", Options),
            new Regex(@"피부\s*(?:손상|발적)|욕창|pressure\s*(?:injur(?:y|ies)|ulcer)|(?<![a-z])dressing(?![a-z])", Options),
            new Regex(@"중심\s*정맥관|말초\s*동맥관|혈관\s*카테터|central\s*line|arterial\s*catheter|(?<![a-z])(?:CVC|PICC|A[- ]?line)(?![a-z])", Options)
        };
        private static readonly Regex Diagnosis = new Regex(@"^\s*(?:간호\s*진단|진단)\s*[:：]\s*(.+)$");
        private static readonly Regex Intervention = new Regex(@"^\s*(?:간호\s*중재|중재|간호\s*수행)\s*[:：]");
        private static readonly Regex SentenceBoundary = new Regex(@"[\r\n]+|(?<=[.!?。])\s+(?!\d)");
        private static readonly Regex RenalContext = new Regex(@"신기능|신장|소변\s*량|투석|(?<![a-z])(?:HD|CRRT)(?![a-z])", Options);
        private static readonly Regex Risk = new Regex(@"피부\s*손상\s*위험|risk\s+(?:for|of)", Options);
        private static readonly Regex Negated = new Regex(@"미\s*적용|미\s*유지|미\s*삽입|적용\s*(?:하지\s*)?않|없음|not\s+(?:started|applied|in\s+place)|\bno\s+(?:PCA|Foley|drain|restraint)", Options);
        private static readonly Regex Planned = new Regex(@"예정|계획|\bplan(?:ned)?\b", Options);
        private static readonly Regex Removed = new Regex(@"제거(?:함|됨|하였|했|한|[.。]|\s*$)|발관(?:함|됨|[.。]|\s*$)|\b(?:removed|discontinued|extubated)\b", Options);
        private static readonly Regex Maintained = new Regex(@"유지\s*중|유지\s*함|유지\s*됨|적용\s*중|in\s+place|running", Options);
        private static readonly Regex Applied = new Regex(@"삽입(?:함|됨|했)|적용(?:함|됨|했)|\b(?:inserted|started|applied)\b", Options);

        internal static IEnumerable<Classification> Classify(string body)
        {
            string diagnosis = "";
            foreach (var source in SentenceBoundary.Split(body))
            {
                if (string.IsNullOrWhiteSpace(source)) continue;
                string text = source;
                var heading = Diagnosis.Match(text.Trim());
                if (heading.Success) diagnosis = heading.Groups[1].Value;
                if (text.Trim().StartsWith("간호진단", StringComparison.Ordinal) && !heading.Success)
                {
                    diagnosis = "";
                    yield return new Classification { Category = 10, Text = text, Review = true, Diagnosis = "", State = "" };
                    continue;
                }
                var matches = new List<int>();
                for (int i = 0; i < Rules.Length; i++)
                    if (Rules[i].IsMatch(text)) matches.Add(i);
                if (!heading.Success && Rules[6].IsMatch(diagnosis) && RenalContext.IsMatch(text) && !matches.Contains(6))
                    matches.Add(6);
                bool review = matches.Count > 1;
                if (matches.Count == 0)
                {
                    yield return new Classification { Category = 10, Text = text, Diagnosis = diagnosis, State = "",
                        Review = !Intervention.IsMatch(text) && (RenalContext.IsMatch(text) || text.IndexOf("catheter", StringComparison.OrdinalIgnoreCase) >= 0) };
                    continue;
                }
                foreach (int category in matches)
                {
                    string state = "";
                    if (category == 8 && Risk.IsMatch(text)) state = "위험 표현";
                    else if (category != 6 && category != 2 && matches.Count == 1)
                        state = ReadExplicitState(text);
                    yield return new Classification { Category = category, Text = text, Diagnosis = diagnosis, Review = review, State = state };
                }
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
