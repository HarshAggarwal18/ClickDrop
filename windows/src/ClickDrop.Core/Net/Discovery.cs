using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClickDrop.Core.Net;

/// <summary>
/// Finds paired devices whose address changed. A query is a small UDP broadcast naming the device we look for;
/// only paired devices answer. Answers are just hints: the real check is the TLS key pin on connect.
/// Packets: "CDQ1 &lt;fromShortId&gt; &lt;targetShortId|*&gt;" and "CDA1 &lt;fromShortId&gt; &lt;tcpPort&gt;".
/// </summary>
public sealed class Discovery : IDisposable
{
    private readonly int _udpPort;
    private readonly string _myShortId;
    private readonly int _tcpPort;
    private readonly Func<string, bool> _isPairedShortId;
    private readonly List<Action<string, IPEndPoint>> _listeners = new();
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;

    public Discovery(int udpPort, string myShortId, int tcpPort, Func<string, bool> isPairedShortId)
    {
        _udpPort = udpPort;
        _myShortId = myShortId;
        _tcpPort = tcpPort;
        _isPairedShortId = isPairedShortId;
    }

    public bool IsListening => _udp is not null;

    public void Start()
    {
        if (_udp is not null) return;
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _udpPort));
            _udp = udp;
        }
        catch (SocketException)
        {
            _udp = null;
            return; // Port taken: discovery off, direct addresses still work.
        }
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoop(_udp, _cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _udp?.Dispose();
        _udp = null;
    }

    /// <summary>Broadcasts a query and collects answers from the given device for <paramref name="wait"/>.</summary>
    public async Task<IReadOnlyList<IPEndPoint>> FindAsync(string targetShortId, TimeSpan wait, CancellationToken ct)
    {
        var found = new List<IPEndPoint>();
        var gate = new object();
        void OnAnswer(string from, IPEndPoint ep)
        {
            if (from != targetShortId) return;
            lock (gate) if (!found.Contains(ep)) found.Add(ep);
        }

        lock (_listeners) _listeners.Add(OnAnswer);
        try
        {
            byte[] query = Encoding.ASCII.GetBytes($"CDQ1 {_myShortId} {targetShortId}");
            using var sender = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            // If our listener isn't running, answers come back to this socket instead.
            Task senderLoop = Task.Run(async () =>
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        UdpReceiveResult r = await sender.ReceiveAsync(ct).ConfigureAwait(false);
                        HandleAnswer(r);
                    }
                }
                catch (Exception) { }
            }, CancellationToken.None);

            for (int round = 0; round < 2; round++)
            {
                foreach (IPAddress broadcast in LocalNetwork.BroadcastAddresses())
                {
                    try { await sender.SendAsync(query, new IPEndPoint(broadcast, _udpPort), ct).ConfigureAwait(false); }
                    catch (SocketException) { }
                }
                await Task.Delay(wait / 2, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_listeners) _listeners.Remove(OnAnswer);
        }
        lock (gate) return found.ToArray();
    }

    private async Task ReceiveLoop(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }

            if (r.Buffer.Length > 128 || !LocalNetwork.IsLocal(r.RemoteEndPoint.Address)) continue;
            string text = Encoding.ASCII.GetString(r.Buffer);
            string[] parts = text.Split(' ');
            if (parts.Length == 3 && parts[0] == "CDQ1")
            {
                bool forMe = parts[2] == _myShortId || parts[2] == "*";
                if (!forMe || !_isPairedShortId(parts[1])) continue;
                byte[] answer = Encoding.ASCII.GetBytes($"CDA1 {_myShortId} {_tcpPort}");
                try { await udp.SendAsync(answer, r.RemoteEndPoint, ct).ConfigureAwait(false); }
                catch (Exception) { }
            }
            else
            {
                HandleAnswer(r);
            }
        }
    }

    private void HandleAnswer(UdpReceiveResult r)
    {
        if (r.Buffer.Length > 128 || !LocalNetwork.IsLocal(r.RemoteEndPoint.Address)) return;
        string[] parts = Encoding.ASCII.GetString(r.Buffer).Split(' ');
        if (parts.Length != 3 || parts[0] != "CDA1" || !int.TryParse(parts[2], out int port) || port is < 1 or > 65535) return;
        var ep = new IPEndPoint(r.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? r.RemoteEndPoint.Address.MapToIPv4() : r.RemoteEndPoint.Address, port);
        Action<string, IPEndPoint>[] copy;
        lock (_listeners) copy = _listeners.ToArray();
        foreach (var l in copy) l(parts[1], ep);
    }

    public void Dispose() => Stop();
}
