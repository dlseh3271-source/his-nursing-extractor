using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HisNursing
{
    // The same EXE is the normal startup, clinical process, and temporary replacement worker.
    // Never fetch, compile or test while elevated. The clinical process alone requests UAC.
    internal static class StartupUpdate
    {
        private const string Remote = "https://github.com/dlseh3271-source/his-nursing-extractor.git";
        private const string AppName = "HIS Nursing Extractor.exe";
        private const string WorkerName = "HIS Nursing Extractor.update-worker.exe";
        private static readonly string Self = Assembly.GetExecutingAssembly().Location;
        private static readonly string Here = Path.GetDirectoryName(Self);
        private static readonly bool Worker = string.Equals(Path.GetFileName(Self), WorkerName, StringComparison.OrdinalIgnoreCase);
        private static readonly string Bin = Worker ? Path.GetDirectoryName(Here) : Here;
        private static readonly string Root = Path.GetDirectoryName(Bin);
        private static readonly string AppPath = Path.Combine(Bin, AppName);
        private static readonly string Marker = Path.Combine(Bin, "built-commit.txt");
        private static readonly string Git = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe");
        private static readonly Regex Commit = new Regex(@"\A[0-9a-fA-F]{40}\z");
        private static readonly Regex StageName = new Regex(@"\A\.update-[0-9a-f]{32}\z");
        private static readonly Regex Digest = new Regex(@"\A[0-9A-F]{64}\z");

        private static bool Elevated()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        internal static bool Handle(string[] args)
        {
            if (Worker)
            {
                if (!Elevated() && args.Length == 4 && args[0] == "--apply-update")
                    Apply(args);
                return true;
            }
            if (Elevated())
            {
                // Never run update code from an administrator process.
                if (args.Length != 1 || args[0] != "--his-session")
                    MessageBox.Show("관리자 권한으로 직접 실행되어 업데이트 확인을 건너뜁니다. 자동 업데이트를 사용하려면 일반 더블클릭으로 실행하세요.", "HIS");
                return false;
            }
            if (args.Length == 1 && args[0] == "--his-session")
            {
                MessageBox.Show("HIS 열람에 필요한 관리자 승인이 완료되지 않았습니다.", "HIS");
                return true;
            }
            bool first;
            using (var mutex = new Mutex(true, @"Local\HisNursingStartupUpdate", out first))
            {
                if (!first) { MessageBox.Show("HIS 프로그램 시작 또는 업데이트가 진행 중입니다.", "HIS"); return true; }
                try
                {
                    if (args.Length == 0 && (Process.GetProcessesByName("HIS Nursing Extractor").Any(p => p.Id != Process.GetCurrentProcess().Id) ||
                        Process.GetProcessesByName("HIS Nursing Extractor.update-worker").Length != 0))
                    {
                        MessageBox.Show("기존 HIS Nursing Extractor 창을 먼저 닫아 주세요.", "HIS"); return true;
                    }
                    if (args.Length == 0)
                    {
                        try { if (CheckAndUpdate()) return true; }
                        catch (Exception e) { MessageBox.Show("업데이트 확인 또는 빌드 실패. 기존 버전을 실행합니다.\r\n\r\n" + e.Message, "HIS 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                    }
                    StartClinical();
                }
                finally { mutex.ReleaseMutex(); }
            }
            return true;
        }

        private static void StartClinical()
        {
            try
            {
                Process.Start(new ProcessStartInfo(AppPath, "--his-session") {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Bin });
            }
            catch (Exception e) { MessageBox.Show("HIS 실행 실패: " + e.Message, "HIS"); }
        }

        private static bool CheckAndUpdate()
        {
            if (!string.Equals(Self, AppPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(Bin), "bin", StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(Path.Combine(Root, ".git")))
                return false;
            string origin = GitRun("config --get remote.origin.url", 10).Trim();
            if (!string.Equals(origin, Remote, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("승인된 저장소 주소와 일치하지 않습니다.");
            string current = GitRun("rev-parse HEAD", 10).Trim();
            string built = File.Exists(Marker) ? File.ReadAllText(Marker).Trim() : "";
            string remoteLine = GitRun("ls-remote --exit-code origin refs/heads/main", 20).Trim();
            string target = remoteLine.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries)[0];
            if (!Commit.IsMatch(target) || !Commit.IsMatch(current))
                throw new InvalidOperationException("유효한 커밋 식별자를 확인하지 못했습니다.");
            if (target == built) return false;
            if (GitRun("status --porcelain --untracked-files=no", 10).Trim().Length != 0)
                throw new InvalidOperationException("로컬 변경 사항이 있습니다. 자동 덮어쓰기를 하지 않습니다.");
            if (MessageBox.Show("최신 버전이 있습니다. 업데이트합니다.\r\n\r\n새 커밋: " + target.Substring(0, 12) +
                "\r\n확인: 승인된 최신 소스 다운로드, 컴파일 및 합성 테스트 후 자동 재실행.\r\n취소: 기존 버전 실행.",
                "HIS Nursing Extractor 업데이트", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return false;
            GitRun("fetch --no-tags origin main", 60);
            if (GitRun("rev-parse FETCH_HEAD", 10).Trim() != target)
                throw new InvalidOperationException("확인 이후 원격 버전이 변경되었습니다. 다시 실행하세요.");
            GitRun("merge-base --is-ancestor " + current + " " + target, 10);
            GitRun("merge --ff-only " + target, 30);
            if (GitRun("rev-parse HEAD", 10).Trim() != target ||
                GitRun("status --porcelain --untracked-files=no", 10).Trim().Length != 0)
                throw new InvalidOperationException("갱신된 소스를 확인하지 못했습니다.");
            string stage = Path.Combine(Bin, ".update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            bool handedOff = false;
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
                string worker = Path.Combine(stage, WorkerName);
                File.Copy(Self, worker, false);
                string digest = Hash(candidate);
                Process.Start(new ProcessStartInfo(worker, "--apply-update " +
                    Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + " " + target + " " + digest)
                    { UseShellExecute = false, WorkingDirectory = stage });
                handedOff = true;
                return true;
            }
            finally
            {
                if (!handedOff)
                {
                    try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static void Apply(string[] args)
        {
            if (!StageName.IsMatch(Path.GetFileName(Here)) ||
                !string.Equals(Path.GetFileName(Bin), "bin", StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(Path.Combine(Root, ".git")) ||
                !Commit.IsMatch(args[2]) || !Digest.IsMatch(args[3])) return;
            int pid;
            if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0) return;
            bool replaced = false;
            string backup = Path.Combine(Bin, "HIS Nursing Extractor.backup-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                try
                {
                    using (var parent = Process.GetProcessById(pid))
                    {
                        if (!string.Equals(parent.MainModule.FileName, AppPath, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("실행 중인 원본 EXE 확인 실패.");
                        if (!parent.WaitForExit(30000)) throw new TimeoutException("원본 EXE 종료 대기 실패.");
                    }
                }
                catch (ArgumentException) { /* Parent already exited. */ }
                string candidate = Path.Combine(Here, AppName);
                if (Hash(candidate) != args[3] || GitRun("rev-parse HEAD", 10).Trim() != args[2])
                    throw new InvalidOperationException("업데이트 후보 검증 실패.");
                File.Replace(candidate, AppPath, backup);
                replaced = true;
                File.WriteAllText(Marker, args[2]);
                MessageBox.Show("업데이트 완료. 최신 프로그램을 실행합니다.", "HIS 업데이트");
            }
            catch (Exception e)
            {
                MessageBox.Show((replaced ? "EXE 교체 후 상태 기록 실패: " : "업데이트 실패. 기존 EXE 유지: ") + e.Message, "HIS 업데이트");
            }
            try
            {
                // Re-enter the new (or retained) program once without another network check.
                Process.Start(new ProcessStartInfo(AppPath, "--skip-update") { UseShellExecute = true, WorkingDirectory = Bin });
            }
            catch (Exception e) { MessageBox.Show("자동 재실행 실패: " + e.Message, "HIS"); }
        }

        private static string GitRun(string args, int seconds)
        {
            // Existing Git Credential Manager session only; no secrets stored by this app.
            string executable = Git;
            if (!File.Exists(executable)) executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "cmd", "git.exe");
            if (!File.Exists(executable)) throw new FileNotFoundException("승인된 Git 설치 경로를 찾지 못했습니다.");
            return Run(executable, args, seconds);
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
