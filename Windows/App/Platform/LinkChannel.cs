using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

// Single-instance activation. The only payload is a positive 64-bit row ID,
// never a command line, clipboard contents or a path. The newest request wins
// while the first process is still opening the database.
internal sealed class LinkChannel : IDisposable
{
    private const string Root = @"Local\OpenClipboard.Windows.Link.1";
    private readonly bool demo;
    private readonly EventWaitHandle signal;
    private readonly MemoryMappedFile slot;
    private readonly object gate = new();
    private RegisteredWaitHandle? listener;
    private bool closed;

    private static string Name(string scope, bool demo) => scope + (demo ? ".Sample" : ".Local");

    internal LinkChannel(bool demo, string scope = Root)
    {
        this.demo = demo;
        string name = Name(scope, demo);
        slot = MemoryMappedFile.CreateNew(name + ".Id", sizeof(long));
        try { signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Open"); }
        catch { slot.Dispose(); throw; }
    }

    internal void Listen(Action<ClipLink> receive)
    {
        listener = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            lock (gate)
            {
                if (closed) return;
                using var view = slot.CreateViewAccessor(0, sizeof(long), MemoryMappedFileAccess.Read);
                long id = view.ReadInt64(0);
                if (id > 0) receive(new ClipLink(id, demo));
            }
        }, null, Timeout.Infinite, false);
    }

    internal static bool Send(ClipLink link, string scope = Root)
    {
        string name = Name(scope, link.Demo);
        try
        {
            using var signal = EventWaitHandle.OpenExisting(name + ".Open");
            using var shared = MemoryMappedFile.OpenExisting(name + ".Id", MemoryMappedFileRights.Write);
            using var view = shared.CreateViewAccessor(0, sizeof(long), MemoryMappedFileAccess.Write);
            view.Write(0, link.Id);
            return signal.Set();
        }
        catch (Exception error) when (error is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        { return false; }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            listener?.Unregister(null);
            signal.Dispose();
            slot.Dispose();
        }
    }
}
