using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;

namespace OpenClipboard.Platform;

internal static class TitleResolver
{
    internal static Task<string?> Fetch(TitleRequest request, CancellationToken token) =>
        Resolve(request, Dns.GetHostAddressesAsync, Read, token);

    internal static async Task<string?> Resolve(TitleRequest request, Func<string, Task<IPAddress[]>> resolve,
        Func<TitleRequest, IPAddress, CancellationToken, Task<string?>> read, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(4000);
            var work = timeout.Token;
            work.ThrowIfCancellationRequested();
            // Use an absolute DNS name. Do not append the machine's search
            // suffix or resolve again after checking the entire answer set.
            var answers = await resolve(request.Host + ".").ConfigureAwait(false);
            work.ThrowIfCancellationRequested();
            if (TitleRequest.Select(answers) is not IPAddress address) return null;
            var title = await read(request, address, work).ConfigureAwait(false);
            return work.IsCancellationRequested ? null : title;
        }
        catch (Exception error) when (error is IOException or SocketException or AuthenticationException or
            OperationCanceledException or ObjectDisposedException or InvalidOperationException or ArgumentException)
        { return null; }
    }

    private static async Task<string?> Read(TitleRequest request, IPAddress address, CancellationToken token)
    {
        using var client = new TcpClient(address.AddressFamily);
        // .NET Framework doesn't offer cancellable ConnectAsync / TLS
        // handshakes. Closing this one socket also interrupts a blocked read.
        using var cancel = token.Register(client.Close);
        await client.ConnectAsync(address, 443).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var tls = new SslStream(client.GetStream(), false);
        // Keep platform certificate and hostname validation. Authenticate the
        // original host (SNI), even though the socket took a literal address.
        await tls.AuthenticateAsClientAsync(request.Host, null, SslProtocols.None, true).ConfigureAwait(false);
        return await Exchange(request, tls, token).ConfigureAwait(false);
    }

    internal static async Task<string?> Exchange(TitleRequest request, SslStream tls, CancellationToken token)
    {
        if (!tls.IsAuthenticated || !tls.IsEncrypted || (int)tls.SslProtocol < (int)SslProtocols.Tls12) return null;
        token.ThrowIfCancellationRequested();
        byte[] message = request.Headers();
        await tls.WriteAsync(message, 0, message.Length, token).ConfigureAwait(false);
        return await TitleResponse.Read(tls, token).ConfigureAwait(false);
    }
}
