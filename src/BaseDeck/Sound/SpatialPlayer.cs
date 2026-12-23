using System.Runtime.InteropServices;

namespace BaseDeck.Sound;

/// <summary>Plays a WAV file from memory on the device Windows uses.</summary>
internal static class SpatialPlayer
{
    private const uint Async = 1, NoDefault = 2, Memory = 4;
    private static byte[]? _playing; // Windows reads it while it plays, so it has to stay

    /// <summary>Starts playing and returns at once; null stops. The array must be pinned.</summary>
    public static bool Play(byte[]? wav)
    {
        bool ok = PlaySound(wav == null ? IntPtr.Zero : Marshal.UnsafeAddrOfPinnedArrayElement(wav, 0), IntPtr.Zero, wav == null ? 0 : Async | NoDefault | Memory);
        if (ok) _playing = wav; // else Windows may still be reading the old one
        return ok;
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
