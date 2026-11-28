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
        internal string Id;
        internal bool Regular { get { return Regex.IsMatch(Body, @"낙상\s*위험"); } }
    }

    internal sealed class Capture
    {
        internal readonly List<Note> Notes = new List<Note>();
        internal readonly List<string> Unparsed = new List<string>();
        internal string Patient;
        internal string Encounter;
        internal DateTime Date;
        internal int? Expected;
        internal int ElementCount;
        internal bool FullListEnumerated;
        internal TimeSpan Elapsed;
        internal bool Complete
        {
            get { return FullListEnumerated && Unparsed.Count == 0 && Expected.HasValue && Expected.Value == Notes.Count; }
        }
        internal string Status
        {
            get { return Complete ? (Notes.Count == 0 ? "일지없음 확인" : "추출완료") : "부분추출"; }
        }
    }

    internal sealed class CaptureOptions
    {
        internal string Patient, Encounter, PatientId, EncounterId, ListId;
        internal DateTime Date;
        internal int? Expected;
    }

    internal static class NoteParser
    {
        private static readonly Regex DateStamp = new Regex(@"^(?:작성\s*일(?:시|자)?\s*[:：]?\s*)?(\d{4})\s*[-./년]\s*(\d{1,2})\s*[-./월]\s*(\d{1,2})(?:\s*일)?\.?(?:[ T]+(\d{1,2}:\d{2}(?::\d{2})?))?\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex TimeStamp = new Regex(@"^(?:작성\s*시간\s*[:：]?\s*)?(\d{1,2}:\d{2}(?::\d{2})?)\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex Author = new Regex(@"^(?:작성자|기록자)\s*[:：]\s*(.+)$");
        private static readonly Regex Unit = new Regex(@"^(?:작성\s*부서|부서|소속)\s*[:：]\s*(.+)$");

        internal static Note Parse(IList<string> fields)
        {
            if (fields.Count < 4) return null;
            Match date = DateStamp.Match(fields[0].Trim());
            if (!date.Success) return null;
            DateTime day;
            string dateValue = string.Format(CultureInfo.InvariantCulture, "{0}-{1}-{2}", date.Groups[1], date.Groups[2], date.Groups[3]);
            if (!DateTime.TryParseExact(dateValue, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                return null;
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
            if (fields.Count - offset < 3) return null;
            string author = Metadata(fields[offset++], Author);
            string unit = Metadata(fields[offset++], Unit);
            if (!PlausibleMetadata(author, 48) || !PlausibleMetadata(unit, 72)) return null;
            string body = string.Join("\n", fields.Skip(offset));
            if (string.IsNullOrWhiteSpace(body)) return null;
            return new Note { Stamp = day.Add(time.TimeOfDay), Author = author, Unit = unit,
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
        private static readonly Regex PatientLabel = new Regex(@"^\s*(?:환자\s*등록\s*번호|등록\s*번호|환자\s*번호)\s*[:：]\s*(.+?)\s*$");
        private static readonly Regex EncounterLabel = new Regex(@"^\s*(?:입원\s*수진(?:\s*정보|\s*번호)?|현재\s*수진(?:\s*정보|\s*번호)?|입원\s*기간)\s*[:：]\s*(.+?)\s*$");

        internal static string Connection()
        {
            try
            {
                var window = FindWindow();
                return window == null ? "접근 가능한 HIS 창을 찾지 못했습니다." : "HIS 창에 연결했습니다. 간호일지 화면에서 추출할 수 있습니다.";
            }
            catch (ElementNotAvailableException) { return "HIS 창이 변경되었습니다. 다시 확인하세요."; }
            catch (CaptureException e) { return e.Message; }
        }

        internal static Capture Read(CaptureOptions options, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var window = FindWindow();
            if (window == null) throw new CaptureException("접근 가능한 HIS 창을 찾지 못했습니다. 로그인된 HIS 화면을 확인하세요.");
            var list = FindList(window, options.ListId);
            VerifyScreen(window, list, options);
            var result = new Capture { Patient = options.Patient, Encounter = options.Encounter,
                Date = options.Date.Date, Expected = options.Expected };
            bool complete;
            var first = ReadRows(list, token, out complete);
            VerifyScreen(window, FindList(window, options.ListId), options);
            bool completeAgain;
            var second = ReadRows(FindList(window, options.ListId), token, out completeAgain);
            if (complete != completeAgain || first.Count != second.Count ||
                first.Where((row, index) => !row.SequenceEqual(second[index], StringComparer.Ordinal)).Any())
                throw new CaptureException("조회 중 목록이 변경되었습니다. 화면의 조회가 끝난 후 다시 추출하세요.");
            VerifyScreen(window, FindList(window, options.ListId), options);
            result.ElementCount = first.Count;
            result.FullListEnumerated = complete;
            foreach (var fields in first)
            {
                token.ThrowIfCancellationRequested();
                var note = NoteParser.Parse(fields);
                if (note == null)
                    result.Unparsed.Add(fields.Length == 0 ? "[읽을 수 있는 Text 요소 없음]" : string.Join("\n", fields));
                else if (note.Stamp.Date == options.Date.Date)
                {
                    note.Id = "N" + (result.Notes.Count + 1).ToString("D6", CultureInfo.InvariantCulture);
                    result.Notes.Add(note);
                }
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
                if (windows.Count > 1) throw new CaptureException("HIS 창이 여러 개 열려 있습니다. 간호일지 주 창 하나만 표시하세요.");
                return windows.SingleOrDefault();
            }
        }

        private static AutomationElement FindList(AutomationElement window, string listId)
        {
            var listType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List);
            Condition cond = string.IsNullOrEmpty(listId)
                ? new PropertyCondition(AutomationElement.ClassNameProperty, "HListBox")
                : new PropertyCondition(AutomationElement.AutomationIdProperty, listId);
            var lists = VisibleMatches(window, new AndCondition(cond, listType));
            if (lists.Length == 0 && string.IsNullOrEmpty(listId))
            {
                var daily = VisibleMatches(window, new PropertyCondition(AutomationElement.ClassNameProperty, "UCDailyViewControl"));
                if (daily.Length == 1) lists = VisibleMatches(daily[0], listType);
            }
            if (lists.Length != 1) throw new CaptureException("간호일지 목록을 하나로 식별하지 못했습니다. 화면과 목록 AutomationId를 확인하세요.");
            return lists[0];
        }

        private static AutomationElement[] VisibleMatches(AutomationElement window, Condition condition)
        {
            return window.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
                .Where(x => !x.Current.IsOffscreen).ToArray();
        }

        private static void VerifyScreen(AutomationElement window, AutomationElement list, CaptureOptions options)
        {
            if (window.Current.IsOffscreen || !window.Current.IsEnabled || list.Current.IsOffscreen)
                throw new CaptureException("HIS 화면이 전환되었거나 팝업이 표시되었습니다.");
            VerifyValue(window, list, PatientLabel, options.PatientId, options.Patient, "현재 환자 등록번호");
            VerifyValue(window, list, EncounterLabel, options.EncounterId, options.Encounter, "현재 입원 수진");
        }

        private static void VerifyValue(AutomationElement window, AutomationElement list, Regex label, string automationId, string expected, string description)
        {
            Condition condition = string.IsNullOrEmpty(automationId)
                ? new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)
                : new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
            var matches = new List<string>();
            foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, condition))
            {
                if (element.Current.IsOffscreen || !OutsideList(element, list, window)) continue;
                string value = element.Current.Name ?? "";
                object pattern;
                if (!string.IsNullOrEmpty(automationId) && element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                    value = ((ValuePattern)pattern).Current.Value ?? "";
                Match match = label.Match(value);
                if (match.Success) matches.Add(match.Groups[1].Value.Trim());
                else if (!string.IsNullOrEmpty(automationId)) matches.Add(value.Trim());
            }
            if (matches.Count != 1 || !string.Equals(matches[0], expected, StringComparison.Ordinal))
                throw new CaptureException(description + "을 HIS 화면에서 정확히 확인하지 못했습니다. 화면의 값과 AutomationId를 확인하세요.");
        }

        private static bool OutsideList(AutomationElement element, AutomationElement list, AutomationElement window)
        {
            var walker = TreeWalker.ControlViewWalker;
            for (var parent = element; parent != null; parent = walker.GetParent(parent))
            {
                if (parent.Equals(window)) return true;
                var type = parent.Current.ControlType;
                if (parent.Equals(list) || type == ControlType.ListItem || type == ControlType.DataItem ||
                    type == ControlType.List || type == ControlType.DataGrid || type == ControlType.Table) return false;
            }
            return false;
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
            return item.FindAll(TreeScope.Descendants, text).Cast<AutomationElement>()
                .Select(x => x.Current.Name ?? "").ToArray();
        }

        private sealed class ProcessSet : IDisposable
        {
            internal readonly Process[] Items;
            internal ProcessSet(Process[] items) { Items = items; }
            public void Dispose() { foreach (var process in Items) process.Dispose(); }
        }
    }
}
