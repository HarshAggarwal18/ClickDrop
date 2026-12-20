using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;

namespace ClickDrop.Core.Net;

/// <summary>A mutually authenticated TLS connection to another device.</summary>
public sealed class SecureChannel : IAsyncDisposable, IDisposable
{
    private const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private int _disposed;

    private SecureChannel(TcpClient tcp, SslStream ssl, string peerPin, IPEndPoint remote)
    {
        _tcp = tcp;
        _ssl = ssl;
        PeerPin = peerPin;
        Remote = remote;
        Frames = new FrameStream(ssl);
    }

    public FrameStream Frames { get; }

    /// <summary>Pin of the certificate the other device proved it holds the key for.</summary>
    public string PeerPin { get; }

    public IPEndPoint Remote { get; }

    public static async Task<SecureChannel> ConnectAsync(
        IPEndPoint endpoint, DeviceIdentity identity, string expectedPin, TimeSpan timeout, CancellationToken ct)
    {
        if (!LocalNetwork.IsLocal(endpoint.Address))
            throw new InvalidOperationException("ClickDrop only connects to devices on the local network.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var tcp = new TcpClient(endpoint.AddressFamily) { NoDelay = true };
        SslStream? ssl = null;
        try
        {
            await tcp.ConnectAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
            string? seenPin = null;
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = "clickdrop",
                EnabledSslProtocols = Protocols,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ClientCertificateContext = SslStreamCertificateContext.Create(identity.Certificate, null, offline: true),
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    seenPin = Pins.Of(cert);
                    return Pins.Equal(seenPin, expectedPin);
                },
            };
            await ssl.AuthenticateAsClientAsync(options, timeoutCts.Token).ConfigureAwait(false);
            return new SecureChannel(tcp, ssl, seenPin!, endpoint);
        }
        catch
        {
            ssl?.Dispose();
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Completes the TLS handshake for an incoming connection. Any certificate is accepted here;
    /// the caller decides afterwards whether <see cref="PeerPin"/> is trusted (or is pairing with a valid token).
    /// </summary>
    public static async Task<SecureChannel> AcceptAsync(
        TcpClient tcp, SslStreamCertificateContext serverContext, TimeSpan timeout, CancellationToken ct)
    {
        tcp.NoDelay = true;
        var remote = (IPEndPoint)tcp.Client.RemoteEndPoint!;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        try
        {
            string? seenPin = null;
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = serverContext,
                ClientCertificateRequired = true,
                EnabledSslProtocols = Protocols,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    seenPin = Pins.Of(cert);
                    return true;
                },
            };
            await ssl.AuthenticateAsServerAsync(options, timeoutCts.Token).ConfigureAwait(false);
            if (seenPin is null) throw new AuthenticationException("No client certificate");
            return new SecureChannel(tcp, ssl, seenPin, remote);
        }
        catch
        {
            ssl.Dispose();
            tcp.Dispose();
            throw;
        }
    }

    public static SslStreamCertificateContext CreateServerContext(DeviceIdentity identity) =>
        SslStreamCertificateContext.Create(identity.Certificate, null, offline: true);

    /// <summary>Closes the connection; any pending read or write fails immediately.</summary>
    public void Abort() => Dispose();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _ssl.Dispose(); } catch { /* already closed */ }
        try { _tcp.Dispose(); } catch { /* already closed */ }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
