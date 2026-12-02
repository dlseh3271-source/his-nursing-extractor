using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HisNursing
{
    // Compare statements, not their ordinal positions. Suggestions are local review
    // hints only; a different chart is never evidence of the patient's actual state.
    internal static class ShiftComparison
    {
        private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Prefix = new Regex(@"^\s*[\[<(]?\s*(?:간호\s*(?:진단(?:명)?|사정|행위|중재|수행|계획|교육|평가|목표)|사정|중재)\s*[:：\]>)]\s*", Opt);
        private static readonly Regex Arterial = new Regex(@"(?<![a-z])(?:a\s*[-‐–]?\s*line|arter(?:ial|y)\s*(?:line|catheter))(?![a-z])|동맥\s*(?:라인|카테터|관)", Opt);
        private static readonly Regex Central = new Regex(@"(?<![a-z])(?:c\s*[-‐–]?\s*line|cvc|central\s*(?:line|venous\s*catheter))(?![a-z])|중심\s*정맥\s*관", Opt);
        private static readonly Regex Vent = new Regex(@"(?<![a-z])vent(?:ilator)?(?![a-z])|인공\s*호흡기", Opt);
        private static readonly Regex Mode = new Regex(@"(?<![a-z])(?:vent(?:ilator)?\s*)?mode\s*[:：=]?\s*(?<v>[a-z][a-z0-9+/-]*(?:\s*/\s*[a-z][a-z0-9+/-]*)?|[가-힣]+)", Opt);
        private static readonly Regex KnownMode = new Regex(@"(?<![a-z])(?:PC\s*/\s*AC|VC\s*/\s*AC|A\s*/\s*C|PCV|VCV|PSV|SIMV(?:\s*[-/]\s*(?:PC|VC))?|CPAP|PRVC|APRV|AC\s*/\s*(?:PC|VC)|SPONT)(?![a-z])", Opt);
        private static readonly Regex Field = new Regex(@"(?<k>삽입\s*부위|부위|위치|종류|규격|크기|깊이|길이|삽입일)\s*[:：=]?\s+(?<v>[^,;()\r\n]+?)(?=\s+(?:삽입\s*부위|부위|위치|종류|규격|크기|깊이|길이|삽입일)\s*[:：=]?|[,;()]|$)|(?<k>삽입\s*부위|부위|위치|종류|규격|크기|깊이|길이|삽입일)\s*[:：=]\s*(?<v>[^,;()\r\n]+)", Opt);
        private static readonly Regex Anatomy = new Regex(@"(?<![a-z])(?:(?:Lt|Rt|left|right)\.?\s*)?(?:dorsalis(?:\s+pedis)?|dosalis|radial|femoral|brachial|jugular|subclavian|sacrum|coccyx|heel|buttock|trochanter|IJV)(?![a-z])|(?:좌측|우측)?\s*(?:천골|미골|발뒤꿈치|엉덩이)", Opt);
        private static readonly Regex Uncertain = new Regex(@"(?:미상|불명|확인\s*필요|기재\s*없음|없음|아님|예정|계획|중단|제거|발관|보류)|\b(?:unknown|none|not|removed|discontinued|planned)\b", Opt);
        private static readonly Regex Parameter = new Regex(@"(?:FiO[2₂]|PEEP|PS|PIP|TV|VT|RR|I:E|PC|Pinsp|Ti)\s*[:：=]?\s*[\d.]+%?", Opt);
        private static readonly Regex Parentheses = new Regex(@"\([^()]*\)", Opt);
        private static readonly Regex AntibioticRecord = new Regex(
            @"항생제\s*(?:를|을|가)?\s*(?:투여|투약)\s*(?:함|하였음|중(?:임)?|완료(?:함)?|[:：]\s*기재없음)", Opt);
        private static readonly Regex NeuroGcs = new Regex(@"(?<![a-z])GCS(?![a-z])|Glasgow\s*Coma\s*Scale", Opt);
        private static readonly Regex NeuroPupil = new Regex(@"pupil|동공", Opt);
        private static readonly Regex NeuroReflex = new Regex(@"reflex|빛\s*반사|대광\s*반사", Opt);
        private static readonly Regex NeuroPower = new Regex(@"사지\s*근력|상지\s*근력|하지\s*근력|muscle\s*(?:power|strength)", Opt);
        private static readonly Regex PainScore = new Regex(@"(?<![a-z])(?:NRS|VAS|CPOT)(?![a-z])", Opt);

        internal sealed class AlignedRow
        {
            internal readonly Classification[] Items = new Classification[3];
            internal bool Different;
            internal string Suggestion;
        }

        private static string Plain(string text)
        {
            return Prefix.Replace((text ?? "").Trim(), "").Trim();
        }

        // Narrow, explicit spelling equivalences, not general fuzzy matching.
        // Preserve left/right, anatomical distinctions, numbers and original text.
        private static string CanonicalSite(string value, bool arterial)
        {
            value = Regex.Replace(value, @"\b(?:cheeck|cheek)\b", "cheek", Opt);
            value = Regex.Replace(value, @"\b(?:kness|knees)\b", "knee", Opt);
            value = Regex.Replace(value, @"\bboth\s+arms?\b", "both arm", Opt);
            if (arterial)
                value = Regex.Replace(value, @"\b(?:dorslis|dosalis|dorsalis|dorsal)(?:\s+pedis)?\b", "dorsalis", Opt);
            value = Regex.Replace(value, @"\b(?:right|rt)\.?(?![a-z])", "rt", Opt);
            value = Regex.Replace(value, @"\b(?:left|lt)\.?(?![a-z])", "lt", Opt);
            return value;
        }

        internal static string Canonical(string text)
        {
            text = Plain(text).Replace('（', '(').Replace('）', ')').Replace('：', ':').Replace('，', ',');
            bool arterial = Arterial.IsMatch(text);
            text = Site.Replace(text, m =>
            {
                Group value = m.Groups["v"];
                return m.Value.Substring(0, value.Index - m.Index) +
                    CanonicalSite(value.Value, arterial) +
                    m.Value.Substring(value.Index - m.Index + value.Length);
            });
            text = Arterial.Replace(text, "aline");
            text = Central.Replace(text, "cline");
            text = Vent.Replace(text, "ventilator");
            text = Regex.Replace(text, @"항생제\s*(?:를|을)?\s*(?:투여|투약)", "항생제투여", Opt);
            text = Regex.Replace(text, @"(?:유지|적용)\s*중(?:임|이다)?", m => m.Value.StartsWith("유지", StringComparison.Ordinal) ? "유지중" : "적용중", Opt);
            text = Regex.Replace(text, @"\b(Lt|Rt)\.", "$1", Opt);
            return Regex.Replace(text.Trim().TrimEnd('.', '。'), @"\s+", "").ToLowerInvariant();
        }

        internal static string MainText(string text)
        {
            string main = Plain(text).TrimEnd('.', '。', '!', '?', ' ', '\t', '\r', '\n');
            // Completed Korean action followed by detail: the key ends before the
            // first detail group, even when quoted/free text follows its closing parenthesis.
            int first = main.IndexOfAny(new[] { '(', '（' });
            if (first > 0)
            {
                string prefix = main.Substring(0, first).TrimEnd();
                if (Regex.IsMatch(prefix, @"(?:함|임|됨|있음|없음|줌|못함|보임|생김|옴|보냄|[:：])$", Opt))
                    return prefix.TrimEnd(' ', ':', '：', '.', '。');
            }
            // Strip whole trailing detail groups, including nested unit labels such as (cm).
            while (main.Length != 0 && (main[main.Length - 1] == ')' || main[main.Length - 1] == '）'))
            {
                int depth = 0, start = -1;
                for (int i = main.Length - 1; i >= 0; i--)
                {
                    char ch = main[i];
                    if (ch == ')' || ch == '）') depth++;
                    else if (ch == '(' || ch == '（')
                    {
                        depth--;
                        if (depth == 0) { start = i; break; }
                    }
                }
                if (start <= 0 || depth != 0) break;
                string remaining = main.Substring(0, start).TrimEnd(' ', '\t', '\r', '\n', '.', '。');
                if (remaining.Length == 0) break;
                main = remaining;
            }
            return main.TrimEnd(' ', ':', '：');
        }

        internal static string MainKey(string text)
        {
            return Canonical(MainText(text));
        }

        private static bool SameMain(Classification a, Classification b)
        {
            if (a.PatientMovement || b.PatientMovement || a.Category != b.Category) return false;
            string key = MainKey(a.Text);
            return key.Length != 0 && key == MainKey(b.Text);
        }

        private static string Subject(Classification item)
        {
            string text = Plain(item.Text);
            if (item.Category == 9)
            {
                // Do not equate distinct catheter types or a sentence naming several lines.
                var names = new List<string>();
                if (Arterial.IsMatch(text)) names.Add("A-line");
                if (Central.IsMatch(text)) names.Add("CVC");
                if (Regex.IsMatch(text, @"(?<![a-z])PICC(?![a-z])", Opt)) names.Add("PICC");
                return names.Count == 1 ? names[0] : "";
            }
            if (item.Category == 3 && Vent.IsMatch(text)) return "Vent";
            if (item.Category == 8 && Regex.IsMatch(text, @"욕창|pressure\s*(?:injury|ulcer)", Opt)) return "욕창";
            if (item.Category == 8)
            {
                Match skin = Regex.Match(text, @"redness|erosion|crust|ecchymosis|erythema|abrasion|excoriation|laceration|blister|eschar|maceration|bruis(?:e|ing)|발적|미란|가피|상처|수포|찰과상|홍반|열상|짓무름|멍", Opt);
                return skin.Success ? skin.Value.ToLowerInvariant() : "기록";
            }
            if (item.Category == 4 && Regex.IsMatch(text, @"Foley|유치\s*도뇨관", Opt)) return "Foley";
            if (item.Category == 5)
            {
                Match drain = Regex.Match(text, @"JP\s*[- ]?\s*drain|Hemovac|PCD|EVD|배액\s*관|drain", Opt);
                return drain.Success ? drain.Value : "";
            }
            if (item.Category == 7)
            {
                Match airway = Regex.Match(text, @"ETT|E[- ]?tube|기관내관|tracheostomy|기관절개관|T[- ]?cannula", Opt);
                return airway.Success ? airway.Value : "";
            }
            if (item.Category == 0) return "신체보호대";
            if (item.Category == 1 && Regex.IsMatch(text, @"PCA|PCEA|무통", Opt)) return "PCA";
            if (item.Category == Classifier.OtherCategory && AntibioticRecord.IsMatch(text)) return "항생제 투여";
            if (item.Category == 2)
            {
                var labels = new[] { NeuroGcs, NeuroPupil, NeuroReflex, NeuroPower };
                var names = new[] { "GCS", "Pupil", "Reflex", "사지근력" };
                var hits = Enumerable.Range(0, labels.Length).Where(i => labels[i].IsMatch(text)).ToArray();
                if (hits.Length == 1) return names[hits[0]];
            }
            if (item.Category == 1 && PainScore.IsMatch(text)) return PainScore.Match(text).Value.ToUpperInvariant();
            if (item.PatientMovement || item.MedicationAdministration) return "";
            return "기록";
        }

        private static string ModeValue(string text)
        {
            var explicitMode = Mode.Match(text);
            if (explicitMode.Success && !Uncertain.IsMatch(explicitMode.Groups["v"].Value))
                return explicitMode.Groups["v"].Value.Trim();
            var known = KnownMode.Match(text);
            return known.Success ? known.Value.Trim() : "";
        }

        private static readonly Regex Dimensions = new Regex(
            @"(?<k>가로|세로|깊이|길이|크기)\s*(?:\(\s*(?<u>cm|mm)\s*\))?\s*[:：=]\s*(?<v>\d+(?:\.\d+)?)(?:\s*(?<unit>cm|mm))?(?=\s*(?:[,;)]|$))", Opt);

        private static Dictionary<string, string> Fields(Classification item)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            string text = Plain(item.Text);
            string subject = Subject(item);
            if (subject.Length == 0 || subject == "항생제 투여" || Uncertain.IsMatch(text) ||
                new[] { "GCS", "Pupil", "Reflex", "사지근력", "NRS", "VAS", "CPOT" }.Contains(subject)) return fields;
            if (subject == "Vent")
            {
                string mode = ModeValue(text);
                if (mode.Length != 0) fields["mode"] = mode;
                return fields; // FiO2 and all other ventilator settings are never suggested.
            }
            foreach (Match m in Field.Matches(text))
            {
                string key = Regex.Replace(m.Groups["k"].Value, @"\s+", "");
                if (key == "위치" || key == "삽입부위") key = "부위";
                string value = m.Groups["v"].Value.Trim().TrimEnd('.', '。');
                if (value.Length == 0 || value.Length > 70 || Uncertain.IsMatch(value) ||
                    Regex.IsMatch(value, @"확인함|관찰함|사정함|유지중|유지함|적용함|투여함", Opt)) continue;
                string prior;
                if (fields.TryGetValue(key, out prior) && Canonical(prior) != Canonical(value))
                    fields[key] = ""; // ambiguous repeated value
                else fields[key] = value;
            }
            // Unit labels may themselves be parenthesized inside the detail group.
            foreach (Match m in Dimensions.Matches(text))
            {
                string unit = m.Groups["unit"].Success ? m.Groups["unit"].Value : m.Groups["u"].Value;
                if (unit.Length == 0) continue;
                string key = m.Groups["k"].Value;
                string value = m.Groups["v"].Value + " " + unit;
                string previous;
                if (fields.TryGetValue(key, out previous) && Canonical(previous) != Canonical(value))
                    fields[key] = "";
                else fields[key] = value;
            }
            string explicitSite = SiteValue(item);
            if (explicitSite.Length != 0) fields["부위"] = explicitSite;
            if (!fields.ContainsKey("부위"))
            {
                var sites = Anatomy.Matches(text).Cast<Match>().Select(x => x.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (sites.Length == 1) fields["부위"] = sites[0];
            }
            return fields;
        }

        private static string Core(Classification item)
        {
            string text = MainText(item.Text);
            string subject = Subject(item);
            if (subject.Length == 0) return Canonical(text);
            if (new[] { "항생제 투여", "GCS", "Pupil", "Reflex", "사지근력", "NRS", "VAS", "CPOT" }.Contains(subject))
                return subject;
            // Only strip recognized detail fragments, not an unrelated intervention or a negation.
            text = Parentheses.Replace(text, m => Field.IsMatch(m.Value) || Anatomy.IsMatch(m.Value) ||
                (subject == "Vent" && (Mode.IsMatch(m.Value) || KnownMode.IsMatch(m.Value) || Parameter.IsMatch(m.Value))) ? "" : m.Value);
            if (subject == "Vent")
            {
                text = Mode.Replace(text, "");
                text = KnownMode.Replace(text, "");
                text = Parameter.Replace(text, "");
            }
            else
            {
                text = Field.Replace(text, m => Regex.IsMatch(m.Groups["v"].Value, @"확인함|관찰함|사정함|유지중|유지함|적용함", Opt) ? m.Value : "");
                if (subject != "기록") text = Anatomy.Replace(text, "");
            }
            return Canonical(text.Trim(' ', ',', ';', '(', ')', '.'));
        }

        private static string Context(Classification item)
        {
            string value = Canonical(item.Diagnosis ?? "");
            if (Regex.IsMatch(value, @"^(?:감염|감염(?:의)?위험(?:성)?)$", Opt)) return "감염";
            return value;
        }

        private static bool Compatible(Classification a, Classification b)
        {
            if (a.PatientMovement || b.PatientMovement) return false; // independent events, not repeated care.
            if (a.Category != b.Category) return false;
            if (a.Section != 0 && b.Section != 0 && a.Section != b.Section) return false;
            string x = Context(a), y = Context(b);
            return x.Length == 0 || y.Length == 0 || x == y;
        }

        private static bool Fits(AlignedRow row, Classification item, bool exact)
        {
            return row.Items.Where(x => x != null).All(x =>
                exact ? Compatible(x, item) && Canonical(x.Text) == Canonical(item.Text) :
                    SameMain(x, item) || (Compatible(x, item) && Subject(x).Length != 0 &&
                        Subject(x) == Subject(item) && Core(x) == Core(item)));
        }

        internal static Classification[][] ReconcileCategories(Classification[][] columns)
        {
            var result = columns.Select(col => new List<Classification>(col)).ToArray();
            var groups = columns.SelectMany((col, shift) => col.Select(item => new { Item = item, Shift = shift }))
                .Where(x => !x.Item.PatientMovement && MainKey(x.Item.Text).Length != 0)
                .GroupBy(x => MainKey(x.Item.Text));
            foreach (var group in groups)
            {
                var all = group.ToArray();
                int[] categories = all.Select(x => x.Item.Category).Distinct().ToArray();
                if (categories.Length < 2 || all.Select(x => x.Shift).Distinct().Count() < 2) continue;
                // Explicitly distinct pain/non-pain medication contexts must stay separate.
                if (categories.Contains(1) && all.Any(x => Classifier.IsContextSensitiveMedication(x.Item.Text))) continue;
                int chosen = all.GroupBy(x => x.Item.Category)
                    .OrderByDescending(g => g.Select(x => x.Shift).Distinct().Count())
                    .ThenBy(g => g.Key == Classifier.OtherCategory ? 1 : 0)
                    .ThenBy(g => g.Key).First().Key;
                // Pain-specific statements with a documented acute context belong in
                // the pain display row, but the classification detail retains the source context.
                if (categories.Contains(1) && all.Any(x => Classifier.IsPainSpecific(x.Item.Text))) chosen = 1;
                for (int shift = 0; shift < 3; shift++)
                {
                    var entries = all.Where(x => x.Shift == shift).Select(x => x.Item).ToArray();
                    if (entries.Length == 0) continue;
                    // A statement emitted in two categories is a duplicate display,
                    // not a second chart. Preserve repeated occurrences within a category.
                    var merged = new List<Classification>();
                    foreach (var equal in entries.GroupBy(x => new { x.Text, x.Diagnosis, x.Section }))
                    {
                        var source = equal.GroupBy(x => x.Category).OrderByDescending(g => g.Count())
                            .ThenBy(g => g.Key == chosen ? 0 : 1).First();
                        foreach (var item in source)
                            merged.Add(new Classification { Category = chosen, Text = item.Text,
                                Diagnosis = item.Diagnosis, Section = item.Section, State = item.State,
                                Review = item.Review || item.Category != chosen,
                                MedicationAdministration = item.MedicationAdministration,
                                PatientMovement = item.PatientMovement });
                    }
                    int at = result[shift].IndexOf(entries[0]);
                    foreach (var item in entries) result[shift].Remove(item);
                    result[shift].InsertRange(Math.Max(0, at), merged);
                }
            }
            return result.Select(col => col.ToArray()).ToArray();
        }

        internal static AlignedRow[] Align(Classification[][] columns, bool[] hasNote)
        {
            var rows = new List<AlignedRow>();
            // Exact matches first, so differences in sentence order do not misalign them.
            for (int s = 0; s < 3; s++)
                foreach (var item in columns[s].OrderByDescending(x => x.MedicationAdministration))
                {
                    var row = rows.FirstOrDefault(x => x.Items[s] == null && Fits(x, item, true));
                    if (row == null && !item.PatientMovement)
                    {
                        // An identical statement should share a row even if a diagnosis title
                        // differs, but only when there is no ambiguous duplicate in either shift.
                        var same = rows.Where(x => x.Items[s] == null && x.Items.Where(y => y != null)
                            .All(y => !y.PatientMovement && Canonical(y.Text) == Canonical(item.Text))).ToArray();
                        if (same.Length == 1 && columns.All(col => col.Count(y => !y.PatientMovement &&
                            Canonical(y.Text) == Canonical(item.Text)) <= 1)) row = same[0];
                    }
                    if (row == null) { row = new AlignedRow(); rows.Add(row); }
                    row.Items[s] = item;
                }

            // First join unique same-site variants, then all unique equal main sentences,
            // and finally the previous semantic matches (e.g. GCS or antibiotic states).
            // Never collapse two statements from the same shift.
            while (MergeOne(rows, (a, b) => SameMain(a, b) && SameSite(a, b))) { }
            while (MergeOne(rows, SameMain)) { }
            MergeRemainingMain(rows);
            while (MergeOne(rows, (a, b) => SameMain(a, b) ||
                (Compatible(a, b) && Subject(a).Length != 0 && Subject(a) == Subject(b) && Core(a) == Core(b)))) { }
            foreach (var row in rows)
            {
                var values = Enumerable.Range(0, 3).Where(s => hasNote[s]).Select(s =>
                    row.Items[s] == null ? "" : Canonical(row.Items[s].Text)).ToArray();
                row.Different = values.Distinct(StringComparer.Ordinal).Count() > 1;
                row.Suggestion = Suggest(row, hasNote, columns);
            }
            return rows.OrderByDescending(row => row.Items.Any(x => x != null && x.MedicationAdministration)).ToArray();
        }

        private static void MergeRemainingMain(List<AlignedRow> rows)
        {
            // Exact matches and unique sites have already been paired. For the
            // remaining repeated main keys, pair by stable source order, never
            // deleting a statement or pairing two from the same shift.
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                for (int j = i + 1; j < rows.Count; j++)
                {
                    var other = rows[j];
                    if (!CanMerge(row, other, SameMain)) continue;
                    for (int k = 0; k < 3; k++) if (row.Items[k] == null) row.Items[k] = other.Items[k];
                    rows.RemoveAt(j--);
                }
            }
        }

        private static bool SlotsOverlap(AlignedRow a, AlignedRow b)
        {
            return Enumerable.Range(0, 3).Any(s => a.Items[s] != null && b.Items[s] != null);
        }

        private static bool CanMerge(AlignedRow a, AlignedRow b, Func<Classification, Classification, bool> match)
        {
            return a != b && !SlotsOverlap(a, b) && a.Items.Where(x => x != null).All(x =>
                b.Items.Where(y => y != null).All(y => match(x, y)));
        }

        private static bool MergeOne(List<AlignedRow> rows, Func<Classification, Classification, bool> match)
        {
            foreach (var row in rows.ToArray())
            {
                var candidates = rows.Where(other => CanMerge(row, other, match)).ToArray();
                if (Enumerable.Range(0, 3).Any(s => candidates.Count(x => x.Items[s] != null) > 1)) continue;
                foreach (var other in candidates)
                {
                    // A reciprocal one-to-many match is ambiguous. Keep records separate.
                    if (rows.Any(third => third != row && third != other &&
                        SlotsOverlap(row, third) && CanMerge(other, third, match))) continue;
                    for (int s = 0; s < 3; s++) if (row.Items[s] == null) row.Items[s] = other.Items[s];
                    rows.Remove(other);
                    return true;
                }
            }
            return false;
        }

        // Full location list, including commas within a location value. A following
        // labeled field or the outer closing parenthesis ends the location.
        private static readonly Regex Site = new Regex(
            @"(?:삽입\s*부위|부위|위치)\s*(?:[:：=]\s*|\s+)(?<v>[^()\r\n]+?)(?=\s*(?:[,;]\s*(?:가로|세로|깊이|크기|종류|규격|길이|상세\s*내용|삽입일|부위|위치)\s*(?:\([^()]*\))?\s*[:：=]|[;)]|$))", Opt);

        private static string SiteValue(Classification item)
        {
            foreach (Match m in Site.Matches(Plain(item.Text)))
            {
                string value = m.Groups["v"].Value.Trim().TrimEnd('.', '。', ',', ';');
                if (value.Length != 0 && !Uncertain.IsMatch(value) &&
                    !Regex.IsMatch(value, @"확인함|관찰함|사정함|유지중|유지함|적용함", Opt))
                    return value;
            }
            return "";
        }

        private static string SiteKey(Classification item, string value)
        {
            return Canonical(CanonicalSite(value, Arterial.IsMatch(item.Text)));
        }

        private static bool SameSite(Classification a, Classification b)
        {
            string x = SiteValue(a), y = SiteValue(b);
            return x.Length != 0 && y.Length != 0 && SiteKey(a, x) == SiteKey(b, y);
        }

        private static string DetailSuffix(string text)
        {
            string original = Plain(text).TrimEnd('.', '。', '!', '?', ' ', '\t', '\r', '\n');
            string main = MainText(text);
            if (main.Length >= original.Length) return "";
            string suffix = original.Substring(main.Length).Trim();
            // Empty parentheses do not count as a documented detail.
            return Regex.IsMatch(suffix, @"[^()\s（）]") ? suffix : "";
        }

        private static string WholeDetailSuggestion(AlignedRow row, Classification[] present, Classification[][] columns, string subject)
        {
            if (present.Length != 3 || subject == "Vent" ||
                present.Any(x => !SameMain(present[0], x) || x.PatientMovement) ||
                columns.Any(col => col.Count(x => SameMain(x, present[0])) > 1)) return "";
            string[] details = row.Items.Select(x => DetailSuffix(x.Text)).ToArray();
            var missing = Enumerable.Range(0, 3).Where(i => details[i].Length == 0).ToArray();
            if (missing.Length != 1) return "";
            int target = missing[0];
            var peers = Enumerable.Range(0, 3).Where(i => i != target).Select(i => row.Items[i]).ToArray();
            string shift = new[] { "N", "D", "E" }[target];
            string main = MainText(row.Items[target].Text);
            string prompt = shift + ": " + main + " 상세내용 추가 필요";
            if (present.Any(x => present.Any(y => !Compatible(x, y)))) return prompt + " · 진단/구역 확인";
            // Do not recommend reusing another shift's dynamic measurements or medication details.
            if (present.Any(x => x.Category == 2 || x.MedicationAdministration) ||
                Regex.IsMatch(main, @"(?:NRS|VAS|CPOT|통증\s*점수|활력|혈압|맥박|체온|호흡수|산소포화도|검사결과)", Opt))
                return prompt + " · 실제 측정/투약 확인";
            // Other shifts are reference records, not proof of the patient's state.
            // If the two full details disagree, do not pick one as the answer.
            if (peers.Any(x => Uncertain.IsMatch(DetailSuffix(x.Text))) || Canonical(peers[0].Text) != Canonical(peers[1].Text))
                return prompt + " · 다른 근무 기록 상이";
            var reference = peers.OrderByDescending(x => Plain(x.Text).Length).First();
            return shift + ": " + main + " " + DetailSuffix(reference.Text) + " 추가 필요";
        }

        private static string Suggest(AlignedRow row, bool[] hasNote, Classification[][] columns)
        {
            var present = row.Items.Where(x => x != null).ToArray();
            if (present.Length < 2 || !row.Different) return "";
            string subject = Subject(present[0]);
            string fullDetail = WholeDetailSuggestion(row, present, columns, subject);
            if (fullDetail.Length != 0) return fullDetail;
            if (present.Any(x => Uncertain.IsMatch(x.Text))) return "";
            if (subject.Length == 0 || present.Any(x => Subject(x) != subject ||
                (!SameMain(present[0], x) && Core(x) != Core(present[0]))) ||
                present.Any(x => present.Any(y => !Compatible(x, y)))) return "";
            // Align different sites for review, but never suggest copying another site's details.
            var sites = present.Where(x => SiteValue(x).Length != 0).Select(x => SiteKey(x, SiteValue(x))).Distinct().ToArray();
            if (sites.Length > 1) return subject + " 부위 상이";
            // Multiple same-subject entries in a shift may represent different devices/sites.
            if (columns.Any(col => col.Count(x => SameMain(x, present[0]) ||
                (Subject(x) == subject && Core(x) == Core(present[0]))) > 1))
                return "동일 항목 복수 기록: 대상 확인 필요";
            // Prefer the longest statement with a documented mode for the vent exception.
            var reference = present.OrderByDescending(x => subject == "Vent" && Fields(x).ContainsKey("mode"))
                .ThenByDescending(x => Plain(x.Text).Length).First();
            var referenceFields = Fields(reference);
            var notes = new List<string>();
            string displaySubject = subject == "기록" ? Plain(present.OrderBy(x => Plain(x.Text).Length).First().Text).TrimEnd('.', '。') : subject;
            if (displaySubject.Length > 65) displaySubject = displaySubject.Substring(0, 65) + "…";
            string[] shifts = { "N", "D", "E" };
            foreach (var field in referenceFields)
            {
                if (string.IsNullOrWhiteSpace(field.Value)) continue;
                var known = present.Select(x => Fields(x)).Where(x => x.ContainsKey(field.Key))
                    .Select(x => x[field.Key]).ToArray();
                bool conflicting = field.Key == "부위" ?
                    present.Where(x => Fields(x).ContainsKey(field.Key))
                        .Select(x => SiteKey(x, Fields(x)[field.Key])).Distinct().Count() > 1 :
                    known.Select(Canonical).Distinct().Count() > 1;
                if (known.Any(string.IsNullOrWhiteSpace) || conflicting)
                {
                    notes.Add(displaySubject + " " + field.Key + " 상이");
                    continue;
                }
                var missing = Enumerable.Range(0, 3).Where(s => hasNote[s] && row.Items[s] != null &&
                    !Fields(row.Items[s]).ContainsKey(field.Key)).Select(s => shifts[s]).ToArray();
                // Measurements from a different or unspecified skin site must not be reused.
                if (subject == "욕창" && new[] { "가로", "세로", "깊이", "길이", "크기" }.Contains(field.Key) &&
                    (sites.Length != 1 || present.Any(x => SiteValue(x).Length == 0))) continue;
                if (missing.Length > 0)
                    notes.Add(string.Join("·", missing) + ": " + displaySubject + " " + field.Key + " 추가(" + field.Value + ")");
            }
            return string.Join("\n", notes);
        }
    }
}
