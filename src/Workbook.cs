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

        internal static string Save(string root, Capture capture)
        {
            ValidateFolder(root);
            var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            string staging = Path.Combine(root, ".extracting-" + runId);
            string destination = Path.Combine(root, "간호일지-" + runId);
            Directory.CreateDirectory(staging);
            try
            {
                string fileName = "간호일지.xlsx";
                Write(staging, fileName, capture);
                Directory.Move(staging, destination);
                return Path.Combine(destination, fileName);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); }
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
            var all = capture.Notes.OrderBy(x => x.Stamp).Select(x => new
            {
                Note = x,
                Classifications = Classifier.Classify(x.Body).ToArray()
            }).ToArray();

            var summary = new Sheet(directory, "summary", new[] { 31, 55, 55, 55 }, 4, 0);
            var raw = new Sheet(directory, "raw", new[] { 15, 17, 25, 15, 15, 13, 19, 24, 14, 74, 14, 74 }, 1, 1);
            var detail = new Sheet(directory, "detail", new[] { 17, 15, 15, 13, 18, 28, 32, 65, 62, 18, 18, 14 }, 1, 1);
            var results = new Sheet(directory, "results", new[] { 16, 17, 15, 16, 15, 16, 20, 18, 15, 67, 17, 20 }, 1, 1);

            summary.Header("환자 등록번호", "대상 날짜", "원본 행 번호", "추출 일지 수");
            summary.Row(0, capture.Patient, capture.Date, "현재 환자 직접 추출", capture.Notes.Count);
            summary.Row(0, "추출 상태", capture.Status, "입원 수진", capture.Encounter);
            summary.Header("항목", "Night (22:30~익일 07:00)", "Day (07:00~15:00)", "Evening (15:00~22:30)");
            for (int category = 0; category < Classifier.Categories.Length; category++)
            {
                var cells = new object[4];
                cells[0] = (category + 1) + ". " + Classifier.Categories[category];
                for (int shift = 0; shift < 3; shift++)
                {
                    var lines = all.Where(x => Classifier.Shift(x.Note.Stamp) == shift)
                        .SelectMany(x => x.Classifications.Where(c => c.Category == category)
                            .Select(c => x.Note.Stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " +
                                x.Note.Author + " [" + x.Note.Id + "] " + c.Text));
                    string text = string.Join("\n", lines);
                    cells[shift + 1] = text.Length == 0 ? "기재 없음" : text;
                }
                summary.Row(0, cells);
            }

            raw.Header("원본 행 번호", "환자 등록번호", "입원 수진", "대상 날짜", "기록 날짜",
                "기록시간", "작성자", "소속", "정규일지 여부", "간호일지 전체 원문", "일지 ID", "UIA 항목 전체 텍스트");
            detail.Header("환자 등록번호", "대상 날짜", "작성 날짜", "작성시간", "작성자", "원래 간호진단",
                "분류 항목", "추출 내용", "원문", "분류 확인 필요", "상태 표현", "일지 ID");
            foreach (var entry in all)
            {
                Note note = entry.Note;
                string time = note.Stamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                raw.Row(0, "", capture.Patient, capture.Encounter, capture.Date, note.Stamp.Date,
                    time, note.Author, note.Unit, note.Regular ? "정규" : "기타", note.Body, note.Id, note.ElementText);
                foreach (var item in entry.Classifications)
                    detail.Row(item.Review || item.State == "상태 표현 확인 필요" ? 5 : 0,
                        capture.Patient, capture.Date, note.Stamp.Date, time, note.Author, item.Diagnosis,
                        (item.Category + 1) + ". " + Classifier.Categories[item.Category], item.Text, item.Text,
                        item.Review || item.State == "상태 표현 확인 필요" ? "확인 필요" : "", item.State, note.Id);
            }
            for (int i = 0; i < capture.Unparsed.Count; i++)
                raw.Row(5, "", capture.Patient, capture.Encounter, capture.Date, null,
                    "", "", "", "파싱 확인 필요", capture.Unparsed[i], "U" + (i + 1).ToString("D6", CultureInfo.InvariantCulture));

            results.Header("원본 행 번호", "환자 등록번호", "대상 날짜", "추출 일지 수", "정규일지 수", "이벤트 및 기타",
                "추출 상태", "분류 확인 필요", "처리시간 (초)", "확인 사항", "확인한 목록 요소", "파싱 확인 필요");
            int regular = capture.Notes.Count(x => x.Regular);
            var issues = new List<string>();
            if (!capture.FullListEnumerated) issues.Add("전체 목록 열거를 확인하지 못했습니다.");
            if (!capture.Expected.HasValue) issues.Add("HIS에서 확인한 대상 날짜 건수가 입력되지 않았습니다.");
            else if (capture.Expected.Value != capture.Notes.Count) issues.Add("HIS 확인 건수와 파싱한 대상 날짜 건수가 다릅니다.");
            if (capture.Unparsed.Count != 0) issues.Add("날짜 또는 필드를 식별하지 못한 일지는 원문 탭에 표시했습니다.");
            results.Row(capture.Complete ? 0 : 5, "", capture.Patient, capture.Date, capture.Notes.Count, regular,
                capture.Notes.Count - regular, capture.Status,
                all.Sum(x => x.Classifications.Count(c => c.Review || c.State == "상태 표현 확인 필요")),
                Math.Round(capture.Elapsed.TotalSeconds, 3), string.Join(" ", issues), capture.ElementCount, capture.Unparsed.Count);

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
 <fills count='5'>
  <fill><patternFill patternType='none'/></fill>
  <fill><patternFill patternType='gray125'/></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FF172F53'/><bgColor indexed='64'/></patternFill></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FFF1F4F8'/><bgColor indexed='64'/></patternFill></fill>
  <fill><patternFill patternType='solid'><fgColor rgb='FFFFF2C6'/><bgColor indexed='64'/></patternFill></fill>
 </fills>
 <borders count='1'><border><left/><right/><top/><bottom/><diagonal/></border></borders>
 <cellStyleXfs count='1'><xf numFmtId='0' fontId='0' fillId='0' borderId='0'/></cellStyleXfs>
 <cellXfs count='10'>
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
                number++;
                if (number > 1048576) throw new CaptureException("엑셀 행 한도를 초과했습니다. 조회 범위를 줄이세요.");
                var row = new XElement(S + "row", new XAttribute("r", number));
                int maxLines = 1;
                for (int index = 0; index < values.Length; index++)
                {
                    object value = values[index];
                    if (value == null) continue;
                    string address = ((char)('A' + index)).ToString() + number.ToString(CultureInfo.InvariantCulture);
                    int style = preferredStyle != 0 ? preferredStyle : number % 2 == 0 ? 2 : 0;
                    if (value is DateTime) style = style == 5 ? 8 : style == 2 ? 7 : 6;
                    else if (value is string && preferredStyle == 0)
                    {
                        if ((string)value == "기재 없음") style = 3;
                        else if (slug == "summary" && number > 4 && index == 0) style = 4;
                    }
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
                if (filterRow > 0)
                    sheet.Add(new XElement(S + "autoFilter", new XAttribute("ref", "A" + filterRow + ":" + (char)('A' + widths.Length - 1) + number)));
                if (hyperlinks.HasElements) sheet.Add(hyperlinks);
                return sheet;
            }
        }
    }
}
