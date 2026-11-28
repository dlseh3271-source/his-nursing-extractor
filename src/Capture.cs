using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace HisNursing
{
    internal sealed class CaptureException : Exception
    {
        internal CaptureException(string message) : base(message) { }
    }

    internal sealed class Note
    {
        internal DateTime Stamp;
        internal string Author;
        internal string Unit;
        internal string Body;
        internal string ElementText;
        internal bool Regular { get { return Classifier.HasFallRiskDiagnosis(Body); } }
    }

    internal sealed class Capture
    {
        internal readonly List<Note> Notes = new List<Note>();
        internal readonly List<KeyValuePair<DateTime, string>> Unparsed = new List<KeyValuePair<DateTime, string>>();
        internal string Patient;
        internal DateTime StartDate, EndDate;
        internal int ElementCount, UnknownDates;
        internal bool FullListEnumerated;
        internal TimeSpan Elapsed;
        internal bool Complete
        {
            get { return FullListEnumerated && Unparsed.Count == 0 && UnknownDates == 0; }
        }
        internal string Status
        {
            get { return Complete ? (Notes.Count == 0 ? "현재 목록에 해당 일지 없음" : "현재 목록에서 추출 완료") : "부분추출"; }
        }
    }

    internal sealed class CaptureOptions
    {
        internal readonly string Patient;
        internal readonly DateTime StartDate, EndDate;

        internal CaptureOptions(string patient, DateTime start, DateTime end)
        {
            Patient = patient;
            StartDate = start.Date;
            EndDate = end.Date;
            if (StartDate > EndDate) throw new CaptureException("시작일은 종료일보다 늦을 수 없습니다.");
        }

        internal bool Includes(DateTime stamp)
        {
            return stamp.Date >= StartDate && stamp.Date <= EndDate;
        }
    }

    internal static class NoteParser
    {
        private static readonly Regex DateStamp = new Regex(@"^(?:작성\s*일(?:시|자)?\s*[:：]?\s*)?(\d{4})\s*[-./년]\s*(\d{1,2})\s*[-./월]\s*(\d{1,2})(?:\s*일)?\.?(?:[ T]+(\d{1,2}:\d{2}(?::\d{2})?))?\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex TimeStamp = new Regex(@"^(?:작성\s*시간\s*[:：]?\s*)?(\d{1,2}:\d{2}(?::\d{2})?)\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex Author = new Regex(@"^(?:작성자|기록자)\s*[:：]\s*(.+)$");
        private static readonly Regex Unit = new Regex(@"^(?:작성\s*부서|부서|소속)\s*[:：]\s*(.+)$");
        private static readonly Regex VisitType = new Regex(@"^(?:입원|외래|응급|응급실)$");
        private static readonly Regex RecordAction = new Regex(@"^(?:수정|등록|삭제|변경|조회|작성|저장|임시저장|완료|추가)$");
        private static readonly Regex PersonName = new Regex(@"^\p{L}[\p{L}\p{M} .'\-]{1,47}$");
        private static readonly Regex DepartmentName = new Regex(@"(?:병동|병실|중환자실|응급실|간호팀|간호부|센터|수술실|회복실|외래)$");
        private static readonly Regex StaffHeader = new Regex(
            @"^\s*(?<name>\p{L}[\p{L}\p{M} .'\-]{1,47}?)\s*\[\s*[0-9A-Za-z_.-]{2,32}\s*/\s*(?<department>[^\]\r\n]{1,50})\s*\]\s*$");

        internal static DateTime? ReadDate(IList<string> fields)
        {
            if (fields.Count == 0) return null;
            Match date = DateStamp.Match(fields[0].Trim());
            if (!date.Success) return null;
            DateTime day;
            string dateValue = string.Format(CultureInfo.InvariantCulture, "{0}-{1}-{2}", date.Groups[1], date.Groups[2], date.Groups[3]);
            return DateTime.TryParseExact(dateValue, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                ? (DateTime?)day : null;
        }

        internal static Note Parse(IList<string> fields)
        {
            if (fields.Count < 4) return null;
            DateTime? day = ReadDate(fields);
            if (!day.HasValue) return null;
            Match date = DateStamp.Match(fields[0].Trim());
            int offset = 1;
            string timeText = date.Groups[4].Value;
            if (timeText.Length == 0)
            {
                Match timeField = TimeStamp.Match(fields[offset++].Trim());
                if (!timeField.Success) return null;
                timeText = timeField.Groups[1].Value;
            }
            DateTime time;
            if (!DateTime.TryParseExact(timeText, new[] { "H:mm", "H:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                return null;
            bool bestCareRow = offset < fields.Count && VisitType.IsMatch(fields[offset].Trim());
            bool hasAction = false;
            if (bestCareRow)
            {
                offset++;
                hasAction = offset < fields.Count && RecordAction.IsMatch(fields[offset].Trim());
                if (hasAction) offset++;
            }
            if (fields.Count - offset < 2) return null;

            string author = null;
            string unit = "";
            if (bestCareRow)
            {
                // Read the staff banner among the header fields, after the visit and edit controls.
                for (int index = offset; index < Math.Min(offset + 2, fields.Count - 1); index++)
                {
                    Match staff = StaffHeader.Match(fields[index]);
                    if (!staff.Success) continue;
                    author = staff.Groups["name"].Value.Trim();
                    unit = Metadata(staff.Groups["department"].Value, Unit);
                    offset = index + 1;
                    break;
                }
            }
            if (author == null)
            {
                // An edit button can be followed by a short label. A bare label is not reliable here.
                if (hasAction && !Author.IsMatch(fields[offset].Trim())) return null;
                author = Metadata(fields[offset++], Author);
                string next = fields[offset].Trim();
                if (Unit.IsMatch(next) || (fields.Count - offset > 1 &&
                    (!bestCareRow || (PlausibleMetadata(next, 72) && DepartmentName.IsMatch(next)))))
                    unit = Metadata(fields[offset++], Unit);
            }
            if (!PlausibleMetadata(author, 48) || RecordAction.IsMatch(author) || VisitType.IsMatch(author) ||
                (bestCareRow && !PersonName.IsMatch(author))) return null;
            if (unit.Length > 0 && !PlausibleMetadata(unit, 72)) return null;
            string body = string.Join("\n", fields.Skip(offset));
            if (string.IsNullOrWhiteSpace(body)) return null;
            return new Note { Stamp = day.Value.Add(time.TimeOfDay), Author = author, Unit = unit,
                Body = body, ElementText = string.Join("\n", fields) };
        }

        private static string Metadata(string field, Regex label)
        {
            var match = label.Match(field.Trim());
            return match.Success ? match.Groups[1].Value.Trim() : field.Trim();
        }

        private static bool PlausibleMetadata(string value, int limit)
        {
            return value.Length > 0 && value.Length <= limit && value.IndexOfAny(new[] { '\r', '\n', ':', '：' }) < 0;
        }
    }

    internal static class HisReader
    {
        private static readonly Regex RegistrationBanner = new Regex(@"\[\s*[^/\[\]\r\n]+\s*/\s*([0-9]{6,15})\s*\]\s*$");

        internal static string Connection()
        {
            return Connection("");
        }

        internal static string Connection(string registration)
        {
            try
            {
                var window = FindWindow();
                if (window == null) return "접근 가능한 HIS 창을 찾지 못했습니다.";
                var list = FindList(window);
                if (string.IsNullOrEmpty(registration)) return "열려 있는 HIS 간호일지 목록을 찾았습니다.";
                VerifyScreen(window, list, registration);
                return "입력한 등록번호가 HIS의 현재 환자와 일치합니다.";
            }
            catch (ElementNotAvailableException) { return "HIS 창이 변경되었습니다. 다시 확인하세요."; }
            catch (CaptureException e) { return e.Message; }
        }

        internal static Capture Read(CaptureOptions options, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var window = FindWindow();
            if (window == null) throw new CaptureException("접근 가능한 HIS 창을 찾지 못했습니다. 로그인된 HIS 화면을 확인하세요.");
            var list = FindList(window);
            VerifyScreen(window, list, options.Patient);
            var result = new Capture { Patient = options.Patient, StartDate = options.StartDate, EndDate = options.EndDate };
            bool complete;
            var first = ReadRows(list, token, out complete);
            VerifySameList(window, list, options.Patient);
            bool completeAgain;
            var second = ReadRows(list, token, out completeAgain);
            if (complete != completeAgain || first.Count != second.Count ||
                first.Where((row, index) => !row.SequenceEqual(second[index], StringComparer.Ordinal)).Any())
                throw new CaptureException("조회 중 목록이 변경되었습니다. 화면의 조회가 끝난 후 다시 추출하세요.");
            VerifySameList(window, list, options.Patient);
            result.ElementCount = first.Count;
            result.FullListEnumerated = complete;
            foreach (var fields in first)
            {
                token.ThrowIfCancellationRequested();
                var date = NoteParser.ReadDate(fields);
                if (!date.HasValue)
                {
                    result.UnknownDates++;
                    continue;
                }
                if (!options.Includes(date.Value)) continue;
                var note = NoteParser.Parse(fields);
                if (note == null)
                    result.Unparsed.Add(new KeyValuePair<DateTime, string>(date.Value, string.Join("\n", fields)));
                else result.Notes.Add(note);
            }
            result.Elapsed = watch.Elapsed;
            return result;
        }

        private static AutomationElement FindWindow()
        {
            using (var processes = new ProcessSet(Process.GetProcessesByName("HIS")))
            {
                if (processes.Items.Length == 0) return null;
                var root = AutomationElement.RootElement;
                if (root == null) return null;
                var windows = new List<AutomationElement>();
                foreach (Process process in processes.Items)
                {
                    var match = new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id);
                    foreach (AutomationElement element in root.FindAll(TreeScope.Children, match))
                    {
                        if (!element.Current.IsOffscreen && element.Current.IsEnabled &&
                            element.Current.ControlType == ControlType.Window) windows.Add(element);
                    }
                }
                var mainWindows = windows.Where(window =>
                    window.Current.AutomationId == "NurseMain").ToArray();
                if (mainWindows.Length == 1) return mainWindows[0];
                if (windows.Count > 1) throw new CaptureException("HIS 간호일지 주 창을 하나로 확인하지 못했습니다.");
                return windows.SingleOrDefault();
            }
        }

        private static AutomationElement FindList(AutomationElement window)
        {
            var listType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List);
            var viewType = new PropertyCondition(AutomationElement.ClassNameProperty, "SelectNursingDailyRecordList");
            var knownId = new PropertyCondition(AutomationElement.AutomationIdProperty, "nucDailyViewInfo");
            var lists = VisibleMatches(window, viewType)
                .SelectMany(view => VisibleMatches(view, new AndCondition(knownId, listType)))
                .Where(list => FindSelectedPatientTile(window, list) != null).ToArray();
            if (lists.Length == 0) throw new CaptureException("선택된 환자의 간호일지 목록을 찾지 못했습니다. HIS에서 환자와 간호일지 화면을 열어 주세요.");
            if (lists.Length != 1) throw new CaptureException("선택된 환자의 간호일지 목록을 하나로 확인하지 못했습니다.");
            return lists.Single();
        }

        private static AutomationElement[] VisibleMatches(AutomationElement window, Condition condition)
        {
            var visible = new PropertyCondition(AutomationElement.IsOffscreenProperty, false);
            return window.FindAll(TreeScope.Descendants, new AndCondition(condition, visible)).Cast<AutomationElement>().ToArray();
        }

        private static void VerifySameList(AutomationElement window, AutomationElement list, string registration)
        {
            if (!list.Equals(FindList(window))) throw new CaptureException("조회 중 간호일지 화면이 변경되었습니다.");
            VerifyScreen(window, list, registration);
        }

        private static void VerifyScreen(AutomationElement window, AutomationElement list, string registration)
        {
            if (window.Current.IsOffscreen || !window.Current.IsEnabled || list.Current.IsOffscreen)
                throw new CaptureException("HIS 화면이 전환되었거나 팝업이 표시되었습니다.");
            var tile = FindSelectedPatientTile(window, list);
            if (tile == null) throw new CaptureException("HIS에서 선택된 환자 화면을 확인할 수 없습니다.");

            var cache = new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            var visibleText = new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            string[] registrations;
            using (cache.Activate())
            {
                registrations = tile.FindAll(TreeScope.Children, visibleText).Cast<AutomationElement>()
                    .Select(x => ReadRegistration(x.Cached.Name)).Where(x => x != null).ToArray();
            }
            if (registrations.Length != 1)
                throw new CaptureException("선택된 HIS 환자 화면의 등록번호를 확인할 수 없습니다.");
            if (!string.Equals(registrations[0], registration, StringComparison.Ordinal))
                throw new CaptureException("입력한 등록번호와 HIS에서 선택된 환자의 등록번호가 일치하지 않습니다.");
        }

        internal static string ReadRegistration(string banner)
        {
            var match = RegistrationBanner.Match(banner ?? "");
            return match.Success ? match.Groups[1].Value : null;
        }

        private static AutomationElement FindSelectedPatientTile(AutomationElement window, AutomationElement list)
        {
            var walker = TreeWalker.ControlViewWalker;
            for (var tile = walker.GetParent(list); tile != null && !tile.Equals(window); tile = walker.GetParent(tile))
            {
                if (tile.Current.ControlType != ControlType.ListItem) continue;
                var host = walker.GetParent(tile);
                if (host == null || host.Current.AutomationId != "mainTile" || host.Current.ControlType != ControlType.List) continue;
                object pattern;
                return !tile.Current.IsOffscreen && tile.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern) &&
                    ((SelectionItemPattern)pattern).Current.IsSelected ? tile : null;
            }
            return null;
        }

        private static List<string[]> ReadRows(AutomationElement list, CancellationToken token, out bool complete)
        {
            var rows = new List<string[]>();
            object pattern;
            complete = list.TryGetCurrentPattern(ItemContainerPattern.Pattern, out pattern);
            if (complete)
            {
                var container = (ItemContainerPattern)pattern;
                AutomationElement item = null;
                var seen = new HashSet<string>();
                try
                {
                    while ((item = container.FindItemByProperty(item, null, null)) != null)
                    {
                        token.ThrowIfCancellationRequested();
                        object virtualization;
                        if (item.TryGetCurrentPattern(VirtualizedItemPattern.Pattern, out virtualization))
                            ((VirtualizedItemPattern)virtualization).Realize();
                        string id = string.Join(".", item.GetRuntimeId());
                        if (!seen.Add(id)) throw new CaptureException("HIS 목록에서 같은 UI 요소가 반복되었습니다.");
                        if (item.Current.ControlType != ControlType.ListItem)
                            throw new CaptureException("HIS 목록의 항목 형식을 확인하지 못했습니다.");
                        rows.Add(ReadFields(item));
                        if (rows.Count > 10000) throw new CaptureException("HIS 조회 기간을 좁힌 후 다시 추출하세요.");
                    }
                    return rows;
                }
                catch (InvalidOperationException) { rows.Clear(); complete = false; }
                catch (ElementNotAvailableException) { rows.Clear(); complete = false; }
                catch (COMException) { rows.Clear(); complete = false; }
            }
            var listItems = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
            foreach (AutomationElement item in list.FindAll(TreeScope.Children, listItems))
            {
                token.ThrowIfCancellationRequested();
                rows.Add(ReadFields(item));
            }
            return rows;
        }

        private static string[] ReadFields(AutomationElement item)
        {
            var text = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.NameProperty);
            using (cache.Activate())
                return item.FindAll(TreeScope.Descendants, text).Cast<AutomationElement>()
                    .Select(x => x.Cached.Name ?? "").ToArray();
        }

        private sealed class ProcessSet : IDisposable
        {
            internal readonly Process[] Items;
            internal ProcessSet(Process[] items) { Items = items; }
            public void Dispose() { foreach (var process in Items) process.Dispose(); }
        }
    }
}
