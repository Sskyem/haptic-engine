using System.Diagnostics;
using Microsoft.Win32;

namespace HapticEngine;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            SelfTest.Run();
            return;
        }
        if (args.Contains("--health-check"))
        {
            var location = BridgeLocation.Find(AppContext.BaseDirectory);
            if (location is null) { Environment.ExitCode = 1; return; }
            using var child = Process.Start(new ProcessStartInfo(location.Value.Python, "src/headless.py --check")
            { WorkingDirectory = location.Value.Root, CreateNoWindow = true, UseShellExecute = false });
            if (child is null) { Environment.ExitCode = 1; return; }
            if (!child.WaitForExit(15000)) { child.Kill(true); Environment.ExitCode = 1; return; }
            Environment.ExitCode = child.ExitCode;
            return;
        }
        using var mutex = new Mutex(true, @"Local\HapticEngine.App.1", out var first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        var config = new Config();
        var initial = config.Load();
        using var runtime = new Runtime(config, initial);
        var measure = args.Contains("--measure");
        using var window = new MainWindow(runtime, config, measure || args.Contains("--startup") && initial.Minimized, measure, args.Contains("--updated"));
        Application.Run(window);
    }
}

sealed class MainWindow : Form
{
    static readonly Color Canvas = Color.FromArgb(22, 24, 31);
    static readonly Color Panel = Color.FromArgb(35, 38, 48);
    static readonly Color TextColor = Color.FromArgb(228, 233, 241);
    static readonly Color Mint = Color.FromArgb(115, 231, 189);
    readonly Runtime runtime;
    readonly Config config;
    readonly Updates updates;
    UpdateManifest? available;
    string? downloaded;
    string updateStatus = "";
    bool updating;
    Label? updateLabel;
    ProgressBar? updateBar;
    int? updatePercent;
    readonly bool startHidden, measure;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 300 };
    readonly FlowLayoutPanel content = new();
    readonly Dictionary<string, Button> navigation = [];
    readonly List<Label> live = [];
    IGameIntegration game;
    string page = "Dashboard";
    bool exiting;

    Settings Settings => runtime.Settings;
    GameSettings Game => Settings.Games[game.Id];
    Profile Profile => Game.Profiles.First(p => p.Name == Game.Selected);

    public MainWindow(Runtime runtime, Config config, bool startHidden, bool measure, bool updated)
    {
        this.runtime = runtime;
        this.config = config;
        updates = new(config.Folder);
        this.startHidden = startHidden;
        this.measure = measure;
        if (updated) { page = "Settings"; updateStatus = "Aktualizacja zainstalowana"; }
        game = runtime.Games[0];
        Text = "Haptic Engine";
        Font = new("Segoe UI", 10);
        BackColor = Canvas;
        ForeColor = TextColor;
        MinimumSize = new(720, 470);
        Size = new(870, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        var rail = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, Width = 178, BackColor = Panel, Padding = new(14),
            FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        rail.Controls.Add(new Label { Text = "HAPTIC ENGINE", ForeColor = Mint, AutoSize = true, Margin = new(3, 10, 0, 24) });
        foreach (var name in new[] { "Dashboard", "Games", "Effects", "Controller", "Settings", "Diagnostics" })
        {
            var button = MakeButton(name, () => { page = name; Draw(); });
            button.Width = 144;
            navigation.Add(name, button);
            rail.Controls.Add(button);
        }

        content.Dock = DockStyle.Fill;
        content.AutoScroll = true;
        content.Padding = new(24, 14, 14, 20);
        content.FlowDirection = FlowDirection.TopDown;
        content.WrapContents = false;
        Controls.Add(content);
        Controls.Add(rail);

        tray = new NotifyIcon { Text = Text, Icon = Icon };
        tray.DoubleClick += (_, _) => RestoreWindow();
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("Otwórz", null, (_, _) => RestoreWindow());
        tray.ContextMenuStrip.Items.Add("Zakończ", null, (_, _) => { exiting = true; Close(); });
        timer.Tick += (_, _) => RefreshLive();
        VisibleChanged += (_, _) => UpdateTimer();
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && Settings.Tray) HideToTray();
            UpdateTimer();
        };
        FormClosing += (_, e) =>
        {
            if (exiting || measure || !Settings.Tray || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            HideToTray();
        };
        Draw();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!measure && updateStatus.Length == 0) BeginInvoke(async () => { if (updates.Due) await CheckUpdates(); });
        if (startHidden) BeginInvoke(() =>
        {
            if (Settings.Tray && !measure) HideToTray();
            else WindowState = FormWindowState.Minimized;
        });
    }

    void UpdateTimer() => timer.Enabled = Visible && WindowState != FormWindowState.Minimized;
    void HideToTray() { tray.Visible = true; Hide(); }
    void RestoreWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); tray.Visible = false; }

    void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    Button MakeButton(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Panel, ForeColor = TextColor, Padding = new(8, 3, 8, 3) };
        b.FlatAppearance.BorderColor = Color.FromArgb(68, 75, 90);
        b.Click += (_, _) => Guard(onClick);
        return b;
    }

    Label Label(string text, bool heading = false)
    {
        var l = new Label { Text = text, AutoSize = true, MaximumSize = new(505, 0), Margin = new(3, 6, 3, 8) };
        if (heading) { l.Font = new(Font.FontFamily, 21, FontStyle.Bold); l.ForeColor = Mint; }
        return l;
    }

    void StatusLabel()
    {
        var label = Label("");
        live.Add(label);
        content.Controls.Add(label);
    }

    void RefreshLive()
    {
        var s = runtime.Snapshot;
        string[] fields = page switch
        {
            "Dashboard" => [s.Controller, $"Gra   {s.Game}", $"Telemetria   {s.Status}"],
            "Controller" => [s.Controller],
            "Diagnostics" => [s.Controller, s.Status, s.Telemetry, s.Effects, s.Error],
            _ => []
        };
        for (int i = 0; i < fields.Length && i < live.Count; i++)
            if (live[i].Text != fields[i]) live[i].Text = fields[i];
    }

    CheckBox Toggle(string name, bool value, Action<bool> change)
    {
        var box = new CheckBox { Text = name, Checked = value, AutoSize = true, Margin = new(4, 8, 4, 8) };
        box.CheckedChanged += (_, _) => Guard(() => change(box.Checked));
        return box;
    }

    NumericUpDown Number(int value, int min, int max, Action<int>? change = null)
    {
        var n = new NumericUpDown { Minimum = min, Maximum = max, Value = value, Width = 74, BackColor = Panel, ForeColor = TextColor };
        if (change != null) n.ValueChanged += (_, _) => Guard(() => change((int)n.Value));
        return n;
    }

    void Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 2, 0, 4), BackColor = Canvas };
        row.Controls.AddRange(controls);
        content.Controls.Add(row);
    }

    void Draw()
    {
        content.SuspendLayout();
        while (content.Controls.Count > 0) content.Controls[0].Dispose();
        live.Clear();
        foreach (var (name, button) in navigation) button.ForeColor = name == page ? Mint : TextColor;
        content.Controls.Add(Label(page, true));
        switch (page)
        {
            case "Dashboard":
                StatusLabel(); StatusLabel(); StatusLabel();
                content.Controls.Add(MakeButton("Połącz ponownie", runtime.Reconnect));
                content.Controls.Add(Toggle("Włącz Haptic Engine", Settings.Enabled, v => runtime.Update(Settings with { Enabled = v })));
                GlobalGain();
                break;
            case "Games": DrawGames(); break;
            case "Effects": DrawEffects(); break;
            case "Controller": DrawController(); break;
            case "Settings":
                DrawUpdates();
                content.Controls.Add(Toggle("Autostart z Windowsem", IsAutoStart(), AutoStart));
                content.Controls.Add(Toggle("Uruchamiaj zminimalizowany przy autostarcie", Settings.Minimized,
                    v => runtime.Update(Settings with { Minimized = v })));
                content.Controls.Add(Toggle("Minimalizuj do zasobnika", Settings.Tray,
                    v => runtime.Update(Settings with { Tray = v })));
                DiagnosticsToggle();
                GlobalGain();

                content.Controls.Add(MakeButton("Przywróć ustawienia domyślne", () =>
                {
                    if (MessageBox.Show(this, "Przywrócić ustawienia i usunąć zapisane profile?", Text,
                        MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    runtime.Update(Config.Defaults(), reset: true);
                    AutoStart(false);
                    Draw();
                }));
                break;
            case "Diagnostics":
                DiagnosticsToggle();
                for (int i = 0; i < 5; i++) StatusLabel();
                content.Controls.Add(Label(Path.Combine(config.Folder, "diagnostics.log")));
                break;
        }
        content.ResumeLayout();
        RefreshLive();
    }

    void DrawUpdates()
    {
        content.Controls.Add(Label($"Aktualizacje   •   Wersja {Updates.Current.ToString(3)}"));
        updateLabel = Label(updateStatus);
        updateBar = new ProgressBar { Width = 340, Visible = updating };
        content.Controls.Add(updateLabel);
        content.Controls.Add(updateBar);
        RefreshUpdateProgress();
        if (available is { } release)
            content.Controls.Add(Label($"Wersja {release.Version}{Environment.NewLine}{release.Notes}"));
        var check = MakeButton("Sprawdź aktualizacje", () => _ = CheckUpdates());
        check.Enabled = !updating;
        if (available is null) Row(check);
        else
        {
            var install = MakeButton(downloaded is null ? "Pobierz i zainstaluj" : "Zainstaluj pobraną wersję",
                () => _ = InstallUpdate());
            install.Enabled = !updating;
            Row(check, install);
        }
    }

    void RefreshUpdateProgress()
    {
        if (page != "Settings" || updateLabel is null || updateBar is null || updateLabel.IsDisposed) return;
        updateLabel.Text = updateStatus;
        updateBar.Visible = updating;
        updateBar.Style = updatePercent.HasValue ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
        if (updatePercent is int percent) updateBar.Value = percent;
    }

    async Task CheckUpdates()
    {
        if (updating) return;
        updating = true;
        updatePercent = null;
        updateStatus = "Sprawdzanie wydań…";
        if (page == "Settings") Draw();
        try
        {
            available = await updates.Check();
            downloaded = null;
            updateStatus = available is null ? "Brak nowszego wydania" : "Dostępna aktualizacja";
        }
        catch (Exception e) { updateStatus = e.Message; }
        finally { updating = false; if (!IsDisposed && page == "Settings") Draw(); }
    }

    async Task InstallUpdate()
    {
        if (updating || available is null) return;
        updating = true;
        updatePercent = null;
        updateStatus = downloaded is null ? "Łączenie z GitHubem…" : "Sprawdzanie instalatora…";
        Draw();
        try
        {
            var progress = new Progress<(long Received, long? Total)>(value =>
            {
                if (!updating || downloaded is not null) return;
                var mib = value.Received / 1048576d;
                if (value.Total is > 0)
                {
                    updatePercent = (int)Math.Clamp(100d * value.Received / value.Total.Value, 0, 100);
                    updateStatus = $"Pobieranie {available.Version}  •  {updatePercent}%  •  {mib:0.0} / {value.Total.Value / 1048576d:0.0} MiB";
                }
                else updateStatus = $"Pobieranie {available.Version}  •  {mib:0.0} MiB";
                RefreshUpdateProgress();
            });
            downloaded ??= await updates.Download(available, progress);
            if (IsDisposed) return;
            if (runtime.Games.Any(game => game.Running))
            {
                updateStatus = "Pobrano. Zamknij ETS2 i wybierz instalację ponownie.";
                return;
            }
            updateStatus = $"Wersja {available.Version} pobrana. Gotowa do instalacji.";
            RefreshUpdateProgress();
            if (MessageBox.Show(this, "Zakończyć Haptic Engine i zainstalować aktualizację?",
                Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            updateStatus = "Weryfikowanie instalatora…";
            updatePercent = null;
            RefreshUpdateProgress();
            if (!await Updates.Matches(downloaded, available.Sha256))
            {
                downloaded = null;
                throw new InvalidDataException("Pobrany instalator zmienił się. Pobierz go ponownie.");
            }
            updateStatus = "Uruchamianie instalatora…";
            RefreshUpdateProgress();
            using var setup = Process.Start(new ProcessStartInfo(downloaded, $"--wait {Environment.ProcessId}") { UseShellExecute = true });
            if (setup is null) throw new IOException("Nie uruchomiono instalatora.");
            exiting = true;
            Close();
        }
        catch (Exception e) { updateStatus = e.Message; }
        finally { updating = false; if (!IsDisposed && page == "Settings") Draw(); }
    }

    void GlobalGain() => Row(Label("Siła globalna (%)"), Number((int)Math.Round(Settings.Gain * 100), 0, 100,
        v => runtime.Update(Settings with { Gain = v / 100d })));
    void DiagnosticsToggle() => content.Controls.Add(Toggle("Włącz podgląd i log diagnostyczny",
        Settings.Diagnostics, v => runtime.Update(Settings with { Diagnostics = v })));

    void UpdateGame(GameSettings value)
    {
        var games = new Dictionary<string, GameSettings>(Settings.Games) { [game.Id] = value };
        runtime.Update(Settings with { Games = games });
    }

    void GamePicker()
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250, BackColor = Panel, ForeColor = TextColor };
        box.Items.AddRange(runtime.Games.Select(g => g.Name).Cast<object>().ToArray());
        box.SelectedIndex = Array.IndexOf(runtime.Games, game);
        box.SelectedIndexChanged += (_, _) => { game = runtime.Games[box.SelectedIndex]; Draw(); };
        content.Controls.Add(box);
    }

    void DrawGames()
    {
        GamePicker();
        var root = Game.Path;
        var found = game.IsInstalled(root);
        var installed = found && File.Exists(game.PluginPath(root));
        var packaged = Path.Combine(AppContext.BaseDirectory, game.PluginFile);
        var pluginUpdate = installed && File.Exists(packaged)
            && PluginDigest(packaged) != PluginDigest(game.PluginPath(root));
        content.Controls.Add(Label(pluginUpdate ? "Dostępna wymiana wtyczki ETS2" : installed ? "Wtyczka jest w katalogu gry" : found ? "Gra wykryta • wtyczka niedostępna" : "Wskaż katalog gry"));
        content.Controls.Add(Label(root));
        Row(MakeButton("Wykryj grę", () => { UpdateGame(Game with { Path = game.Discover() }); Draw(); }),
            MakeButton("Wybierz katalog", () =>
            {
                using var dialog = new FolderBrowserDialog();
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                UpdateGame(Game with { Path = dialog.SelectedPath });
                Draw();
            }));
        if (pluginUpdate)
            Row(MakeButton("Zaktualizuj wtyczkę", () =>
            {
                if (game.Running) throw new IOException("Zamknij ETS2 przed aktualizacją wtyczki.");
                var target = game.PluginPath(Game.Path);
                File.Copy(packaged, target + ".new", true);
                File.Replace(target + ".new", target, null);
                Draw();
            }));
        if (found)
            Row(MakeButton(installed ? "Usuń wtyczkę" : "Zainstaluj wtyczkę", () =>
            {
                if (game.Running) throw new IOException("Zamknij ETS2 przed zmianą wtyczki.");
                var path = game.PluginPath(Game.Path);
                if (installed)
                {
                    if (MessageBox.Show(this, "Usunąć wtyczkę Haptic Engine z katalogu gry?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                    File.Delete(path);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Copy(Path.Combine(AppContext.BaseDirectory, game.PluginFile), path);
                }
                Draw();
            }));
        content.Controls.Add(Toggle("Włącz integrację", Game.Enabled, v => UpdateGame(Game with { Enabled = v })));
        DrawProfiles();
    }

    static string PluginDigest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    void DrawProfiles()
    {
        var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 185, BackColor = Panel, ForeColor = TextColor };
        list.Items.AddRange(Game.Profiles.Select(p => p.Name).Cast<object>().ToArray());
        list.SelectedItem = Game.Selected;
        list.SelectedIndexChanged += (_, _) => Guard(() => UpdateGame(Game with { Selected = (string)list.SelectedItem! }));
        Row(Label("Aktywny profil"), list);
        var name = new TextBox { PlaceholderText = "Nazwa nowego profilu", Width = 185, BackColor = Panel, ForeColor = TextColor };
        Row(name, MakeButton("Utwórz", () =>
        {
            var value = name.Text.Trim();
            if (value.Length == 0) throw new ArgumentException("Wpisz nazwę profilu.");
            AddProfile(new(value, []));
        }));
        Row(MakeButton("Importuj", () =>
        {
            using var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog(this) == DialogResult.OK) AddProfile(Config.Import(dialog.FileName, game.Id));
        }), MakeButton("Eksportuj", () =>
        {
            using var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "profil.json" };
            if (dialog.ShowDialog(this) == DialogResult.OK) Config.Export(dialog.FileName, game.Id, Profile);
        }), MakeButton("Resetuj profil", () => ReplaceProfile(Profile with { Effects = [] })));
    }

    void AddProfile(Profile p)
    {
        if (Game.Profiles.Any(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Profil o tej nazwie już istnieje.");
        UpdateGame(Game with { Selected = p.Name, Profiles = [..Game.Profiles, p] });
        Draw();
    }

    void ReplaceProfile(Profile profile) => UpdateGame(Game with
    {
        Profiles = Game.Profiles.Select(x => x.Name == profile.Name ? profile : x).ToList()
    });

    void SaveTuning(Effect e, Tuning tuning)
    {
        var p = Profile;
        ReplaceProfile(p with { Effects = new Dictionary<string, Tuning>(p.Effects) { [e.Id] = tuning } });
    }

    void DrawEffects()
    {
        GamePicker();
        content.Controls.Add(Label($"Profil   {Profile.Name}"));
        content.Controls.Add(Label("Zakres częstotliwości w kodach HD Rumble 2 (1–511)"));
        foreach (var e in game.Effects)
        {
            var t = Profile.Effects.GetValueOrDefault(e.Id) ?? new();
            content.Controls.Add(Label(e.Name));
            var gain = Number((int)Math.Round(t.Gain * 100), 0, 200);
            var low = Number(t.Low > 0 ? t.Low : e.Low, 1, 511);
            var high = Number(t.High > 0 ? t.High : e.High, 1, 511);
            var enabled = Toggle("Wł.", t.Enabled, _ => { });
            Tuning Read() => new(enabled.Checked, (int)gain.Value / 100d, (int)low.Value, (int)high.Value);
            void Save() => Guard(() => SaveTuning(e, Read()));
            enabled.CheckedChanged += (_, _) => Save();
            gain.ValueChanged += (_, _) => Save();
            low.ValueChanged += (_, _) => { if (high.Value < low.Value) high.Value = low.Value; Save(); };
            high.ValueChanged += (_, _) => { if (low.Value > high.Value) low.Value = high.Value; Save(); };
            Row(enabled, Label("%"), gain, Label("Od"), low, Label("Do"), high,
                MakeButton("Test", () => runtime.Test(e, Read(), Side.Both)));
        }
    }

    void DrawController()
    {
        StatusLabel();
        content.Controls.Add(MakeButton("Połącz ponownie", runtime.Reconnect));
        var amp = Number(45, 0, 100);
        var frequency = Number(190, 1, 511);
        Row(Label("Amplituda (%)"), amp, Label("Kod częstotliwości"), frequency);
        void Test(Side side, Pattern pattern)
        {
            var code = (int)frequency.Value;
            runtime.Test(new("test", "Test kontrolera", pattern, code, code, (int)amp.Value / 100d, Duration: 350), new(), side);
        }
        Row(MakeButton("Lewy", () => Test(Side.Left, Pattern.Continuous)),
            MakeButton("Prawy", () => Test(Side.Right, Pattern.Continuous)),
            MakeButton("Oba", () => Test(Side.Both, Pattern.Continuous)),
            MakeButton("Seria impulsów", () => Test(Side.Both, Pattern.Burst)));
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static bool IsAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("HapticEngine") is string;
    }

    static void AutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("HapticEngine", $"\"{Application.ExecutablePath}\" --startup");
        else key.DeleteValue("HapticEngine", false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {

            timer.Dispose();
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        base.Dispose(disposing);
    }
}