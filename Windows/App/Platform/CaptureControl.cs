using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace OpenClipboard.Platform;

internal enum CaptureCommand : byte { Status = 1, Pause, Resume }
internal enum CaptureReply : byte { Ok = 0, Paused = 1, Usage = 2, Unavailable = 3, Failed = 4 }

// A fixed one-byte command and one-byte acknowledgement, scoped to a
// Windows logon. No command lines, file names or clipboard data cross it.
internal sealed class CaptureControl : IDisposable
{
    private readonly NamedPipeServerStream pipe;
    private volatile bool closed;
    internal string PipeName { get; }

    internal static bool TryParse(string[] args, out CaptureCommand command, out bool demo)
    {
        static CaptureCommand Read(string arg) => arg switch
        {
            "--capture-status" => CaptureCommand.Status,
            "--pause" => CaptureCommand.Pause,
            "--resume" => CaptureCommand.Resume,
            _ => 0
        };
        command = 0;
        demo = false;
        if (!args.Any(arg => arg.StartsWith("--capture-status", StringComparison.OrdinalIgnoreCase) ||
            arg.StartsWith("--pause", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("--resume", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (args.Length == 1) command = Read(args[0]);
        else if (args.Length == 2 && args.Contains("--demo"))
        {
            demo = true;
            command = Read(args[0] == "--demo" ? args[1] : args[0]);
        }
        return true;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int size, out int returned);

    private static (SecurityIdentifier User, SecurityIdentifier Logon) Identity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        // WindowsIdentity.Groups omits SE_GROUP_LOGON_ID. TokenLogonSid
        // returns one pointer-aligned SID_AND_ATTRIBUTES in TOKEN_GROUPS.
        const int TokenLogonSid = 28;
        GetTokenInformation(identity.Token, TokenLogonSid, IntPtr.Zero, 0, out int size);
        if (identity.User == null || size < IntPtr.Size * 2 || size > 4096) throw new UnauthorizedAccessException();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(identity.Token, TokenLogonSid, buffer, size, out _) || Marshal.ReadInt32(buffer) != 1)
                throw new UnauthorizedAccessException();
            var logon = new SecurityIdentifier(Marshal.ReadIntPtr(buffer, IntPtr.Size));
            if (!logon.Value.StartsWith("S-1-5-5-", StringComparison.Ordinal)) throw new UnauthorizedAccessException();
            return (identity.User, logon);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string Name(SecurityIdentifier logon, bool demo, Guid? test) =>
        $"OpenClipboard.Capture.1.{logon.Value}." + (demo ? "Demo" : "History") +
        (test.HasValue ? ".Test." + test.Value.ToString("N") : "");

    internal CaptureControl(bool demo, Func<CaptureCommand, Task<CaptureReply>> handle, Guid? test = null)
    {
        var (user, logon) = Identity();
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(logon, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
        PipeName = Name(logon, demo, test);
        pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 128, 128, security);
        _ = Listen(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafePipeHandle handle, IntPtr overlapped);

    private static async Task<int> Read(PipeStream stream, int milliseconds)
    {
        byte[] single = new byte[1];
        // Framework 4.8 may ignore cancellation once a pipe read is pending.
        // There is exactly one I/O here. Drain it before reusing the handle.
        var pending = stream.ReadAsync(single, 0, 1);
        if (pending.IsCompleted) return await pending.ConfigureAwait(false) == 1 ? single[0] : -1;
        using var deadline = new CancellationTokenSource(milliseconds);
        using var registration = deadline.Token.Register(() =>
        {
            try { CancelIoEx(stream.SafePipeHandle, IntPtr.Zero); }
            catch (InvalidOperationException) { /* disposing */ }
        });
        try { return await pending.ConfigureAwait(false) == 1 ? single[0] : -1; }
        catch (Exception error) when (deadline.IsCancellationRequested && error is IOException or OperationCanceledException)
        { return -1; }
    }

    private async Task Listen(Func<CaptureCommand, Task<CaptureReply>> handle)
    {
        while (!closed)
        {
            bool accepted = false;
            try
            {
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                accepted = true;
                int value = await Read(pipe, 1000).ConfigureAwait(false);
                if (closed) return;
                if (value < 0) continue;
                CaptureReply result = CaptureReply.Usage;
                if (value is >= 1 and <= 3)
                {
                    try { result = await handle((CaptureCommand)value).ConfigureAwait(false); }
                    catch (Exception) { result = CaptureReply.Failed; }
                }
                await pipe.WriteAsync([(byte)result], 0, 1).ConfigureAwait(false);
                // Disconnect discards unread bytes. Wait for the requesting
                // process to confirm receipt, never for an unbounded flush.
                await Read(pipe, 800).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                if (closed || !accepted) return;
            }
            finally
            {
                if (!closed && accepted)
                {
                    try { pipe.Disconnect(); }
                    catch (Exception error) when (error is IOException or InvalidOperationException) { }
                }
            }
        }
    }

    internal static async Task<CaptureReply> Send(CaptureCommand command, bool demo, Guid? test = null, int wait = 800)
    {
        if (command is not (CaptureCommand.Status or CaptureCommand.Pause or CaptureCommand.Resume)) return CaptureReply.Usage;
        try
        {
            var (user, logon) = Identity();
            using var peer = new NamedPipeClientStream(".", Name(logon, demo, test), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await peer.ConnectAsync(wait).ConfigureAwait(false);
            if (!user.Equals(peer.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return CaptureReply.Unavailable;
            await peer.WriteAsync([(byte)command], 0, 1).ConfigureAwait(false);
            int response = await Read(peer, 6000).ConfigureAwait(false);
            if (response is < 0 or > 4) return CaptureReply.Failed;
            await peer.WriteAsync([0], 0, 1).ConfigureAwait(false);
            return (CaptureReply)response;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException or
            OperationCanceledException or UnauthorizedAccessException or System.Security.SecurityException)
        { return CaptureReply.Unavailable; }
    }

    public void Dispose()
    {
        closed = true;
        pipe.Dispose();
    }
}
