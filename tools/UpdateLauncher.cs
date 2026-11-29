using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HisNursing
{
    // Separate, non-elevated launcher. Only use on PCs approved for source updates.
    internal static class UpdateLauncher
    {
        private const string Remote = "https://github.com/dlseh3271-source/his-nursing-extractor.git";
        private static readonly string Bin = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        private static readonly string Root = Path.GetDirectoryName(Bin);
        private static readonly string AppPath = Path.Combine(Bin, "HIS Nursing Extractor.exe");
        private static readonly string Marker = Path.Combine(Bin, "built-commit.txt");
        private static readonly string Git = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe");
        private static readonly Regex Commit = new Regex(@"\A[0-9a-fA-F]{40}\z");

        [STAThread]
        internal static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\HisNursingUpdateLauncher", out first))
            {
                if (!first) { MessageBox.Show("업데이트 실행기가 이미 열려 있습니다."); return; }
                try
                {
                    if (Process.GetProcessesByName("HIS Nursing Extractor").Length != 0)
                    {
                        MessageBox.Show("기존 HIS Nursing Extractor 창을 먼저 닫아 주세요."); return;
                    }
                    try { CheckAndUpdate(); }
                    catch (Exception e)
                    {
                        MessageBox.Show("업데이트 확인 또는 빌드 실패. 기존 EXE를 유지합니다.\r\n\r\n" + e.Message,
                            "HIS 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    if (File.Exists(AppPath))
                        Process.Start(new ProcessStartInfo(AppPath) { UseShellExecute = true, WorkingDirectory = Bin });
                    else
                        MessageBox.Show("실행 가능한 본체 EXE가 없습니다. 최초 빌드를 먼저 수행하세요.");
                }
                catch (Exception e) { MessageBox.Show(e.Message, "HIS 실행 오류"); }
            }
        }

        private static void CheckAndUpdate()
        {
            if (!Directory.Exists(Path.Combine(Root, ".git"))) throw new InvalidOperationException("Git 저장소 안의 bin 폴더에서 실행하세요.");
            string origin = GitRun("config --get remote.origin.url", 10).Trim();
            if (!string.Equals(origin, Remote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("승인된 저장소 주소와 일치하지 않습니다.");
            string current = GitRun("rev-parse HEAD", 10).Trim();
            string built = File.Exists(Marker) ? File.ReadAllText(Marker).Trim() : "";
            string remoteLine = GitRun("ls-remote --exit-code origin refs/heads/main", 20).Trim();
            string target = remoteLine.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries)[0];
            if (!Commit.IsMatch(target) || !Commit.IsMatch(current))
                throw new InvalidOperationException("유효한 커밋 식별자를 확인하지 못했습니다.");
            if (File.Exists(AppPath) && target == built) return;
            if (GitRun("status --porcelain --untracked-files=no", 10).Trim().Length != 0)
                throw new InvalidOperationException("로컬 변경 사항이 있습니다. 자동 덮어쓰기를 하지 않습니다.");
            if (MessageBox.Show("새 빌드 대상: " + target.Substring(0, 12) + "\r\n\r\n" +
                "병원에서 승인한 업데이트인지 확인한 뒤 진행하세요. 최신 소스를 빌드하고 합성 테스트에 성공하면 본체를 교체합니다.\r\n" +
                "아니요를 누르면 기존 버전을 실행합니다.",
                "HIS 업데이트 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            GitRun("fetch --no-tags origin main", 60);
            string fetched = GitRun("rev-parse FETCH_HEAD", 10).Trim();
            if (fetched != target) throw new InvalidOperationException("확인 이후 원격 버전이 변경되었습니다. 다시 실행하세요.");
            GitRun("merge-base --is-ancestor " + current + " " + target, 10);
            GitRun("merge --ff-only " + target, 30);
            if (GitRun("rev-parse HEAD", 10).Trim() != target)
                throw new InvalidOperationException("갱신된 커밋이 확인한 버전과 다릅니다.");
            if (GitRun("status --porcelain --untracked-files=no", 10).Trim().Length != 0)
                throw new InvalidOperationException("갱신 뒤 로컬 변경 사항이 발견되었습니다.");

            string stage = Path.Combine(Bin, ".update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                string fw = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319");
                string compiler = Path.Combine(fw, "csc.exe");
                string[] basic = { "System.dll", "System.Core.dll", "System.Xml.dll", "System.Xml.Linq.dll", "System.Xaml.dll",
                    "System.IO.Compression.dll", "System.IO.Compression.FileSystem.dll", "System.Windows.Forms.dll" };
                string[] wpf = { "WindowsBase.dll", "PresentationCore.dll", "PresentationFramework.dll", "UIAutomationClient.dll", "UIAutomationTypes.dll" };
                string common = "/nologo /langversion:5 /codepage:65001 /platform:anycpu /optimize+ " +
                    string.Join(" ", basic.Select(x => Quote("/reference:" + Path.Combine(fw, x))).Concat(
                        wpf.Select(x => Quote("/reference:" + Path.Combine(fw, "WPF", x)))));
                string sources = string.Join(" ", Directory.GetFiles(Path.Combine(Root, "src"), "*.cs").Select(Quote));
                if (string.IsNullOrEmpty(sources)) throw new InvalidOperationException("컴파일할 소스가 없습니다.");
                string candidate = Path.Combine(stage, "HIS Nursing Extractor.exe");
                string tests = Path.Combine(stage, "HIS Nursing Extractor.Tests.exe");
                Run(compiler, common + " /target:winexe /main:HisNursing.App " +
                    Quote("/win32manifest:" + Path.Combine(Root, @"src\app.manifest")) + " " +
                    Quote("/out:" + candidate) + " " + sources, 90);
                Run(compiler, common + " /target:exe /main:HisNursing.Tests " + Quote("/out:" + tests) + " " +
                    sources + " " + Quote(Path.Combine(Root, @"tests\Tests.cs")), 90);
                Run(tests, "", 120);
                if (!File.Exists(candidate)) throw new InvalidOperationException("빌드한 EXE가 없습니다.");
                if (File.Exists(AppPath))
                    File.Replace(candidate, AppPath, Path.Combine(Bin, "HIS Nursing Extractor.backup-" + Guid.NewGuid().ToString("N") + ".exe"));
                else
                    File.Move(candidate, AppPath);
                File.WriteAllText(Marker, target);
            }
            finally
            {
                // Only this execution's own staging folder is removed.
                try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static string GitRun(string args, int seconds)
        {
            // Existing Git Credential Manager session only; no secrets stored by this app.
            return Run(File.Exists(Git) ? Git : "git.exe", args, seconds);
        }

        private static string Quote(string value) { return "\"" + value + "\""; }

        private static string Run(string exe, string args, int seconds)
        {
            var info = new ProcessStartInfo(exe, args) { WorkingDirectory = Root, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            info.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
            // Only synthetic test execution, never use an inherited patient or sample path.
            info.EnvironmentVariables.Remove("HIS_SYNTHETIC_SAMPLE");
            using (var p = Process.Start(info))
            {
                Task<string> stdout = p.StandardOutput.ReadToEndAsync();
                Task<string> stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(seconds * 1000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    throw new TimeoutException("실행 제한시간 초과: " + Path.GetFileName(exe));
                }
                if (!Task.WaitAll(new Task[] { stdout, stderr }, 5000))
                    throw new TimeoutException("명령 출력 읽기 제한시간 초과: " + Path.GetFileName(exe));
                if (p.ExitCode != 0)
                    throw new InvalidOperationException(Path.GetFileName(exe) + " 종료코드 " + p.ExitCode + "\r\n" + stdout.Result + "\r\n" + stderr.Result);
                return stdout.Result;
            }
        }
    }
}
