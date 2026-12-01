using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HapticEngine;

sealed class Ets2 : IGameIntegration
{
    public string Id => "ets2";
    public string Name => "Euro Truck Simulator 2";
    public bool IsInstalled(string root) => root.Length > 0 && File.Exists(Path.Combine(root, "bin", "win_x64", "eurotrucks2.exe"));
    public string PluginFile => "haptic_ets2.dll";
    public string PluginPath(string root) => Path.Combine(root, "bin", "win_x64", "plugins", PluginFile);
    public IReadOnlyList<Effect> Effects { get; } =
    [
        new("engine", "Silnik podczas jazdy z gazem", Pattern.Continuous, 96, 235, .29),
        new("start", "Rozruch – symulowany", Pattern.Burst, 85, 145, .43, 2, 420, true),
        new("stop", "Gaszenie", Pattern.Pulse, 70, 125, .32, 1, 420),
        new("shift", "Zmiana biegu", Pattern.Pulse, 150, 203, .45, 3, 125),
        new("road", "Tekstura nawierzchni – symulowana", Pattern.Rough, 263, 390, .27, Simulated: true),
        new("suspension", "Zawieszenie – symulowane", Pattern.Rough, 75, 135, .37, 1, Simulated: true),
        new("impact", "Kolizja – symulowana", Pattern.Pulse, 70, 170, .65, 4, 225, true),
        new("brake", "Hamowanie", Pattern.Continuous, 126, 201, .23),
        new("left", "Kierunkowskaz lewy", Pattern.Pulse, 300, 330, .16, 2, 85),
        new("right", "Kierunkowskaz prawy", Pattern.Pulse, 300, 330, .16, 2, 85),
        new("motorBrake", "Hamulec silnikowy", Pattern.Periodic, 102, 162, .30, 1),
        new("retarder", "Retarder", Pattern.Continuous, 282, 421, .29, 1),
        new("idle", "Silnik na biegu jałowym", Pattern.Periodic, 85, 120, .15),
        new("rev", "Gazowanie na postoju", Pattern.Continuous, 120, 310, .40, 1),
        new("coast", "Silnik podczas jazdy bez gazu", Pattern.Continuous, 96, 235, .19)
    ];

    Socket? socket;
    long checkedAt;
    bool running;
    Sample? previous;
    public string Status { get; private set; } = "Oczekiwanie na grę";
    public string Telemetry => last is { Active: true } value && Status == "Telemetria aktywna" ?
        $"{value.Rpm:0} rpm  •  {Math.Abs(value.Speed) * 3.6:0} km/h  •  bieg {value.Gear}  •  hamulec {value.Brake:P0}  •  nawierzchnia #{value.Surface}" : "";
    public bool Running
    {
        get
        {
            if (checkedAt == 0 || Stopwatch.GetElapsedTime(checkedAt).TotalMilliseconds >= (running ? 350 : 1500))
            {
                checkedAt = Stopwatch.GetTimestamp();
                var processes = Process.GetProcessesByName("eurotrucks2");
                running = processes.Length > 0;
                foreach (var process in processes) process.Dispose();
            }
            return running;
        }
    }

    record Sample(long Time, bool Active, double Rpm, double Speed, double Throttle, double Brake,
        int Gear, bool MotorBrake, int Retarder, bool Left, bool Right, double Vertical,
        double Longitudinal, double Damage, uint Surface, double Pedal);

    public bool Poll(Mixer mixer)
    {
        try
        {
            if (socket is null)
            {
                var listener = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
                {
                    Blocking = false, ExclusiveAddressUse = true
                };
                try { listener.Bind(new IPEndPoint(IPAddress.Loopback, 38726)); }
                catch { listener.Dispose(); throw; }
                socket = listener;
            }

            Span<byte> packet = stackalloc byte[512];
            Sample? newest = null;
            for (int i = 0; i < 128 && socket.Available > 0; i++)
            {
                var length = socket.Receive(packet);
                var fields = Encoding.ASCII.GetString(packet[..length]).Split(' ');
                if (TryRead(fields, out var received)) newest = received;
            }

            if (newest is not null)
            {
                last = newest;
                if (!newest.Active) previous = null;
            }

            if (last == null || WireClock.Milliseconds - last.Time is < 0 or > 175)
            {
                Status = "Oczekiwanie na świeżą telemetrię";
                previous = null;
                return false;
            }

            Status = last.Active ? "Telemetria aktywna" : "Pauza / menu";
            if (!last.Active)
            {
                return false;
            }

            Apply(last, mixer);
            previous = last;
            return true;
        }
        catch (SocketException e)
        {
            Status = e.Message;
            Reset();
            return false;
        }
    }

