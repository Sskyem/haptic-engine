using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

static class Setup
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Haptic Engine");
    static readonly string App = Path.Combine(Root, "current");
    static readonly string Exe = Path.Combine(App, "HapticEngine.exe");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Haptic Engine";

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            using var mutex = new Mutex(true, @"Local\HapticEngine.Setup", out var first);
            if (!first) throw new IOException("Instalator jest już uruchomiony.");
            if (args.Contains("--uninstall")) { Uninstall(); return; }
            var verify = args.Contains("--verify");
            var update = args.Length == 2 && args[0] == "--wait" && int.TryParse(args[1], out _);
            if (!verify && !update && MessageBox.Show("Zainstalować Haptic Engine dla bieżącego użytkownika?", "Haptic Engine", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            using var progress = verify ? null : new SetupProgress();
            progress?.Show();
            if (update)
            {
                progress?.Set("Czekanie na zamknięcie Haptic Engine…");
                Process? old = null;
                try { old = Process.GetProcessById(int.Parse(args[1])); }
                catch (ArgumentException) { }
                using (old)
                    if (old is not null && !old.WaitForExit(15000)) throw new IOException("Zakończ Haptic Engine przed instalacją.");
            }
            if (!verify) EnsureClosed();
            Install(verify, update, progress);
        }
        catch (Exception e)
        {
            Environment.ExitCode = 1;
            MessageBox.Show(e.Message, "Haptic Engine Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static void EnsureClosed()
    {
        foreach (var name in new[] { "HapticEngine", "eurotrucks2" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var p in processes) p.Dispose();
            if (processes.Length > 0) throw new IOException($"Zakończ {name} przed instalacją.");
        }
    }

    static void Install(bool verify, bool update, SetupProgress? progress)
    {
        var work = verify ? Path.GetTempPath() : Root;
        Directory.CreateDirectory(work);
        var stage = Path.Combine(work, "stage-" + Guid.NewGuid().ToString("N"));
        var prior = Path.Combine(Root, "previous");
        if (!verify && !Directory.Exists(App) && Directory.Exists(prior)) Directory.Move(prior, App);
        try
        {
            progress?.Set("Rozpakowywanie plików…");
            Directory.CreateDirectory(stage);
            using (var input = File.OpenRead(Environment.ProcessPath!))
            using (var payload = new MemoryStream())
            using (var reader = new BinaryReader(input))
            {
                input.Seek(-16, SeekOrigin.End);
                var length = reader.ReadInt64();
                if (reader.ReadInt64() != 0x48455041434B3031 || length <= 0 ||
                    length > 1024L * 1024 * 1024 || length > input.Length - 16)
                    throw new InvalidDataException("Brak prawidłowych danych instalatora.");
                input.Seek(-16 - length, SeekOrigin.End);
                byte[] buffer = new byte[128 * 1024];
                for (long left = length; left > 0;)
                {
                    int count = (int)Math.Min(left, buffer.Length);
                    input.ReadExactly(buffer.AsSpan(0, count));
                    payload.Write(buffer, 0, count);
                    left -= count;
                }
                payload.Position = 0;
                using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
                zip.ExtractToDirectory(stage);
            }
            progress?.Set("Sprawdzanie nowej wersji…");
            RunCheck(Path.Combine(stage, "HapticEngine.exe"));
            if (verify) return;
            if (Directory.Exists(prior)) Directory.Delete(prior, true);
            progress?.Set("Instalowanie plików…");
            var upgraded = Directory.Exists(App);
            if (upgraded) Directory.Move(App, prior);
            try
            {
                Directory.Move(stage, App);
                RunCheck(Exe);
                MigrateController();
                Register();
                progress?.Set("Uruchamianie Haptic Engine…");
                using var launched = Process.Start(new ProcessStartInfo(Exe, update ? "--updated" : "") { UseShellExecute = true });
                if (launched is null || launched.WaitForExit(1500)) throw new IOException("Nowa aplikacja zakończyła pracę podczas startu.");
            }
            catch
            {
                if (Directory.Exists(App)) Directory.Move(App, stage);
                if (upgraded && Directory.Exists(prior))
                {
                    Directory.Move(prior, App);
                    Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true })?.Dispose();
                }
                throw;
            }
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    static void RunCheck(string exe)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, "--health-check") { CreateNoWindow = true })
            ?? throw new IOException("Nie uruchomiono testu instalacji.");
        if (!process.WaitForExit(20000))
        {
            process.Kill(true);
            throw new IOException("Przekroczono czas testu instalacji.");
        }
        if (process.ExitCode != 0) throw new IOException("Test instalacji nie powiódł się.");
    }

    sealed class SetupProgress : Form
    {
        readonly Label status = new() { AutoSize = true, Left = 18, Top = 18 };
        readonly ProgressBar bar = new() { Left = 18, Top = 50, Width = 342, Style = ProgressBarStyle.Marquee };

        public SetupProgress()
        {
            Text = "Instalowanie Haptic Engine";
            ClientSize = new(380, 92);
            ControlBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Controls.AddRange([status, bar]);
        }

        public void Set(string message)
        {
            status.Text = message;
            Refresh();
            Application.DoEvents();
        }
    }

    static void MigrateController()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var settings = Path.Combine(local, "Haptic Engine");
        var target = Path.Combine(settings, "controller.yaml");
        if (File.Exists(target)) return;
        var store = Path.Combine(local, "Packages", "Tagayama.Switch2Connect_pnz23bepxjt0p",
            "LocalCache", "Roaming", "Switch 2 Connect", "config.yaml");
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Switch 2 Connect", "config.yaml");
        var source = new[] { store, desktop }.FirstOrDefault(File.Exists);
        if (source is null) return;
        Directory.CreateDirectory(settings);
        File.Copy(source, target);
    }

    static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Haptic Engine.lnk");
    static void Register()
    {
        var uninstaller = Path.Combine(Root, "Uninstall.exe");
        if (!string.Equals(Environment.ProcessPath, uninstaller, StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(Environment.ProcessPath!);
            using var reader = new BinaryReader(input);
            input.Seek(-16, SeekOrigin.End);
            long stubLength = input.Length - 16 - reader.ReadInt64();
            input.Position = 0;
            using var output = File.Create(uninstaller);
            byte[] buffer = new byte[128 * 1024];
            while (stubLength > 0)
            {
                int count = (int)Math.Min(stubLength, buffer.Length);
                input.ReadExactly(buffer.AsSpan(0, count));
                output.Write(buffer, 0, count);
                stubLength -= count;
            }
        }
        var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        Directory.CreateDirectory(Path.GetDirectoryName(Shortcut)!);
        dynamic link = shell.CreateShortcut(Shortcut);
        link.TargetPath = Exe;
        link.WorkingDirectory = App;
        link.Save();
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Haptic Engine");
        key.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(Exe).FileVersion ?? "");
        key.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall");
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (run?.GetValue("HapticEngine") is string)
            run.SetValue("HapticEngine", $"\"{Exe}\" --startup");
    }

    static void Uninstall()
    {
        if (MessageBox.Show("Usunąć Haptic Engine? Profile pozostaną na tym komputerze.", "Haptic Engine", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        EnsureClosed();
        if (Directory.Exists(App)) Directory.Delete(App, true);
        var prior = Path.Combine(Root, "previous");
        if (Directory.Exists(prior)) Directory.Delete(prior, true);
        File.Delete(Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, true);
        run?.DeleteValue("HapticEngine", false);
    }
}