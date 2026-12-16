using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckSounds(string folder)
    {
        var tones = new HashSet<string>();
        foreach (CaptureTone tone in Enum.GetValues(typeof(CaptureTone)))
        {
            byte[] wave = CaptureFeedback.Render(tone);
            Check(Encoding.ASCII.GetString(wave, 0, 4) == "RIFF" && Encoding.ASCII.GetString(wave, 8, 8) == "WAVEfmt " &&
                Encoding.ASCII.GetString(wave, 36, 4) == "data" && BitConverter.ToInt32(wave, 4) == wave.Length - 8 &&
                BitConverter.ToInt32(wave, 40) == wave.Length - 44 && BitConverter.ToUInt16(wave, 20) == 1 &&
                BitConverter.ToUInt16(wave, 22) == 1 && BitConverter.ToInt32(wave, 24) == 44100 &&
                BitConverter.ToUInt16(wave, 34) == 16, "PCM header " + tone);
            int samples = (wave.Length - 44) / 2;
            var levels = Enumerable.Range(0, samples).Select(i => Math.Abs((int)BitConverter.ToInt16(wave, 44 + i * 2))).ToArray();
            Check(samples >= 4410 && samples < 13230 && levels.Max() is > 1500 and < 5600 && levels.First() == 0 &&
                levels.Last() == 0 && levels.Skip(samples - 120).Max() < 64, "quiet short cue with fade " + tone);
            Check(tones.Add(Convert.ToBase64String(wave)), "different waveform " + tone);
        }
        var p = new Preferences { Tone = (CaptureTone)255 };
        p.Validate();
        Check(p.Tone == CaptureTone.Drop && !p.PlayCaptureSound, "silent by default, invalid tone recovers");
        using (var store = new History(folder)) store.Save(new Preferences { Tone = CaptureTone.Wood, PlayCaptureSound = true });
        using (var store = new History(folder))
            Check(store.Settings.Tone == CaptureTone.Wood && store.Settings.PlayCaptureSound, "tone selection and opt-in persist");
        using var release = new ManualResetEventSlim(false);
        var gate = new CaptureFeedback(wave => release.Wait(3000));
        var first = gate.Play(CaptureTone.Pair);
        Check(!first.IsCompleted && gate.Play(CaptureTone.Pair).Result == Playback.Busy, "no overlaps or waiting on UI");
        release.Set();
        Check(first.Result == Playback.Played && gate.Play(CaptureTone.Glass).Result == Playback.Played, "next tone plays once free");
        int attempts = 0;
        var device = new CaptureFeedback(_ => ++attempts == 1 ? throw new DllNotFoundException() : attempts == 3);
        Check(device.Play(CaptureTone.Drop).Result == Playback.Unavailable && device.Play(CaptureTone.Drop).Result == Playback.Unavailable &&
            device.Play(CaptureTone.Drop).Result == Playback.Played, "audio failures are local and recoverable");
    }

    private static void CheckLiveSounds(SerialWorker worker)
    {
        using var store = History.Demo([]);
        store.Save(new Preferences { Tone = CaptureTone.Bell, Watch = WatchMode.TenthSecond,
            Rules = [new(ExclusionField.Text, Comparison.Contains, "忽略", "仅限测试")] });
        int played = 0;
        var expected = CaptureFeedback.Render(CaptureTone.Bell);
        var panel = new MainWindow(store, worker)
        {
            Feedback = new CaptureFeedback(wave => { Interlocked.Add(ref played, wave.SequenceEqual(expected) ? 1 : 100); return true; })
        };
        var desktop = panel.AttachClipboard();
        void Set(bool enabled, bool paused = false)
        {
            var prefs = store.Settings.Clone();
            prefs.PlayCaptureSound = enabled;
            prefs.Paused = paused;
            var saved = panel.SavePreferences(prefs);
            WaitFor(() => saved.IsCompleted && saved.Result, "live feedback preferences");
        }
        void Drain()
        {
            desktop.CheckNow(true);
            Pump();
            worker.Run(() => true).Wait();
            Pump();
        }
        try
        {
            panel.Open();
            Clipboard.SetText("静音");
            Drain();
            Check(played == 0 && store.Items.Length == 1, "silent first capture");
            Set(true);
            Clipboard.SetText("成功");
            Drain();
            WaitFor(() => Volatile.Read(ref played) == 1, "successful capture plays selected tone");
            Clipboard.SetText("忽略");
            Drain();
            Check(played == 1 && store.Items.Length == 2 && store.Usage.Hits.Single().Count == 1, "filtered copy is silent");
            var paths = new System.Collections.Specialized.StringCollection { @"C:\相册\白鹭.jpg", @"C:\相册\黄鹂.jpg" };
            Clipboard.SetFileDropList(paths);
            Drain();
            WaitFor(() => Volatile.Read(ref played) == 2 && store.Items.Length == 4, "two captured files share one sound");
            Set(true, true);
            Clipboard.SetText("暂停中的内容");
            Drain();
            Set(true);
            Drain();
            Check(played == 2 && store.Items.Length == 4, "resume stays silent");
            Clipboard.SetText("手动收录");
            panel.SaveCurrent();
            Drain();
            WaitFor(() => Volatile.Read(ref played) == 3 && store.Items.Length == 5, "manual and automatic read sound once");
            var copy = panel.CopyLibrary([store.Items.Last()], false, null, default);
            WaitFor(() => copy.IsCompleted && !copy.IsFaulted, "copy from database");
            Drain();
            Set(false);
            Clipboard.SetText("再次关闭");
            Drain();
            Check(played == 3 && store.Items.Length == 6, "own writes and disabled setting stay silent");
        }
        finally { panel.Disconnect(); panel.Close(); Pump(); }
    }
}