    Sample? last;
    static bool TryRead(string[] f, out Sample? result)
    {
        result = null;
        if (f.Length is not (16 or 17) || f[0] != "HE1" || !long.TryParse(f[1], out var stamp)) return false;
        Span<double> v = stackalloc double[f.Length - 2];
        for (int i = 0; i < v.Length; i++)
            if (!double.TryParse(f[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) ||
                !double.IsFinite(v[i]) || Math.Abs(v[i]) > uint.MaxValue) return false;
        result = new(stamp, v[0] == 1, v[1], v[2], v[3], v[4], (int)v[5], v[6] == 1, (int)v[7],
            v[8] == 1, v[9] == 1, v[10], v[11], v[12], (uint)v[13], v.Length == 15 ? v[14] : v[3]);
        return true;
    }

    internal static (double Idle, double Rev, double Driving) EngineBlend(double rpm, double speed, double throttle)
    {
        if (rpm <= 300) return default;
        var driving = Math.Clamp((Math.Abs(speed) - .25) / .55, 0, 1);
        var rev = Math.Max(Math.Clamp((throttle - .04) / .24, 0, 1), Math.Clamp((rpm - 900) / 550, 0, 1));
        return ((1 - driving) * (1 - rev), (1 - driving) * rev, driving);
    }

    internal static double DriveThrottle(double pedal) => Math.Clamp((pedal - .02) / .06, 0, 1);

    void Apply(Sample s, Mixer mixer)
    {
        void Set(int i, double level, double pitch = .5, Side side = Side.Both) => mixer.Set(Effects[i], level, pitch, side);
        double speed = Math.Abs(s.Speed);
        double rpm = Math.Clamp((s.Rpm - 450) / 1850, 0, 1);
        var engine = EngineBlend(s.Rpm, speed, s.Throttle);
        var accelerating = DriveThrottle(s.Pedal);
        Set(0, engine.Driving * accelerating * (.24 + .38 * rpm + .38 * s.Throttle), rpm);
        Set(14, engine.Driving * (1 - accelerating) * (.24 + .38 * rpm), rpm);
        Set(12, engine.Idle * .8, Math.Clamp((s.Rpm - 450) / 450, 0, 1));
        Set(13, engine.Rev * (.30 + .46 * rpm + .24 * s.Throttle), rpm);
        var surfaceChange = previous is { } approach && s.Surface != approach.Surface;
        Set(4, speed / 30 * (.42 + Math.Min(.38, Math.Abs(s.Vertical) / 8) + (surfaceChange ? .20 : 0)), speed / 32);
        Set(5, speed > 1 ? Math.Abs(s.Vertical) / 10 : 0);
        Set(7, speed > 1 ? s.Brake : 0, speed / 30);
        Set(10, s.MotorBrake && s.Rpm > 450 ? .35 + rpm * .65 : 0, rpm);
        Set(11, speed > 1 ? s.Retarder / 5d : 0, s.Retarder / 5d);
        if (previous is not { } p) return;
        if (p.Rpm < 300 && s.Rpm >= 300) Set(1, .9);
        if (p.Rpm >= 300 && s.Rpm < 300) Set(2, .8);
        if (p.Gear != s.Gear && s.Gear != 0) Set(3, speed > 2 ? .75 : .40);
        if (s.Damage - p.Damage > .0005 && Math.Abs(s.Longitudinal) > 2)
            Set(6, Math.Clamp((s.Damage - p.Damage) * 10 + Math.Abs(s.Longitudinal) / 20, .25, 1));
        if (s.Left && !p.Left) Set(8, 1, .5, Side.Left);
        if (s.Right && !p.Right) Set(9, 1, .5, Side.Right);
    }

    public string Discover()
    {
        var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        var root = steam?.GetValue("SteamPath") as string;
        steam?.Dispose();
        if (string.IsNullOrWhiteSpace(root)) return "";
        List<string> roots = [root];
        var libraries = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraries))
            foreach (Match match in Regex.Matches(File.ReadAllText(libraries), "\\\"path\\\"\\s+\\\"([^\\\"]+)\\\""))
                roots.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
        foreach (var library in roots)
        {
            var path = Path.Combine(library, "steamapps", "common", "Euro Truck Simulator 2");
            if (IsInstalled(path)) return path;
        }
        return "";
    }

    public void Reset()
    {
        previous = last = null;
        socket?.Dispose();
        socket = null;
    }
    public void Dispose() => Reset();
}