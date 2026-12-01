namespace HapticEngine;

static class SelfTest
{
    public static void Run()
    {
        Check(Ets2.EngineBlend(0, 0, 1) == default);
        Check(Ets2.EngineBlend(650, 0, 0) == (1, 0, 0));
        Check(Ets2.EngineBlend(1700, 0, .8) == (0, 1, 0));
        Check(Ets2.EngineBlend(1500, 12, .5) == (0, 0, 1));
        Check(Ets2.DriveThrottle(0) == 0);
        Check(Ets2.DriveThrottle(.01) == 0);
        Check(Ets2.DriveThrottle(.4) == 1);
        Check(Ets2.DriveThrottle(.05) is > 0 and < 1);
        var transition = Ets2.EngineBlend(800, .5, .15);
        Check(transition.Idle > 0 && transition.Rev > 0 && transition.Driving > 0);
        using (var signer = System.Security.Cryptography.RSA.Create(2048))
        {
            var manifest = new UpdateManifest("1.2.3",
                "https://github.com/Sskyem/haptic-engine/releases/download/v1.2.3/HapticEngineSetup.exe",
                new string('A', 64), "Test");
            var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest);
            var signature = signer.SignData(body, System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            Check(Updates.Verify(body, signature, signer) == manifest);
            body[0] ^= 1;
            try { Updates.Verify(body, signature, signer); throw new Exception("Invalid update accepted."); }
            catch (InvalidDataException) { }
        }
        var mixer = new Mixer();
        var effect = new Effect("a", "Test", Pattern.Continuous, 120, 120, 1);
        var profile = new Profile("Test", []);
        mixer.Set(effect, 1, side: Side.Right);
        var output = mixer.Render(profile, 1);
        Check(output.Left.LowAmp == 0 && output.Right.LowAmp > 0 && output.Right.Low == 120);
        var disabled = profile with { Effects = new() { ["a"] = new(false) } };
        Check(mixer.Render(disabled, 1).Right.LowAmp == 0);
        mixer.Set(effect with { Id = "b", Low = 300, High = 300, Priority = 4 }, 1, side: Side.Right);
        output = mixer.Render(profile, 1);
        Check(output.Right.LowAmp + output.Right.HighAmp <= 720 && output.Right.HighAmp > 0);
        mixer.Clear();
        Check(mixer.Render(profile, 1) == default);
        var file = Path.GetTempFileName();
        try
        {
            Config.Export(file, "ets2", profile);
            Check(Config.Import(file, "ets2").Name == profile.Name);
            try { Config.Import(file, "other"); throw new Exception("Import accepted another game."); }
            catch (InvalidDataException) { }
        }
        finally { File.Delete(file); }
    }

    static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException("Haptic Engine self-test failed.");
    }
}