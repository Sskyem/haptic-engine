using System.Diagnostics;
using System.Threading.Channels;

namespace HapticEngine;

sealed class ManagedController : IController
{
    readonly string folder;
    readonly object gate = new();
    readonly Channel<string> frames = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true
    });
    readonly CancellationTokenSource stop = new();
    Process? process;
    long seen;
    long retry;
    volatile bool ready;
    volatile string driver = "";
    volatile string bluetooth = "oczekiwanie na kontroler Bluetooth";
    volatile string status = "Uruchamianie Bluetooth";
    readonly Task pump;

    public ManagedController(string folder)
    {
        this.folder = folder;
        pump = Task.Run(Run);
    }

    public bool Online => Stopwatch.GetElapsedTime(Interlocked.Read(ref seen)).TotalMilliseconds < 2400 && Interlocked.Read(ref seen) != 0;
    public bool Connected => Online && ready;
    public string Status => Connected ? "Switch2Connect • Pro Controller • Bluetooth" :
        Online ? "USBIP: " + (driver.Length == 0 ? "sprawdzanie" : driver) + " • " + bluetooth : status;

    public void Send(Output? output) => frames.Writer.TryWrite(output is { } o
        ? $"HE1 {WireClock.Milliseconds} {o.Left.Low} {o.Left.LowAmp} {o.Left.High} {o.Left.HighAmp} {o.Right.Low} {o.Right.LowAmp} {o.Right.High} {o.Right.HighAmp}"
        : "HE1 idle");

    public void Reconnect()
    {
        lock (gate)
        {
            StopProcess();
            retry = 0;
        }
    }

    async Task Run()
    {
        try
        {
            await foreach (var frame in frames.Reader.ReadAllAsync(stop.Token))
            {
                lock (gate)
                {
                    if (process is null || process.HasExited)
                    {
                        StopProcess();
                        if (retry == 0 || Stopwatch.GetElapsedTime(retry).TotalSeconds >= 3)
                        {
                            retry = Stopwatch.GetTimestamp();
                            try { Start(); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                            { status = e.Message; }
                        }
                    }
                    if (process is null) continue;
                    try { process.StandardInput.WriteLine(frame); }
                    catch (IOException) { StopProcess(); }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    void Start()
    {
        var standard = Process.GetProcessesByName("Switch2Connect");
        try
        {
            if (standard.Length != 0)
            {
                status = "Zakończ osobny Switch2Connect z zasobnika";
                return;
            }
        }
        finally { foreach (var p in standard) p.Dispose(); }

        var location = BridgeLocation.Find(AppContext.BaseDirectory);
        if (location is null)
        {
            status = "Brak zainstalowanego komponentu Bluetooth";
            return;
        }

        Directory.CreateDirectory(folder);
        var config = Path.Combine(folder, "controller.yaml");
        if (!File.Exists(config))
        {
            var source = Path.Combine(location.Value.Root, "config.yaml");
            var workspace = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".research", "Switch2Connect-Haptic", "config.microsoft-store.backup.yaml"));
            if (File.Exists(workspace)) source = workspace;
            File.Copy(source, config);
        }

        var start = new ProcessStartInfo(location.Value.Python)
        {
            WorkingDirectory = location.Value.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("src/headless.py");
        start.Environment["HAPTIC_ENGINE_CONFIG"] = config;
        var child = new Process { StartInfo = start };
        child.OutputDataReceived += (_, e) =>
        {
            if (!ReferenceEquals(process, child) || e.Data is null) return;
            if (e.Data.StartsWith("HE1 usbip ", StringComparison.Ordinal))
            {
                driver = e.Data[10..] switch
                {
                    "healthy" => "gotowy",
                    "absent" => "brak sterownika",
                    "partial" => "niekompletna instalacja",
                    _ => "stan nieznany"
                };
            }
            if (e.Data.StartsWith("HE1 bluetooth ", StringComparison.Ordinal))
            {
                bluetooth = e.Data[14..] switch
                {
                    "pairing" => "parowanie kontrolera",
                    "connecting" => "łączenie kontrolera",
                    "no-radio" => "brak adaptera Bluetooth",
                    "scanner-error" => "błąd skanowania Bluetooth",
                    "link-error" => "połączenie nieudane • przytrzymaj SYNC",
                    _ => "oczekiwanie na kontroler Bluetooth"
                };
            }
            if (e.Data is not ("HE1 ready" or "HE1 waiting")) return;
            if (ready && e.Data == "HE1 waiting") bluetooth = "oczekiwanie na kontroler Bluetooth";
            ready = e.Data == "HE1 ready";
            Interlocked.Exchange(ref seen, Stopwatch.GetTimestamp());
        };
        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { } line && (line.Contains("Error", StringComparison.OrdinalIgnoreCase) || line.Contains("USBIP", StringComparison.OrdinalIgnoreCase)))
                status = line.Length > 240 ? line[..240] : line;
        };
        if (!child.Start()) { child.Dispose(); throw new IOException("Nie uruchomiono obsługi Bluetooth."); }
        process = child;
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        status = "Uruchamianie Bluetooth";
    }

    void StopProcess()
    {
        var child = process;
        process = null;
        ready = false;
        driver = "";
        bluetooth = "oczekiwanie na kontroler Bluetooth";
        Interlocked.Exchange(ref seen, 0);
        if (child is null) return;
        using (child)
        {
            if (child.HasExited) return;
            try { child.StandardInput.WriteLine("HE1 quit"); }
            catch (IOException) { }
            if (!child.WaitForExit(3500) && !child.HasExited) child.Kill(entireProcessTree: true);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        pump.GetAwaiter().GetResult();
        lock (gate) StopProcess();
        stop.Dispose();
    }
}