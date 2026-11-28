using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace HisNursing
{
    internal static class App
    {
        [STAThread]
        internal static void Main()
        {
            new Application().Run(new MainWindow());
        }
    }

    internal sealed class MainWindow : Window
    {
        private readonly TextBox patient = new TextBox(), encounter = new TextBox(), expected = new TextBox();
        private readonly TextBox folder = new TextBox { IsReadOnly = true };
        private readonly TextBox patientId = new TextBox(), encounterId = new TextBox(), listId = new TextBox();
        private readonly DatePicker date = new DatePicker { Language = System.Windows.Markup.XmlLanguage.GetLanguage("ko-KR") };
        private readonly CheckBox dateConfirmed = new CheckBox
        {
            Content = "HIS 조회 기간에 대상 날짜가 포함되어 있습니다.",
            Margin = new Thickness(182, 4, 0, 7)
        };
        private readonly TextBlock status = new TextBlock();
        private readonly Button check, export, cancel, openFolder, selectFolder;
        private readonly ProgressBar progress = new ProgressBar { Height = 5, Margin = new Thickness(0, 14, 0, 8) };
        private CancellationTokenSource active;
        private string currentResult;
        private string approvedFolder;

        internal MainWindow()
        {
            Title = "HIS Nursing Extractor";
            Width = 790;
            Height = 720;
            MinWidth = 590;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Malgun Gothic");
            FontSize = 14;
            Background = Brush("#F1F5FA");
            Foreground = Brush("#172F53");

            var body = new StackPanel { Margin = new Thickness(30, 22, 30, 24) };
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            body.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeights.Bold, FontSize = 27 });
            body.Children.Add(new TextBlock { Text = "현재 환자 간호일지 추출", Margin = new Thickness(0, 4, 0, 16),
                Foreground = Brush("#4B5D73") });

            var fields = Card(body);
            fields.Children.Add(TitleText("추출 설정"));
            fields.Children.Add(new TextBlock
            {
                Text = "HIS에서 현재 환자의 입원 수진과 간호일지를 열고, 화면의 환자 등록번호와 수진 표시값을 입력하세요.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9), Foreground = Brush("#4B5D73")
            });
            Labeled(fields, "현재 환자 등록번호", patient, 32);
            Labeled(fields, "현재 입원 수진", encounter, 100);
            Labeled(fields, "대상 날짜", date, 0);
            fields.Children.Add(dateConfirmed);
            Labeled(fields, "HIS 확인 건수 (선택)", expected, 5);
            selectFolder = Action("선택…", false, SelectFolder);
            Labeled(fields, "결과 저장 폴더", folder, 0, selectFolder);

            var advanced = new Expander { Header = "HIS 화면 식별 설정", Margin = new Thickness(0, 12, 0, 0) };
            var identifiers = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
            Labeled(identifiers, "환자 표시 AutomationId", patientId, 150);
            Labeled(identifiers, "수진 표시 AutomationId", encounterId, 150);
            Labeled(identifiers, "기록 목록 AutomationId", listId, 150);
            advanced.Content = identifiers;
            fields.Children.Add(advanced);

            var activity = Card(body);
            activity.Children.Add(TitleText("진행 상황"));
            var buttons = new WrapPanel();
            check = Action("HIS 연결 확인", false, async delegate { await Connect(); });
            export = Action("현재 환자 추출", true, async delegate { await Extract(); });
            cancel = Action("중지", false, delegate { if (active != null) active.Cancel(); });
            openFolder = Action("결과 폴더 열기", false, OpenFolder);
            foreach (var button in new[] { check, export, cancel, openFolder }) buttons.Children.Add(button);
            activity.Children.Add(buttons);
            activity.Children.Add(progress);
            status.Text = "HIS 연결 확인을 실행하거나 추출 설정을 입력하세요.";
            status.TextWrapping = TextWrapping.Wrap;
            status.Foreground = Brush("#253C58");
            activity.Children.Add(status);
            SetBusy(false);

            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (active == null) return;
                active.Cancel();
                args.Cancel = true;
                status.Text = "중지 요청을 처리 중입니다. 현재 Windows UI Automation 호출이 반환되면 다시 닫을 수 있습니다.";
            };
        }

        private async Task Connect()
        {
            SetBusy(true);
            try { status.Text = await Task.Run((Func<string>)HisReader.Connection); }
            catch (Exception) { status.Text = "HIS 창 접근 중 오류가 발생했습니다."; }
            finally { SetBusy(false); }
        }

        private async Task Extract()
        {
            CaptureOptions options;
            try
            {
                options = Options();
                if (approvedFolder == null) throw new CaptureException("병원에서 승인한 로컬 저장 폴더를 먼저 선택하세요.");
                Workbook.ValidateFolder(approvedFolder);
            }
            catch (CaptureException e) { status.Text = e.Message; return; }
            catch (Exception) { status.Text = "저장 폴더에 접근할 수 없습니다."; return; }

            active = new CancellationTokenSource();
            var token = active.Token;
            SetBusy(true);
            status.Text = "현재 환자와 수진을 확인하고 간호일지 목록을 읽고 있습니다.";
            try
            {
                Capture capture = await Task.Run(() => HisReader.Read(options, token), token);
                token.ThrowIfCancellationRequested();
                status.Text = "일지를 분류하고 XLSX 파일을 저장하고 있습니다.";
                string destination = approvedFolder;
                currentResult = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    return Workbook.Save(destination, capture);
                }, token);
                status.Text = string.Format(CultureInfo.CurrentCulture,
                    "{0} · 대상 날짜 {1:yyyy-MM-dd} · 일지 {2}건 · 파싱 확인 {3}건 · 화면 읽기 {4:F2}초",
                    capture.Status, capture.Date, capture.Notes.Count, capture.Unparsed.Count, capture.Elapsed.TotalSeconds);
            }
            catch (OperationCanceledException) { status.Text = "추출을 중지했습니다."; }
            catch (CaptureException e) { status.Text = e.Message; }
            catch (ElementNotAvailableException) { status.Text = "HIS 화면이 변경되어 추출하지 못했습니다. 화면을 확인하고 다시 시도하세요."; }
            catch (COMException) { status.Text = "HIS 연결이 중단되었거나 화면이 응답하지 않습니다."; }
            catch (IOException) { status.Text = "결과 파일을 저장하지 못했습니다. 폴더 권한과 남은 공간을 확인하세요."; }
            catch (UnauthorizedAccessException) { status.Text = "화면 또는 저장 폴더에 접근 권한이 없습니다."; }
            catch (Exception) { status.Text = "데이터 추출 또는 저장 중 오류가 발생했습니다."; }
            finally { active.Dispose(); active = null; SetBusy(false); }
        }

        private CaptureOptions Options()
        {
            if (string.IsNullOrWhiteSpace(patient.Text) || string.IsNullOrWhiteSpace(encounter.Text) || !date.SelectedDate.HasValue)
                throw new CaptureException("환자 등록번호, 입원 수진 및 대상 날짜를 입력하세요.");
            if (dateConfirmed.IsChecked != true)
                throw new CaptureException("HIS 조회 기간을 확인하고 대상 날짜 포함 여부를 표시하세요.");
            int? count = null;
            if (!string.IsNullOrWhiteSpace(expected.Text))
            {
                int value;
                if (!int.TryParse(expected.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) || value > 10000)
                    throw new CaptureException("HIS 확인 건수는 0~10000 사이의 숫자로 입력하세요.");
                count = value;
            }
            return new CaptureOptions {
                Patient = patient.Text.Trim(), Encounter = encounter.Text.Trim(), Date = date.SelectedDate.Value,
                PatientId = patientId.Text.Trim(), EncounterId = encounterId.Text.Trim(), ListId = listId.Text.Trim(), Expected = count
            };
        }

        private void SelectFolder(object sender, RoutedEventArgs args)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { ShowNewFolderButton = false,
                Description = "병원에서 승인한 로컬 저장 폴더를 선택하세요." })
            {
                if (dialog.ShowDialog(new DialogOwner(this)) != System.Windows.Forms.DialogResult.OK) return;
                try
                {
                    Workbook.ValidateFolder(dialog.SelectedPath);
                    approvedFolder = dialog.SelectedPath;
                    folder.Text = approvedFolder;
                    status.Text = "결과 저장 폴더를 선택했습니다.";
                }
                catch (CaptureException e) { status.Text = e.Message; }
                catch (Exception) { status.Text = "이 폴더를 열 수 없습니다."; }
            }
        }

        private void OpenFolder(object sender, RoutedEventArgs args)
        {
            try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(currentResult)) { UseShellExecute = true }); }
            catch (Exception) { status.Text = "결과 폴더를 열 수 없습니다."; }
        }

        private void SetBusy(bool busy)
        {
            progress.IsIndeterminate = busy;
            check.IsEnabled = export.IsEnabled = selectFolder.IsEnabled = !busy;
            patient.IsEnabled = encounter.IsEnabled = date.IsEnabled = expected.IsEnabled = !busy;
            dateConfirmed.IsEnabled = !busy;
            patientId.IsEnabled = encounterId.IsEnabled = listId.IsEnabled = !busy;
            openFolder.IsEnabled = !busy && currentResult != null;
            cancel.IsEnabled = busy && active != null;
        }

        private static StackPanel Card(Panel parent)
        {
            var inner = new StackPanel();
            parent.Children.Add(new Border { Child = inner, Background = Brushes.White,
                BorderBrush = Brush("#D8E2EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 13, 16, 14), Margin = new Thickness(0, 0, 0, 13) });
            return inner;
        }

        private static TextBlock TitleText(string value)
        {
            return new TextBlock { Text = value, FontSize = 17, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        }

        private static void Labeled(Panel parent, string title, Control control, int maxLength, Button trailing = null)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(182) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new Label { Content = title, Target = control, Padding = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(control, label);
            control.MinHeight = 31;
            control.Padding = new Thickness(5, 3, 5, 3);
            if (maxLength > 0) ((TextBox)control).MaxLength = maxLength;
            Grid.SetColumn(control, 1);
            row.Children.Add(label);
            row.Children.Add(control);
            if (trailing != null)
            {
                Grid.SetColumn(trailing, 2);
                trailing.Margin = new Thickness(8, 0, 0, 0);
                row.Children.Add(trailing);
            }
            parent.Children.Add(row);
        }

        private static Button Action(string text, bool primary, RoutedEventHandler action)
        {
            var button = new Button { Content = text, Padding = new Thickness(13, 7, 13, 7),
                Margin = new Thickness(0, 0, 7, 4), BorderBrush = Brush(primary ? "#164A89" : "#C8D5E5"),
                Background = Brush(primary ? "#1858A5" : "#EAF1FA"),
                Foreground = Brush(primary ? "#FFFFFF" : "#18345B"), FontWeight = FontWeights.SemiBold };
            button.Click += action;
            return button;
        }

        private static SolidColorBrush Brush(string value)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }

        private sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            private readonly Window window;
            internal DialogOwner(Window window) { this.window = window; }
            public IntPtr Handle { get { return new System.Windows.Interop.WindowInteropHelper(window).Handle; } }
        }
    }
}
