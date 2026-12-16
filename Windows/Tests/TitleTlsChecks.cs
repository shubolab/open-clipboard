using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenClipboard.Core;
using OpenClipboard.Platform;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    // No public site, external DNS, installed certificate or persistent CA.
    // Trust only the one-time leaf on this test client, never on the system.
    private static async Task LocalTitleTls()
    {
        using var key = new RSACng(2048);
        var csr = new CertificateRequest("CN=gallery.example.org", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("gallery.example.org");
        csr.CertificateExtensions.Add(names.Build());
        using var leaf = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        string password = Guid.NewGuid().ToString("N");
        using var certificate = new X509Certificate2(leaf.Export(X509ContentType.Pfx, password), password);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(12000);
        var token = timeout.Token;
        try
        {
            var request = TitleRequest.Parse("https://gallery.example.org/album")!;
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using var close = token.Register(client.Close);
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var server = await listener.AcceptTcpClientAsync();
            using var stop = token.Register(server.Close);
            using var remote = new SslStream(server.GetStream(), false);
            using var local = new SslStream(client.GetStream(), false, (_, peer, _, errors) =>
                errors == SslPolicyErrors.RemoteCertificateChainErrors && peer != null &&
                peer.GetCertHashString() == leaf.GetCertHashString());
            var serve = Serve();
            await local.AuthenticateAsClientAsync(request.Host, null, SslProtocols.Tls12, false);
            string? title = await TitleResolver.Exchange(request, local, token);
            string sent = await serve;
            Check(title == "湖畔 & 远山" && sent == Encoding.ASCII.GetString(request.Headers()), "local TLS request and response");
            Console.WriteLine("PASS TLS 1.2 loopback /album title and exact request bytes");

            async Task<string> Serve()
            {
                await remote.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                var buf = new byte[1024];
                int n = 0;
                while (n < buf.Length)
                {
                    int read = await remote.ReadAsync(buf, n, buf.Length - n, token);
                    if (read == 0) throw new EndOfStreamException();
                    n += read;
                    if (Encoding.ASCII.GetString(buf, 0, n).EndsWith("\r\n\r\n", StringComparison.Ordinal)) break;
                }
                byte[] response = Encoding.UTF8.GetBytes("HTTP/1.0 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                    "Connection: close\r\n\r\n<html><head><title>湖畔 &amp; 远山</title></head><body>Test</body></html>");
                await remote.WriteAsync(response, 0, response.Length, token);
                return Encoding.ASCII.GetString(buf, 0, n);
            }
        }
        finally { listener.Stop(); }
    }
}
