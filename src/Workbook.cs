using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace HisNursing
{
    internal static class Workbook
    {
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly string[] SheetNames = { "항목별 정리", "간호일지 전체 원문", "분류 상세", "추출 결과" };
        private const int MutedStyle = 3;
        private const int CategoryStyle = 4;
        private const int NoteHeaderStyle = 10;
        private const int DifferenceStyle = 11;
        private const int SuggestionStyle = 12;

        internal static string Save(string root, Capture capture)
        {
            ValidateFolder(root);
            var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            string destination = Path.Combine(root, "간호일지-" + runId);
            const string pendingName = ".pending.xlsx.part";
            string final = Path.Combine(destination, "간호일지.xlsx");
            Directory.CreateDirectory(destination);
            bool committed = false;
            try
            {
                Write(destination, pendingName, capture);
                File.Move(Path.Combine(destination, pendingName), final);
                committed = true;
                return final;
            }
            finally
            {
                if (!committed)
                {
                    try { Directory.Delete(destination, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal static void ValidateFolder(string path)
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists) throw new CaptureException("저장 폴더를 찾을 수 없습니다.");
            if (new Uri(info.FullName).IsUnc || new DriveInfo(info.Root.FullName).DriveType != DriveType.Fixed)
                throw new CaptureException("병원에서 승인한 로컬 드라이브 폴더를 선택하세요.");
            for (var dir = info; dir != null; dir = dir.Parent)
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
                    throw new CaptureException("Git 작업 폴더와 바로가기 밖에 있는 승인된 로컬 폴더를 선택하세요.");
            }
        }

        private static void Write(string directory, string fileName, Capture capture)
        {
            var all = capture.Notes.OrderByDescending(x => x.Stamp).Select(x => new ReportNote(x)).ToArray();
            var summaryNotes = all.Where(x => !x.IsTransfusionEvent).ToArray();

            var summary = new Sheet(directory, "summary", new[] { 28, 40, 40, 40, 48 }, 4, 0);
            var raw = new Sheet(directory, "raw", new[] { 15, 13, 19, 24, 15, 74, 74 }, 1, 1);
            var detail = new Sheet(directory, "detail", new[] { 15, 13, 18, 28, 32, 65, 18, 18 }, 1, 1);
            var results = new Sheet(directory, "results", new[] { 17, 15, 15, 16, 15, 16, 30, 18, 15, 72, 17, 20, 20 }, 1, 1);

            summary.Header("환자 등록번호", "시작일", "종료일", "");
            summary.Row(0, capture.Patient, capture.StartDate, capture.EndDate, "");
            summary.Row(0, "추출 일지 수", capture.Notes.Count, capture.Status, "");
            summary.Header("항목", "N · 나이트", "D · 데이", "E · 이브닝", "수정 제안");
            foreach (var day in summaryNotes.GroupBy(x => x.Note.Stamp.Date))
            {
                summary.Header(day.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "", "", "");
                var byShift = day.ToLookup(x => Classifier.Shift(x.Note.Stamp));
                WriteRegularSection(summary, Enumerable.Range(0, 3).Select(shift => byShift[shift].Where(x => x.Regular).ToArray()).ToArray());
                WriteOtherSection(summary, Enumerable.Range(0, 3).Select(shift => byShift[shift].Where(x => !x.Regular).ToArray()).ToArray());
            }
            if (summaryNotes.Length == 0)
                summary.Row(MutedStyle, all.Length == 0 ? capture.Status : "정리할 일지 없음", "", "", "");

            raw.Header("작성 날짜", "작성시간", "작성자", "소속", "정규일지 여부", "간호일지 전체 원문", "UIA 항목 전체 텍스트");
            detail.Header("작성 날짜", "작성시간", "작성자", "원래 간호진단",
                "분류 항목", "원문", "분류 확인 필요", "상태 표현");
            var byDay = all.ToLookup(x => x.Note.Stamp.Date);
            var unparsedByDay = capture.Unparsed.ToLookup(x => x.Key, x => x.Value);
            foreach (DateTime day in byDay.Select(x => x.Key).Concat(unparsedByDay.Select(x => x.Key))
                .Distinct().OrderByDescending(x => x))
            {
                foreach (var entry in byDay[day])
                {
                    Note note = entry.Note;
                    raw.Row(0, day, note.Stamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture), note.Author, note.Unit,
                        entry.Regular ? "정규" : "기타", note.Body, note.ElementText);
                }
                foreach (string original in unparsedByDay[day])
                    raw.Row(5, day, "", "", "", "파싱 확인 필요", original, null);
            }
            foreach (var entry in all)
            {
                Note note = entry.Note;
                string time = note.Stamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                foreach (var item in entry.Classifications)
                    detail.Row(item.Review || item.State == "상태 표현 확인 필요" ? 5 : 0,
                        note.Stamp.Date, time, note.Author, item.Diagnosis,
                        Classifier.ReportNumber(item.Category) + ". " + Classifier.Categories[item.Category], item.Text,
                        item.Review || item.State == "상태 표현 확인 필요" ? "확인 필요" : "", item.State);
            }

            results.Header("환자 등록번호", "시작일", "종료일", "추출 일지 수", "정규일지 수", "이벤트 및 기타",
                "추출 상태", "분류 확인 필요", "처리시간 (초)", "확인 사항", "확인한 목록 요소", "파싱 확인 필요", "날짜 확인 필요");
            int regularCount = all.Count(x => x.Regular);
            var issues = new List<string> { "HIS에서 조회해 둔 현재 목록을 기준으로 추출했습니다." };
            int excludedEvents = all.Length - summaryNotes.Length;
            if (excludedEvents > 0) issues.Add("정리본에서 수혈 관련 기타 일지 " + excludedEvents + "건을 제외했습니다.");
            if (!capture.FullListEnumerated) issues.Add("전체 목록 열거를 확인하지 못했습니다.");
            if (capture.UnknownDates != 0) issues.Add("작성 날짜를 확인하지 못한 항목은 건수에 표시했습니다.");
            if (capture.Unparsed.Count != 0) issues.Add("기간 내 작성자 또는 본문을 분리하지 못한 항목은 원문 탭에 표시했습니다.");
            results.Row(capture.Complete ? 0 : 5, capture.Patient, capture.StartDate, capture.EndDate, capture.Notes.Count, regularCount,
                capture.Notes.Count - regularCount, capture.Status,
                all.Sum(x => x.Classifications.Count(c => c.Review || c.State == "상태 표현 확인 필요")),
                Math.Round(capture.Elapsed.TotalSeconds, 3), string.Join(" ", issues), capture.ElementCount, capture.Unparsed.Count, capture.UnknownDates);

            using (var stream = new FileStream(Path.Combine(directory, fileName), FileMode.CreateNew))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var sheets = new[] { summary, raw, detail, results };
                var types = new XElement(C + "Types",
                    new XElement(C + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(C + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                    Override("/xl/workbook.xml", "sheet.main"), Override("/xl/styles.xml", "styles"));
                var workbook = new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
                    new XElement(S + "bookViews", new XElement(S + "workbookView")), new XElement(S + "sheets"));
                var links = new XElement(P + "Relationships");
                for (int i = 1; i <= sheets.Length; i++)
                {
                    string id = "rId" + i;
                    string sheetPath = "worksheets/sheet" + i + ".xml";
                    types.Add(Override("/xl/" + sheetPath, "worksheet"));
                    workbook.Element(S + "sheets").Add(new XElement(S + "sheet", new XAttribute("name", SheetNames[i - 1]),
                        new XAttribute("sheetId", i), new XAttribute(R + "id", id)));
                    links.Add(Rel(id, "worksheet", sheetPath));
                    Put(zip, "xl/" + sheetPath, sheets[i - 1].Finish());
                    if (sheets[i - 1].Links.HasElements)
                        Put(zip, "xl/worksheets/_rels/sheet" + i + ".xml.rels", sheets[i - 1].Links);
                }
                links.Add(Rel("rId5", "styles", "styles.xml"));
                Put(zip, "[Content_Types].xml", types);
                Put(zip, "_rels/.rels", new XElement(P + "Relationships", Rel("rId1", "officeDocument", "xl/workbook.xml")));
                Put(zip, "xl/workbook.xml", workbook);
                Put(zip, "xl/_rels/workbook.xml.rels", links);
                Put(zip, "xl/styles.xml", Styles());
            }
        }

        private static XElement Override(string path, string kind)
        {
            return new XElement(C + "Override", new XAttribute("PartName", path),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + kind + "+xml"));
        }

        private static void WriteRegularSection(Sheet summary, ReportNote[][] shifts)
        {
            WriteSectionHeading(summary, "정규일지", shifts);
            int noteCount = shifts.Max(x => x.Length);
            for (int index = 0; index < noteCount; index++)
            {
                var notes = shifts.Select(shift => index < shift.Length ? shift[index] : null).ToArray();
                summary.ShiftRow(new SummaryCell("작성시각 · 작성자", NoteHeaderStyle),
                    notes.Select(note => note == null
                        ? new SummaryCell("정규일지 없음", MutedStyle)
                        : new SummaryCell(NoteHeading(note.Note), NoteHeaderStyle)).ToArray());
                // Normalize display categories once across the three notes, before
                // per-category alignment. Classification detail remains unchanged.
                var display = ShiftComparison.ReconcileCategories(notes.Select(note => note == null ?
                    new Classification[0] : note.Classifications).ToArray());
                foreach (int category in Classifier.ReportCategories)
                {
                    var columns = display.Select(col => col.Where(x => x.Category == category).ToArray()).ToArray();
                    var aligned = ShiftComparison.Align(columns, notes.Select(note => note != null).ToArray());
                    if (aligned.Length == 0)
                    {
                        summary.ShiftRow(new SummaryCell(CategoryHeading(category), CategoryStyle),
                            notes.Select(note => new SummaryCell(note == null ? "정규일지 없음" : "기재없음", MutedStyle)).ToArray());
                        continue;
                    }
                    bool first = true;
                    foreach (var row in aligned)
                    {
                        var lines = row.Items.Select((item, shift) => item == null ? new string[0] :
                            CategoryLines(new[] { item }, notes[shift].Note.Stamp).ToArray()).ToArray();
                        var suggestions = string.IsNullOrEmpty(row.Suggestion) ? new string[0] : SummarySegments(row.Suggestion).ToArray();
                        int count = Math.Max(1, Math.Max(lines.Max(x => x.Length), suggestions.Length));
                        for (int line = 0; line < count; line++)
                        {
                            var label = first ? new SummaryCell(CategoryHeading(category), CategoryStyle) : null;
                            first = false;
                            var cells = lines.Select((parts, shift) =>
                                line < parts.Length ? new SummaryCell(parts[line], row.Different ? DifferenceStyle : 0) :
                                line == 0 && notes[shift] != null ? new SummaryCell("기재없음", row.Different ? DifferenceStyle : MutedStyle) :
                                line == 0 ? new SummaryCell("정규일지 없음", MutedStyle) : null).ToList();
                            if (line < suggestions.Length) cells.Add(new SummaryCell(suggestions[line], SuggestionStyle));
                            summary.ShiftRow(label, cells.ToArray());
                        }
                    }
                }
            }
        }

        private static void WriteOtherSection(Sheet summary, ReportNote[][] shifts)
        {
            WriteSectionHeading(summary, "기타 일지", shifts);
            var columns = shifts.Select(shift =>
            {
                var cells = new List<SummaryCell>();
                foreach (var note in shift)
                {
                    cells.Add(new SummaryCell(NoteHeading(note.Note), NoteHeaderStyle));
                    foreach (var group in note.Classifications.GroupBy(x => x.Category).OrderBy(x => x.Key))
                    {
                        cells.Add(new SummaryCell(CategoryHeading(group.Key), CategoryStyle));
                        cells.AddRange(CategoryLines(group, note.Note.Stamp).Select(text => new SummaryCell(text, 0)));
                    }
                }
                return cells;
            }).ToArray();
            for (int row = 0; row < columns.Max(x => x.Count); row++)
                summary.ShiftRow(null, columns.Select(x => row < x.Count ? x[row] : null).ToArray());
        }

        private static void WriteSectionHeading(Sheet summary, string section, ReportNote[][] shifts)
        {
            summary.Row(CategoryStyle, new object[] { section }
                .Concat(shifts.Select(shift => (object)(section + " · " + shift.Length + "건"))).ToArray());
        }

        private static string NoteHeading(Note note)
        {
            string stamp = note.Stamp.ToString(note.Stamp.Second == 0 ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            return stamp + "  ·  " + note.Author;
        }

        private static string CategoryHeading(int category) { return Classifier.ReportNumber(category) + ". " + Classifier.Categories[category]; }

        internal static IEnumerable<string> CategoryLines(IEnumerable<Classification> classifications, DateTime stamp)
        {
            return classifications.OrderByDescending(x => x.MedicationAdministration).SelectMany(x =>
                SummarySegments((x.PatientMovement ? "[작성 " + stamp.ToString(
                    stamp.Second == 0 ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] " : "") + x.Text.Trim()));
        }

        private static IEnumerable<string> SummarySegments(string text)
        {
            // In a narrow shift column, keeping segments short avoids Excel's row height limit.
            const int limit = 320;
            for (int offset = 0; offset < text.Length;)
            {
                int length = Math.Min(text.Length - offset, limit);
                if (offset + length < text.Length)
                {
                    int space = text.LastIndexOf(' ', offset + length - 1, length);
                    if (space > offset + limit / 2) length = space - offset + 1;
                    if (char.IsHighSurrogate(text[offset + length - 1])) length--;
                }
                yield return text.Substring(offset, length);
                offset += length;
            }
        }

        private sealed class SummaryCell
        {
            internal readonly string Text;
            internal readonly int Style;
            internal SummaryCell(string text, int style) { Text = text; Style = style; }
        }

        private sealed class ReportNote
        {
            internal readonly Note Note;
            internal readonly bool Regular;
            internal readonly bool IsTransfusionEvent;
            internal readonly Classification[] Classifications;
            internal ReportNote(Note note)
            {
                Note = note;
                Regular = note.Regular;
                bool hasTransfusion = Classifier.IsTransfusionChart(note.Body) || Classifier.IsTransfusionChart(note.ElementText);
                IsTransfusionEvent = !Regular && hasTransfusion;
                Classifications = IsTransfusionEvent ? new Classification[0] : Classifier.ClassifyForReport(note.Body, hasTransfusion);
            }
        }

        private static XElement Rel(string id, string type, string target)
        {
            return new XElement(P + "Relationship", new XAttribute("Id", id),
                new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target));
        }

        private static void Put(ZipArchive zip, string path, XElement value)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open())
                new XDocument(new XDeclaration("1.0", "utf-8", "yes"), value).Save(stream, SaveOptions.DisableFormatting);
        }

        private static XElement Styles()
        {
            return XElement.Parse(@"<styleSheet xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'>
 <numFmts count='1'><numFmt numFmtId='164' formatCode='yyyy-mm-dd'/></numFmts>
 <fonts count='4'>
  <font><sz val='10'/><color rgb='FF142137'/><name val='Malgun Gothic'/></font>
  <font><b/><sz val='10'/><color rgb='FFFFFFFF'/><name val='Malgun Gothic'/></font>
  <font><sz val='10'/><color rgb='FF667386'/><name val='Malgun Gothic'/></font>
  <font><b/><sz val='10'/><color rgb='FF142137'/><name val='Malgun Gothic'/></font>
 </fonts>
 <fills count='6'>
  <fill><patternFill patternType='none'/></fill>
  <fill><patternFill patternType='gray125'/></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FF172F53'/><bgColor indexed='64'/></patternFill></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FFF1F4F8'/><bgColor indexed='64'/></patternFill></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FFFFF2C6'/><bgColor indexed='64'/></patternFill></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FFDCEAFB'/><bgColor indexed='64'/></patternFill></fill>
 </fills>
 <borders count='1'><border><left/><right/><top/><bottom/><diagonal/></border></borders>
 <cellStyleXfs count='1'><xf numFmtId='0' fontId='0' fillId='0' borderId='0'/></cellStyleXfs>
 <cellXfs count='13'>
  <xf numFmtId='0' fontId='0' fillId='0' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='1' fillId='2' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='center' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='0' fillId='3' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='2' fillId='3' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='3' fillId='3' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='0' fillId='4' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='164' fontId='0' fillId='0' borderId='0' xfId='0' applyNumberFormat='1' applyAlignment='1'><alignment vertical='top'/></xf>
  <xf numFmtId='164' fontId='0' fillId='3' borderId='0' xfId='0' applyNumberFormat='1' applyAlignment='1'><alignment vertical='top'/></xf>
  <xf numFmtId='164' fontId='0' fillId='4' borderId='0' xfId='0' applyNumberFormat='1' applyAlignment='1'><alignment vertical='top'/></xf>
  <xf numFmtId='49' fontId='0' fillId='0' borderId='0' xfId='0' applyNumberFormat='1'/>
  <xf numFmtId='0' fontId='3' fillId='5' borderId='0' xfId='0' applyAlignment='1'><alignment vertical='center' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='3' fillId='0' borderId='0' xfId='0' applyFont='1' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
  <xf numFmtId='0' fontId='3' fillId='4' borderId='0' xfId='0' applyFont='1' applyFill='1' applyAlignment='1'><alignment vertical='top' wrapText='1'/></xf>
 </cellXfs>
 <cellStyles count='1'><cellStyle name='Normal' xfId='0' builtinId='0'/></cellStyles>
</styleSheet>");
        }

        private sealed class Sheet
        {
            private readonly XElement rows = new XElement(S + "sheetData");
            private readonly XElement hyperlinks = new XElement(S + "hyperlinks");
            internal readonly XElement Links = new XElement(P + "Relationships");
            private readonly string directory;
            private readonly string slug;
            private readonly int[] widths;
            private readonly int freezeRows, filterRow;
            private int number;

            internal Sheet(string directory, string slug, int[] widths, int freezeRows, int filterRow)
            {
                this.directory = directory;
                this.slug = slug;
                this.widths = widths;
                this.freezeRows = freezeRows;
                this.filterRow = filterRow;
            }

            internal void Header(params object[] values) { Row(1, values); }

            internal void Row(int preferredStyle, params object[] values)
            {
                WriteRow(preferredStyle, null, values);
            }

            internal void ShiftRow(SummaryCell label, SummaryCell[] shifts)
            {
                var cells = new[] { label }.Concat(shifts).ToArray();
                WriteRow(0, cells.Select(x => x == null ? 0 : x.Style).ToArray(),
                    cells.Select(x => x == null ? null : (object)x.Text).ToArray());
            }

            private void WriteRow(int preferredStyle, int[] styles, object[] values)
            {
                number++;
                if (number > 1048576) throw new CaptureException("엑셀 행 한도를 초과했습니다. 조회 범위를 줄이세요.");
                var row = new XElement(S + "row", new XAttribute("r", number));
                int maxLines = 1;
                for (int index = 0; index < values.Length; index++)
                {
                    object value = values[index];
                    if (value == null) continue;
                    string address = ((char)('A' + index)).ToString() + number.ToString(CultureInfo.InvariantCulture);
                    int style = styles == null ? preferredStyle : styles[index];
                    if (style == 0) style = number % 2 == 0 ? 2 : 0;
                    if (value is DateTime) style = style == 5 ? 8 : style == 2 ? 7 : 6;
                    var cell = new XElement(S + "c", new XAttribute("r", address), new XAttribute("s", style));
                    if (value is string)
                    {
                        var text = (string)value;
                        if (text.Length > 32767)
                        {
                            string name = slug + "-" + address + ".txt";
                            File.WriteAllText(Path.Combine(directory, name), text, new UTF8Encoding(true, true));
                            string id = "rId" + (Links.Elements().Count() + 1);
                            var link = Rel(id, "hyperlink", name);
                            link.Add(new XAttribute("TargetMode", "External"));
                            Links.Add(link);
                            hyperlinks.Add(new XElement(S + "hyperlink", new XAttribute("ref", address), new XAttribute(R + "id", id)));
                            const int previewLength = 240;
                            int length = char.IsHighSurrogate(text[previewLength - 1]) ? previewLength - 1 : previewLength;
                            text = "[전체 텍스트 열기] " + name + "\n" + text.Substring(0, length);
                        }
                        int width = Math.Max(5, widths[index] - 2);
                        int lines = text.Split('\n').Sum(line => Math.Max(1, (int)Math.Ceiling(line.Sum(ch => ch > 255 ? 2.0 : 1.0) / width)));
                        maxLines = Math.Max(maxLines, lines);
                        cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is",
                            new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), ExcelText(text))));
                    }
                    else
                    {
                        double numeric = value is DateTime ? ((DateTime)value).ToOADate() : Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Add(new XElement(S + "v", numeric.ToString(CultureInfo.InvariantCulture)));
                    }
                    row.Add(cell);
                }
                row.Add(new XAttribute("ht", Math.Min(405, Math.Max(preferredStyle == 1 ? 31 : 23, maxLines * 16 + 6))));
                row.Add(new XAttribute("customHeight", 1));
                rows.Add(row);
            }

            private static string ExcelText(string text)
            {
                var escaped = new StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    bool encodedLiteral = ch == '_' && i + 6 < text.Length &&
                        (text[i + 1] == 'x' || text[i + 1] == 'X') && text[i + 6] == '_' &&
                        text.Skip(i + 2).Take(4).All(Uri.IsHexDigit);
                    if (encodedLiteral || ch == '\r' || ch == '\uffff' || ch == '\ufffe' ||
                        (ch < ' ' && ch != '\t' && ch != '\n'))
                        escaped.Append("_x").Append(((int)ch).ToString("X4")).Append('_');
                    else escaped.Append(ch);
                }
                return escaped.ToString();
            }

            internal XElement Finish()
            {
                var sheet = new XElement(S + "worksheet", new XAttribute(XNamespace.Xmlns + "r", R),
                    new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", 0),
                        new XElement(S + "pane", new XAttribute("ySplit", freezeRows), new XAttribute("topLeftCell", "A" + (freezeRows + 1)),
                            new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                    new XElement(S + "cols", widths.Select((width, index) => new XElement(S + "col",
                        new XAttribute("min", index + 1), new XAttribute("max", index + 1),
                        new XAttribute("width", width), new XAttribute("customWidth", 1)))),
                    rows);
                if (slug == "summary")
                    sheet.Element(S + "sheetViews").Element(S + "sheetView").SetAttributeValue("zoomScale", 90);
                if (filterRow > 0)
                    sheet.Add(new XElement(S + "autoFilter", new XAttribute("ref", "A" + filterRow + ":" + (char)('A' + widths.Length - 1) + number)));
                if (hyperlinks.HasElements) sheet.Add(hyperlinks);
                return sheet;
            }
        }
    }
}
