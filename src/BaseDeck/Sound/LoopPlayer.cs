using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BaseDeck.Sound;

/// <summary>Plays one piece of music over and over, on Windows' default output.</summary>
internal interface ILoopPlayer : IDisposable
{
    void Start(float[] stereo);
    /// <summary>0 to 1; gets there within 30 ms, without a click.</summary>
    float Level { get; set; }
    /// <summary>The device went away or refuses (any thread).</summary>
    event Action<string>? Failed;
}

/// <summary>For the demo and the tests: no sound.</summary>
internal sealed class SilentPlayer : ILoopPlayer
{
    public float[]? Playing;
    public List<float> Levels { get; } = new();
    public float Level { get => Levels.Count == 0 ? 0 : Levels[^1]; set => Levels.Add(value); }
    public event Action<string>? Failed;
    public void Fail(string why) => Failed?.Invoke(why);
    public void Start(float[] stereo) => Playing = stereo;
    public void Dispose() => Playing = null;
}

/// <summary>Through waveOut, which Windows mixes with everything else and fits to the device's format.</summary>
internal sealed unsafe class WaveLoopPlayer : ILoopPlayer
{
    private const int Buffers = 4, Frames = Loudness.Rate / 50; // 20 ms each
    private Thread? _thread;
    private volatile bool _stop;
    private volatile float _level;

    public float Level { get => _level; set => _level = Math.Clamp(value, 0, 1); }
    public event Action<string>? Failed;

    public void Start(float[] stereo)
    {
        _thread = new Thread(() => Run(stereo)) { IsBackground = true, Name = "Comparison sound", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run(float[] music)
    {
        using var ready = new AutoResetEvent(false);
        var format = new WaveFormat { Tag = 3, Channels = 2, Rate = Loudness.Rate, BytesPerSecond = Loudness.Rate * 8, Align = 8, Bits = 32 };
        int size = sizeof(Header);
        IntPtr device = 0;
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)(Buffers * (size + Frames * 8)));
        try
        {
            Check(waveOutOpen(out device, uint.MaxValue, format, ready.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000));
            for (int b = 0; b < Buffers; b++)
            {
                var h = (Header*)(memory + b * size);
                h->Data = memory + Buffers * size + b * Frames * 8;
                h->Length = Frames * 8;
                Check(waveOutPrepareHeader(device, h, size));
                h->Flags |= 1; // done: ready to be filled
            }
            int at = 0;
            float level = 0;
            const float slope = 1 / (0.03f * Loudness.Rate);
            int left = 25; // rounds to fade out in, once told to stop: a device that hangs mustn't hold up the window
            while (!_stop || level > 0 && left-- > 0)
            {
                for (int b = 0; b < Buffers; b++)
                {
                    var h = (Header*)(memory + b * size);
                    if ((Volatile.Read(ref h->Flags) & 1) == 0) continue;
                    var to = (float*)h->Data;
                    for (int i = 0; i < Frames; i++)
                    {
                        level += Math.Clamp(_level - level, -slope, slope);
                        *to++ = music[at] * level;
                        *to++ = music[at + 1] * level;
                        if ((at += 2) + 1 >= music.Length) at = 0;
                    }
                    Check(waveOutWrite(device, h, size));
                }
                ready.WaitOne(_stop ? 40 : 200);
            }
            Thread.Sleep(Buffers * 20); // what is still waiting to be played is the end of the fade
        }
        catch (Win32Exception e) { if (!_stop) Failed?.Invoke(e.Message); }
        finally
        {
            if (device != 0)
            {
                waveOutReset(device);
                for (int b = 0; b < Buffers; b++) waveOutUnprepareHeader(device, (Header*)(memory + b * size), size);
                waveOutClose(device);
            }
            NativeMemory.Free(memory);
        }
    }

    private static void Check(int result)
    {
        if (result != 0) throw new Win32Exception(result, result == 6 ? "The audio output disconnected." : "Windows couldn't play audio on this device.");
    }

    public void Dispose()
    {
        _level = 0;
        _stop = true;
        _thread?.Join(2000);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private sealed class WaveFormat { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public byte* Data; public uint Length, Recorded; public nuint User; public uint Flags, Loops; public IntPtr Next; public nuint Reserved; }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr device, uint id, WaveFormat format, IntPtr callback, IntPtr data, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr device, Header* header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr device, Header* header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr device, Header* header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr device);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr device);
}
