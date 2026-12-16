using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void CheckCommands()
    {
        foreach (var (flag, expected) in new[]
        {
            ("--capture-status", CaptureCommand.Status), ("--pause", CaptureCommand.Pause), ("--resume", CaptureCommand.Resume)
        })
        {
            Check(CaptureControl.TryParse([flag], out var action, out bool demo) && !demo && action == expected, flag);
            Check(CaptureControl.TryParse([flag, "--demo"], out action, out demo) && demo && action == expected, flag + " demo");
            Check(CaptureControl.TryParse(["--demo", flag], out action, out demo) && demo && action == expected, "demo " + flag);
        }
        foreach (var args in new string[][] { [], ["--background"], ["--demo"], ["--open-link", "openclipboard://clip/1"] })
            Check(!CaptureControl.TryParse(args, out _, out _), "normal launches untouched");
        foreach (var args in new string[][] { ["--pause", "--resume"], ["--open-link", "--pause"],
            ["--background", "--resume"], ["--resume", "--demo", "extra"], ["--pause", "--pause"],
            ["--Pause"], ["--resume=1"], ["--capture-status:" ] })
            Check(CaptureControl.TryParse(args, out var action, out _) && action == 0,
                "invalid or mixed commands cannot launch or change settings");

        var test = Guid.NewGuid();
        bool paused = false, fail = false;
        Task<CaptureReply> Handle(CaptureCommand command)
        {
            if (fail) throw new InvalidOperationException();
            if (command != CaptureCommand.Status) paused = command == CaptureCommand.Pause;
            return Task.FromResult(paused && command == CaptureCommand.Status ? CaptureReply.Paused : CaptureReply.Ok);
        }
        CaptureReply Request(CaptureCommand action, bool sample = false, int wait = 1200) =>
            CaptureControl.Send(action, sample, test, wait).GetAwaiter().GetResult();
        Check(Request(CaptureCommand.Pause, wait: 50) == CaptureReply.Unavailable, "do not launch an absent recorder");
        using (var endpoint = new CaptureControl(false, Handle, test))
        {
            Check(Request(CaptureCommand.Status) == CaptureReply.Ok, "capture listening on this Windows logon");
            Check(Request(0) == CaptureReply.Usage && !paused, "no empty requests");
            Check(Request(CaptureCommand.Pause, true, 50) == CaptureReply.Unavailable && !paused, "isolate demo");
            using var peer = Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location, "--control-peer " + test.ToString("N"))
            {
                UseShellExecute = false, CreateNoWindow = true
            });
            Check(peer != null && peer.WaitForExit(8000) && peer.ExitCode == 0 && paused, "another process can explicitly pause");
            Check(Request(CaptureCommand.Status) == CaptureReply.Paused &&
                Request(CaptureCommand.Pause) == CaptureReply.Ok && paused, "pause twice stays paused");
            Check(Request(CaptureCommand.Resume) == CaptureReply.Ok && Request(CaptureCommand.Resume) == CaptureReply.Ok &&
                Request(CaptureCommand.Status) == CaptureReply.Ok && !paused, "resume twice stays active");
            fail = true;
            Check(Request(CaptureCommand.Pause) == CaptureReply.Failed && !paused, "failed change returns failure");
            fail = false;
            var requests = Enumerable.Range(0, 12).Select(_ => CaptureControl.Send(CaptureCommand.Status, false, test, 3000)).ToArray();
            Check(Task.WaitAll(requests, 5000) && requests.All(r => r.Result == CaptureReply.Ok), "concurrent status requests have separate replies");
            NamedPipeClientStream Open()
            {
                var stream = new NamedPipeClientStream(".", endpoint.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Identification);
                stream.Connect(2000);
                return stream;
            }
            using (var incomplete = Open()) { }
            Check(Request(CaptureCommand.Status) == CaptureReply.Ok, "survive peer closing without a command");
            using (var incomplete = Open()) incomplete.WriteByte((byte)CaptureCommand.Status);
            Check(Request(CaptureCommand.Status) == CaptureReply.Ok, "survive peer closing before response");
            using (var unknown = Open())
            {
                unknown.WriteByte(200);
                Check(unknown.ReadByte() == (int)CaptureReply.Usage && !paused, "reject unknown command");
                unknown.WriteByte(0);
            }
            using (var stalled = Open())
                Check(Request(CaptureCommand.Status, wait: 3000) == CaptureReply.Ok, "incomplete peer times out");
            using (var stalled = Open())
            {
                stalled.WriteByte((byte)CaptureCommand.Status);
                Check(stalled.ReadByte() == (int)CaptureReply.Ok && Request(CaptureCommand.Status, wait: 3000) == CaptureReply.Ok,
                    "missing confirmation cannot block further requests");
            }
        }
        Check(Request(CaptureCommand.Status, wait: 50) == CaptureReply.Unavailable, "control stops with instance");
    }

    private static void CheckCommandUi(MainWindow panel, History history, SettingsPage page)
    {
        bool initial = history.Settings.Paused;
        void Request(CaptureCommand command, CaptureReply expected, bool paused)
        {
            var request = panel.CaptureRequest(command);
            WaitFor(() => request.IsCompleted, "command completes after preferences are saved");
            Check(request.Result == expected && history.Settings.Paused == paused && page.Record.IsChecked == !paused &&
                panel.RecordStatus.Text == (paused ? "已暂停" : "记录中") && panel.Page.Content == page &&
                page.PauseNote.IsVisible == paused &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(page.Record) == panel.RecordStatus.Text,
                "command updates persisted setting, status and open settings in place " + command);
        }
        Request(CaptureCommand.Pause, CaptureReply.Ok, true);
        Request(CaptureCommand.Status, CaptureReply.Paused, true);
        Request(CaptureCommand.Pause, CaptureReply.Ok, true);
        Request(CaptureCommand.Resume, CaptureReply.Ok, false);
        Request(CaptureCommand.Status, CaptureReply.Ok, false);
        if (initial) Request(CaptureCommand.Pause, CaptureReply.Ok, true);
    }
}
