using System.Diagnostics;

namespace HapticEngine;

enum Pattern { Continuous, Pulse, Burst, Rough, Periodic }
[Flags] enum Side { Left = 1, Right = 2, Both = 3 }

record Effect(string Id, string Name, Pattern Pattern, int Low, int High, double Gain,
    int Priority = 0, int Duration = 180, bool Simulated = false);
record Tuning(bool Enabled = true, double Gain = 1, int Low = 0, int High = 0);
record Profile(string Name, Dictionary<string, Tuning> Effects);
record Settings(int Version, bool Enabled, double Gain, bool Tray, bool Minimized, bool Diagnostics,
    Dictionary<string, GameSettings> Games);
record GameSettings(bool Enabled, string Path, string Selected, List<Profile> Profiles);
record struct Motor(int Low, int LowAmp, int High, int HighAmp);
record struct Output(Motor Left, Motor Right);

interface IGameIntegration : IDisposable
{
    string Id { get; }
    string Name { get; }
    IReadOnlyList<Effect> Effects { get; }
    bool Running { get; }
    string Status { get; }
    string Telemetry { get; }
    string Discover();
    bool IsInstalled(string root);
    string PluginPath(string root);
    string PluginFile { get; }
    bool Poll(Mixer mixer);
    void Reset();
}

sealed class Mixer
{
    sealed record Voice(Effect Effect, double Level, double Pitch, Side Side, long Started, long Updated);
    readonly Dictionary<(string, Side), Voice> voices = [];
    static long Now => Stopwatch.GetTimestamp();
    public string Active => string.Join(", ", voices.Values.Select(x => x.Effect.Name).Distinct());
    readonly double[] smoothed = new double[4];
    public void Clear()
    {
        voices.Clear();
        Array.Clear(smoothed);
    }

    public void Set(Effect effect, double level, double pitch = .5, Side side = Side.Both)
    {
        if (!double.IsFinite(level) || !double.IsFinite(pitch)) return;
        var key = (effect.Id, side);
        var now = Now;
        var start = voices.TryGetValue(key, out var old) && effect.Pattern is not (Pattern.Pulse or Pattern.Burst)
            ? old.Started : now;
        voices[key] = new(effect, Math.Clamp(level, 0, 1), Math.Clamp(pitch, 0, 1), side, start, now);
    }

    public Output Render(Profile profile, double gain)
    {
        var now = Now;
        Span<double> sum = stackalloc double[4];
        Span<double> lead = stackalloc double[4];
        Span<double> dominant = stackalloc double[4];
        Span<int> pitch = stackalloc int[4];
        sum.Clear();
        lead.Clear();
        dominant.Clear();
        pitch.Clear();
        foreach (var pair in voices)
        {
            var v = pair.Value;
            var e = v.Effect;
            var age = Stopwatch.GetElapsedTime(v.Started, now).TotalMilliseconds;
            var stale = Stopwatch.GetElapsedTime(v.Updated, now).TotalMilliseconds;
            double envelope = e.Pattern is Pattern.Pulse or Pattern.Burst ? 1 - age / e.Duration : 1 - Math.Max(0, stale - 40) / 90;
            if (envelope <= 0)
            {
                voices.Remove(pair.Key);
                continue;
            }

            var tuning = profile.Effects.GetValueOrDefault(e.Id) ?? new();
            if (!tuning.Enabled) continue;
            envelope *= e.Pattern switch
            {
                Pattern.Burst => age % 75 < 42 ? 1 : .12,
                Pattern.Rough => .25 + .75 * Random.Shared.NextDouble(),
                Pattern.Periodic => .5 + .5 * Math.Sin(age * Math.Tau / 108),
                _ => 1
            };
            var amplitude = v.Level * e.Gain * tuning.Gain * envelope * Math.Min(1, (age + 8) / 28);
            var low = tuning.Low > 0 ? tuning.Low : e.Low;
            var high = tuning.High > 0 ? tuning.High : e.High;
            var frequency = (int)Math.Round(low + (high - low) * v.Pitch);
            var band = frequency >= 256 ? 1 : 0;
            for (var motor = 0; motor < 2; motor++)
            {
                if ((v.Side & (Side)(1 << motor)) == 0) continue;
                var index = motor * 2 + band;
                sum[index] += amplitude;
                var rank = amplitude * (1 + e.Priority);
                if (rank <= dominant[index]) continue;
                dominant[index] = rank;
                lead[index] = amplitude;
                pitch[index] = frequency;
            }
        }

        for (int i = 0; i < sum.Length; i++)
        {
            var target = lead[i] + (sum[i] - lead[i]) * .28;
            var blend = dominant[i] > lead[i] ? .82 : .48;
            smoothed[i] += (target - smoothed[i]) * blend;
        }
        return new(Mix(smoothed.AsSpan(0, 2), pitch[..2], gain), Mix(smoothed.AsSpan(2, 2), pitch[2..], gain));
    }

    static Motor Mix(ReadOnlySpan<double> amplitude, ReadOnlySpan<int> pitch, double gain)
    {
        var low = pitch[0] == 0 ? 0 : amplitude[0];
        var high = pitch[1] == 0 ? 0 : amplitude[1];
        var scale = Math.Clamp(gain, 0, 1) * 720 / Math.Max(1, low + high);
        return new(pitch[0], (int)(low * scale), pitch[1], (int)(high * scale));
    }
}