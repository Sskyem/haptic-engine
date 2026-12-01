using System.Runtime.InteropServices;

namespace HapticEngine;

static class WireClock
{
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();

    public static long Milliseconds => (long)GetTickCount64();
}
