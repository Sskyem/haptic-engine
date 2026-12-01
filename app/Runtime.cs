using System.Diagnostics;



using System.Text.Json;

namespace HapticEngine;

interface IController : IDisposable
{
    string Status { get; }
    bool Connected { get; }
    bool Online { get; }
    void Send(Output? output);
}

sealed class Config
{
    public readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Haptic Engine");
    string FileName => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static Settings Defaults() => new(1, true, .65, true, false, false, []);
    public string LoadError { get; private set; } = "";
    bool protect;
    public Settings Load()
    {
        if (!File.Exists(FileName)) return Defaults();
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName));
            if (s?.Version != 1 || s.Games is null || s.Gain is < 0 or > 1 || s.Games.Values.Any(g =>
                g is null || g.Path is null || g.Profiles is null || !g.Profiles.All(Valid) || !g.Profiles.Any(p => p.Name == g.Selected)))
                throw new InvalidDataException("Nieobsługiwane lub uszkodzone ustawienia.");
            return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            protect = true;
            LoadError = e.Message;
            return Defaults();
        }
    }

    static bool Valid(Profile? p) => p?.Effects is not null && !string.IsNullOrWhiteSpace(p.Name) &&
        p.Effects.Values.All(t => t != null && t.Gain is >= 0 and <= 2 &&
            (t.Low == 0 && t.High == 0 || t.Low is >= 1 and <= 511 && t.High >= t.Low && t.High <= 511));
    public void Save(Settings s, bool reset = false)
    {
        if (protect && !reset) return;
        Directory.CreateDirectory(Folder);
        if (protect && File.Exists(FileName)) File.Copy(FileName, FileName + "." + DateTime.UtcNow.Ticks + ".bak");
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(s, Json));
        File.Move(FileName + ".tmp", FileName, true);
        protect = false;
    }
    record ProfileFile(int Version, string Game, Profile Profile);
    public static void Export(string path, string game, Profile p) => File.WriteAllText(path, JsonSerializer.Serialize(new ProfileFile(1, game, p), Json));
    public static Profile Import(string path, string game)
    {
        var file = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(path));
        if (file?.Version != 1 || file.Game != game || !Valid(file.Profile))
            throw new InvalidDataException("Nieprawidłowy profil lub profil innej gry.");
        return file.Profile;
    }
}

record Snapshot(string Controller, string Game, string Status, string Telemetry, string Effects, string Error, bool BridgeOnline = false);
record Preview(Effect Effect, Side Side, long Started, Profile Profile);
sealed class Runtime : IDisposable
{
    readonly AutoResetEvent changed = new(false);
    readonly Task worker;
    readonly Config config;
    volatile bool stopping;
    int reconnect;
    public void Reconnect() { Interlocked.Exchange(ref reconnect, 1); changed.Set(); }
    readonly Mixer mixer = new(), tester = new();
    public readonly IGameIntegration[] Games = [new Ets2()];
    public Settings Settings => Volatile.Read(ref settings);
    Settings settings;
    public Snapshot Snapshot => Volatile.Read(ref snapshot);
    Snapshot snapshot = new("Oczekiwanie", "", "", "", "", "");
    Preview? preview;
    public static Profile DefaultProfile() => new("Domyślny", []);
    public Runtime(Config config, Settings initial)
    {
        this.config = config;
        settings = WithGames(initial);
        worker = Task.Factory.StartNew(Loop, TaskCreationOptions.LongRunning);
    }

    Settings WithGames(Settings input)
    {
        var games = new Dictionary<string, GameSettings>(input.Games);
        foreach (var game in Games)
            if (!games.ContainsKey(game.Id)) games[game.Id] = new(true, game.Discover(), "Domyślny", [DefaultProfile()]);
        return input with { Games = games };
    }

    public void Update(Settings s, bool reset = false)
    {
        s = WithGames(s);
        config.Save(s, reset);
        Volatile.Write(ref settings, s);
        changed.Set();
    }

    public void Test(Effect e, Tuning tuning, Side side)
    {
        Volatile.Write(ref preview, new(e, side, Stopwatch.GetTimestamp(), new("Test", new() { [e.Id] = tuning with { Enabled = true } })));
        changed.Set();
    }

    void Loop()
    {
        using var backend = new ManagedController(config.Folder);
        IGameIntegration? selected = null;
        Preview? lastTest = null;
        bool outputActive = false;
        long ping = 0;
        string error = config.LoadError, previousStatus = "";
        while (!stopping)
        {
            if (Interlocked.Exchange(ref reconnect, 0) != 0) backend.Reconnect();
            var s = Settings;
            var game = s.Enabled ? Games.FirstOrDefault(g => s.Games[g.Id].Enabled && g.Running) : null;
            if (game != selected)
            {
                mixer.Clear();
                selected?.Reset();
                selected = game;
            }
            var test = Volatile.Read(ref preview);
            var testing = s.Enabled && test != null && Stopwatch.GetElapsedTime(test.Started).TotalMilliseconds <
                Math.Max(900, test.Effect.Duration);
            var live = game?.Poll(mixer) == true;
            if (!live || !backend.Connected) mixer.Clear();
            if (testing && test != null && backend.Connected)
            {
                if (lastTest != test) tester.Clear();
                if (lastTest != test || test.Effect.Pattern is not (Pattern.Pulse or Pattern.Burst))
                    tester.Set(test.Effect, .8, .5, test.Side);
                lastTest = test;
            }
            else
            {
                tester.Clear();
                lastTest = null;
            }

            Output? output = null;
            if (backend.Connected)
            {
                if (testing && test != null) output = tester.Render(test.Profile, s.Gain);
                else if (live && game != null)
                {
                    var g = s.Games[game.Id];
                    output = mixer.Render(g.Profiles.First(x => x.Name == g.Selected), s.Gain);
                }
            }
            if (output != null || outputActive || ping == 0 || Stopwatch.GetElapsedTime(ping).TotalMilliseconds >= (game != null || testing ? 350 : 900))
            {
                backend.Send(output);
                ping = Stopwatch.GetTimestamp();
            }
            outputActive = output != null;
            var nextStatus = game?.Status ?? (s.Enabled ? "Bezczynność" : "Wstrzymano");
            var logStatus = backend.Status + " | " + nextStatus;
            if (s.Diagnostics && previousStatus != logStatus)
            {
                try
                {
                    Directory.CreateDirectory(config.Folder);
                    var log = Path.Combine(config.Folder, "diagnostics.log");
                    if (File.Exists(log) && new FileInfo(log).Length > 1_000_000) File.Move(log, log + ".1", true);
                    File.AppendAllText(log, $"{DateTimeOffset.Now:O} {logStatus}{Environment.NewLine}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
            }
            previousStatus = logStatus;
            Volatile.Write(ref snapshot, new(backend.Status, game?.Name ?? "—", nextStatus,
                s.Diagnostics ? game?.Telemetry ?? "" : "", s.Diagnostics ? (testing ? tester.Active : mixer.Active) : "", error, backend.Online));
            changed.WaitOne(live || testing ? 15 : game != null ? 80 : 900);
        }
    }

    public void Dispose()
    {
        stopping = true;
        changed.Set();
        try { worker.GetAwaiter().GetResult(); }
        finally
        {
            foreach (var game in Games) game.Dispose();
            changed.Dispose();
        }
    }
}