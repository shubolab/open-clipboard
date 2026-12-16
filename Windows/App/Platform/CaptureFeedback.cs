using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal enum Playback { Played, Busy, Unavailable }

// Short, locally synthesized sounds. Synchronous native playback runs on
// a worker so WinMM never holds a reference to a movable array after return.
internal sealed class CaptureFeedback(Func<byte[], bool>? output = null)
{
    private int playing;
    private CaptureTone cached;
    private byte[]? audio;

    internal static string Label(CaptureTone tone) => tone switch
    {
        CaptureTone.Wood => Words.Wood,
        CaptureTone.Bell => Words.Bell,
        CaptureTone.Glass => Words.Glass,
        CaptureTone.Pluck => Words.Pluck,
        CaptureTone.Bubble => Words.Bubble,
        CaptureTone.Soft => Words.Soft,
        CaptureTone.Pair => Words.Pair,
        _ => Words.Drop
    };

    internal Task<Playback> Play(CaptureTone tone)
    {
        // No unbounded queue or overlapping sounds during a burst of copies.
        if (Interlocked.CompareExchange(ref playing, 1, 0) != 0) return Task.FromResult(Playback.Busy);
        return Task.Run(() =>
        {
            try
            {
                if (audio == null || cached != tone)
                {
                    audio = Render(tone);
                    cached = tone;
                }
                const uint memory = 4, noDefault = 2, noStop = 16;
                bool ok = output?.Invoke(audio) ?? PlaySound(audio, IntPtr.Zero, memory | noDefault | noStop);
                return ok ? Playback.Played : Playback.Unavailable;
            }
            catch (Exception) { return Playback.Unavailable; }
            finally { Volatile.Write(ref playing, 0); }
        });
    }

    internal static byte[] Render(CaptureTone tone)
    {
        const int rate = 44100;
        int duration = tone switch
        {
            CaptureTone.Wood => 112, CaptureTone.Bell => 286, CaptureTone.Glass => 213,
            CaptureTone.Pluck => 194, CaptureTone.Bubble => 140, CaptureTone.Soft => 110,
            CaptureTone.Pair => 230, _ => 126
        };
        int count = duration * rate / 1000;
        using var stream = new MemoryStream(44 + count * 2);
        using var wave = new BinaryWriter(stream);
        wave.Write(0x46464952); // RIFF
        wave.Write(36 + count * 2);
        wave.Write(0x45564157); // WAVE
        wave.Write(0x20746D66); // fmt
        wave.Write(16);
        wave.Write((short)1);
        wave.Write((short)1);
        wave.Write(rate);
        wave.Write(rate * 2);
        wave.Write((short)2);
        wave.Write((short)16);
        wave.Write(0x61746164); // data
        wave.Write(count * 2);

        static double Note(double t, double frequency, double decay, double glide = 0)
        {
            if (t <= 0) return 0;
            double attack = Math.Min(1, t / .003);
            double cycles = t * frequency + glide * .022 * (1 - Math.Exp(-t / .022));
            return attack * Math.Exp(-t * decay) * Math.Sin(2 * Math.PI * cycles);
        }

        for (int i = 0; i < count; ++i)
        {
            double t = (double)i / rate;
            double sample = tone switch
            {
                CaptureTone.Wood => Note(t, 480, 49) + .48 * Note(t, 1190, 83),
                CaptureTone.Bell => .72 * Note(t, 988, 14) + .36 * Note(t, 1480, 18) + .14 * Note(t, 2628, 32),
                CaptureTone.Glass => .64 * Note(t, 1318, 18) + .35 * Note(t, 1332, 23) + .24 * Note(t, 3140, 39),
                CaptureTone.Pluck => Note(t, 392, 20) + .47 * Note(t, 784, 27) + .23 * Note(t, 1176, 52),
                CaptureTone.Bubble => Note(t, 940, 29, -650) + .25 * Note(t, 1880, 56, -1300),
                CaptureTone.Soft => .87 * Note(t, 330, 44, 80) + .24 * Note(t, 495, 39),
                CaptureTone.Pair => .82 * Note(t, 587, 24) + .76 * Note(t - .074, 880, 25),
                _ => Note(t, 565, 32, 405) + .22 * Note(t, 1130, 71, 810)
            };
            double release = Math.Min(1, (count - 1 - i) / (rate * .012));
            wave.Write((short)Math.Round(3700 * sample * release));
        }
        return stream.ToArray();
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true)]
    private static extern bool PlaySound(byte[] wave, IntPtr module, uint flags);
}
