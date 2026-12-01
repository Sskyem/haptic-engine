namespace HapticEngine;

static class BridgeLocation
{
    internal static (string Root, string Python)? Find(string start)
    {
        var installed = Path.Combine(start, "controller");
        var embedded = Path.Combine(installed, "python", "python.exe");
        if (File.Exists(embedded) && File.Exists(Path.Combine(installed, "src", "headless.py")))
            return (installed, embedded);
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var root = Path.Combine(directory.FullName, ".research", "Switch2Connect-Haptic");
            var python = Path.Combine(root, ".venv", "Scripts", "python.exe");
            if (File.Exists(python) && File.Exists(Path.Combine(root, "src", "headless.py")))
                return (root, python);
        }
        return null;
    }
}
