using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace HapticEngine;

record UpdateManifest(string Version, string Url, string Sha256, string Notes);
sealed class Updates
{
    const string Releases = "https://github.com/Sskyem/haptic-engine/releases/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(8) };
    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version!;
    readonly string folder;
    public Updates(string folder) => this.folder = folder;
    const string Key = "HapticEngine.UpdateKey";
    string LastCheck => Path.Combine(folder, "update-check.txt");
    public bool Due => !File.Exists(LastCheck) || DateTime.UtcNow - File.GetLastWriteTimeUtc(LastCheck) >= TimeSpan.FromDays(1);

    public async Task<UpdateManifest?> Check()
    {
        using var key = Assembly.GetExecutingAssembly().GetManifestResourceStream(Key);
        if (key is null) throw new IOException("Brak klucza aktualizacji w instalacji.");
        Directory.CreateDirectory(folder);
        File.WriteAllText(LastCheck, "");
        using var response = await Http.GetAsync(Releases + "latest/download/update.json");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsByteArrayAsync();
        var signature = await Http.GetByteArrayAsync(Releases + "latest/download/update.sig");
        using var rsa = RSA.Create();
        using var keyReader = new StreamReader(key);
        rsa.ImportFromPem(await keyReader.ReadToEndAsync());
        var release = Verify(body, signature, rsa);
        return Version.Parse(release.Version) > Current ? release : null;
    }

    internal static UpdateManifest Verify(byte[] body, byte[] signature, RSA rsa)
    {
        if (!rsa.VerifyData(body, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Podpis aktualizacji jest nieprawidłowy.");
        var release = JsonSerializer.Deserialize<UpdateManifest>(body);
        if (release is null || !Version.TryParse(release.Version, out var version) || version.Build < 0 ||
            release.Url != Releases + $"download/v{release.Version}/HapticEngineSetup.exe" ||
            release.Sha256?.Length != 64 || !release.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Nieprawidłowy manifest wydania.");
        return release;
    }

    internal static async Task<bool> Matches(string path, string digest)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> Download(UpdateManifest release)
    {
        var path = Path.Combine(folder, "HapticEngineSetup.exe");
        var partial = path + ".partial";
        try
        {
            using var response = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using (var stream = File.Create(partial))
                await response.Content.CopyToAsync(stream);
            if (!await Matches(partial, release.Sha256))
                    throw new InvalidDataException("Suma kontrolna instalatora jest błędna.");
            File.Move(partial, path, true);
            return path;
        }
        finally { File.Delete(partial); }
    }
}