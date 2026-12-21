using System;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using ClickDrop.Core.Net;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;

namespace ClickDrop.Core.Node;

/// <summary>
/// One ClickDrop device: listens for paired devices, pairs with new ones, sends and receives files.
/// Everything that needs a person goes through <see cref="INodeHost"/>.
/// </summary>
public sealed partial class ClickDropNode : IAsyncDisposable
{
    private readonly NodeOptions _options;
    private readonly DeviceIdentity _identity;
    private readonly TrustStore _trust;
    private readonly IReceiveStorage _storage;
    private readonly INodeHost _host;
    private readonly SslStreamCertificateContext _serverContext;
    private readonly ConcurrentDictionary<string, TransferJob> _jobs = new();
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _offerTimes = new();
    private readonly SemaphoreSlim _connectionSlots = new(16, 16);
    private readonly object _inviteLock = new();
    private TcpListener? _listener;
    private Discovery? _discovery;
    private CancellationTokenSource? _runCts;
    private PairingInvite? _invite;
    private DateTimeOffset _inviteExpires;
    private bool _inviteUsed;

    public ClickDropNode(NodeOptions options, DeviceIdentity identity, TrustStore trust, IReceiveStorage storage, INodeHost host)
    {
        _options = options;
        _identity = identity;
        _trust = trust;
        _storage = storage;
        _host = host;
        _serverContext = SecureChannel.CreateServerContext(identity);
    }

    public DeviceIdentity Identity => _identity;

    public TrustStore Trust => _trust;

    public NodeOptions Options => _options;

    /// <summary>Speed cap shared by every transfer in both directions (gaming mode). 0 = none.</summary>
    public Throttle Throttle { get; } = new();

    /// <summary>The TCP port actually in use (differs from the option when it was 0).</summary>
    public int Port { get; private set; }

    public bool IsRunning => _listener is not null;

    public bool IsPaused { get; private set; }

    /// <summary>Raised from worker threads whenever a transfer changes.</summary>
    public event Action<TransferSnapshot>? TransferChanged;

    /// <summary>Raised when a new device is paired (either direction).</summary>
    public event Action<TrustedDevice>? Paired;

    /// <summary>Raised when an incoming pairing attempt ends without pairing (wrong code, refused, timed out).</summary>
    public event Action<string>? PairingFailed;

    public IReadOnlyList<TransferSnapshot> Transfers() =>
        _jobs.Values.Select(j => j.Snapshot()).OrderByDescending(s => s.Started).ToList();

    // ───────────────────────── lifecycle ─────────────────────────

    public Task StartAsync()
    {
        if (_listener is not null) return Task.CompletedTask;
        _runCts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Any, _options.Port);
        listener.Start(64);
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (_options.EnableDiscovery)
        {
            _discovery = new Discovery(_options.Port == 0 ? ProtocolInfo.DefaultPort : _options.Port, _identity.ShortId, Port,
                shortId => _trust.FindByShortId(shortId) is not null);
            _discovery.Start();
        }
        IsPaused = false;
        _ = Task.Run(() => AcceptLoopAsync(listener, _runCts.Token));
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        _runCts?.Cancel();
        _listener?.Stop();
        _listener = null;
        _discovery?.Dispose();
        _discovery = null;
        return Task.CompletedTask;
    }

    /// <summary>Emergency stop: closes every connection, stops listening and refuses new transfers until resumed.</summary>
    public async Task PauseAsync()
    {
        IsPaused = true;
        CancelInvite();
        await StopAsync().ConfigureAwait(false);
        foreach (TransferJob job in _jobs.Values) job.Cancel();
    }

    public async Task ResumeAsync()
    {
        IsPaused = false;
        await StartAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        foreach (TransferJob job in _jobs.Values) job.Cancel();
    }

    // ───────────────────────── pairing (this device shows the code) ─────────────────────────

    /// <summary>Creates a one-time invite for the QR code. Any earlier invite stops working.</summary>
    public PairingInvite CreateInvite(TimeSpan validFor, IReadOnlyList<string>? hosts = null)
    {
        hosts ??= LocalNetwork.LocalIPv4Addresses().Select(a => a.ToString()).ToList();
        var invite = new PairingInvite(hosts, Port, _identity.Pin, PairingCode.NewToken(), _options.DeviceName);
        lock (_inviteLock)
        {
            _invite = invite;
            _inviteExpires = DateTimeOffset.UtcNow + validFor;
            _inviteUsed = false;
        }
        return invite;
    }

    public void CancelInvite()
    {
        lock (_inviteLock) _invite = null;
    }

    private bool TryConsumeInvite(string? token)
    {
        lock (_inviteLock)
        {
            if (_invite is null || _inviteUsed || DateTimeOffset.UtcNow > _inviteExpires) return false;
            if (!PairingCode.TokenEquals(_invite.Token, token)) return false;
            _inviteUsed = true;
            return true;
        }
    }

    // ───────────────────────── pairing (this device scanned the code) ─────────────────────────

    /// <summary>
    /// Pairs with the device that showed <paramref name="invite"/>. <paramref name="confirm"/> gets the six digits
    /// and the other device's name, and returns null if the user says they don't match.
    /// </summary>
    public async Task<TrustedDevice> PairAsync(PairingInvite invite,
        Func<string, string, CancellationToken, Task<PairingDecision?>> confirm, CancellationToken ct)
    {
        var endpoints = invite.Hosts
            .Select(h => LocalNetwork.TryParseLocal(h, out IPAddress a) ? new IPEndPoint(a, invite.Port) : null)
            .Where(e => e is not null).Cast<IPEndPoint>().ToList();
        if (endpoints.Count == 0) throw new ClickDropException("unreachable", "The code has no local address.");

        SecureChannel channel = await ConnectFirstAsync(endpoints, invite.Pin, ct).ConfigureAwait(false)
            ?? throw new ClickDropException("unreachable", Messages.Describe("unreachable"));
        await using (channel)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(3));
            using CancellationTokenRegistration reg = cts.Token.Register(channel.Abort);
            FrameStream f = channel.Frames;
            await f.WriteMessageAsync(Hello(ProtocolInfo.PurposePair, invite.Token), cts.Token).ConfigureAwait(false);
            Message reply;
            try
            {
                reply = await f.ExpectAsync(MessageType.Hello, cts.Token).ConfigureAwait(false);
            }
            catch (RemoteErrorException e)
            {
                throw new ClickDropException(e.Code, Messages.Describe(e.Code));
            }
            string peerName = CleanName(reply.Name, invite.Name);
            string code = PairingCode.Compute(channel.PeerPin, _identity.Pin, invite.Token);
            PairingDecision? decision = await confirm(code, peerName, cts.Token).ConfigureAwait(false);
            if (decision is null)
            {
                await f.WriteMessageAsync(Message.Of(MessageType.PairNo), cts.Token).ConfigureAwait(false);
                throw new ClickDropException(Reasons.Declined, "Pairing canceled.");
            }
            Message final;
            try
            {
                await f.WriteMessageAsync(Message.Of(MessageType.PairConfirm), cts.Token).ConfigureAwait(false);
                final = await f.ReadMessageAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ProtocolException or RemoteErrorException)
            {
                // The other side refused and hung up; on Windows that can arrive as an aborted connection.
                throw new ClickDropException(Reasons.Declined, "The other device didn't confirm the code.");
            }
            if (final.T != MessageType.PairOk)
                throw new ClickDropException(Reasons.Declined, "The other device didn't confirm the code.");

            var device = new TrustedDevice
            {
                Pin = channel.PeerPin,
                Name = peerName,
                Kind = CleanKind(reply.Kind),
                Port = reply.Port is > 0 and <= 65535 ? reply.Port.Value : invite.Port,
                Addresses = new List<string> { channel.Remote.Address.ToString() },
                AutoReceive = decision.AutoReceive,
                PairedAt = DateTimeOffset.UtcNow,
                LastSeen = DateTimeOffset.UtcNow,
            };
            _trust.Upsert(device);
            Paired?.Invoke(device);
            return device;
        }
    }

    // ───────────────────────── sending ─────────────────────────

    /// <summary>Starts sending in the background and returns the transfer id at once.</summary>
    public string StartSend(string peerPin, IReadOnlyList<OutgoingFile> files) => StartSend(peerPin, files, null);

    /// <param name="requestId">For a file the other device asked for while browsing: its request id, which the offer carries.</param>
    private string StartSend(string peerPin, IReadOnlyList<OutgoingFile> files, string? requestId)
    {
        TrustedDevice peer = _trust.Find(peerPin) ?? throw new ClickDropException("not-paired", Messages.Describe("not-paired"));
        if (requestId is not null && _jobs.ContainsKey(requestId)) throw new ClickDropException(Reasons.Protocol, Messages.Describe(Reasons.Protocol));
        var job = new TransferJob(requestId ?? Guid.NewGuid().ToString("N"), TransferDirection.Outgoing, peer.Pin, peer.Name,
            files.Select(f => (f.Name, f.Size)).ToList(), files);
        _jobs[job.Id] = job;
        Publish(job);
        _ = Task.Run(() => RunSendAsync(job, peer, files));
        return job.Id;
    }

    /// <summary>Sends and waits for the result.</summary>
    public async Task<TransferSnapshot> SendAsync(string peerPin, IReadOnlyList<OutgoingFile> files, CancellationToken ct = default)
    {
        string id = StartSend(peerPin, files);
        using CancellationTokenRegistration reg = ct.Register(() => Cancel(id));
        while (true)
        {
            TransferSnapshot s = _jobs[id].Snapshot();
            if (s.IsFinished) return s;
            await Task.Delay(20, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Sends the same files again (after a failure or cancel).</summary>
    public string? Retry(string transferId)
    {
        if (!_jobs.TryGetValue(transferId, out TransferJob? job) || job.Sources is null) return null;
        return StartSend(job.PeerPin, job.Sources);
    }

    public void Cancel(string transferId)
    {
        if (_jobs.TryGetValue(transferId, out TransferJob? job)) job.Cancel();
    }

    public void Forget(string transferId)
    {
        if (_jobs.TryGetValue(transferId, out TransferJob? job) && job.Snapshot().IsFinished) _jobs.TryRemove(transferId, out _);
    }

    /// <summary>Checks whether a paired device answers right now.</summary>
    public async Task<bool> PingAsync(string peerPin, CancellationToken ct)
    {
        TrustedDevice? peer = _trust.Find(peerPin);
        if (peer is null || IsPaused) return false;
        try
        {
            SecureChannel? channel = await ConnectToPeerAsync(peer, ct).ConfigureAwait(false);
            if (channel is null) return false;
            await using (channel)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using CancellationTokenRegistration reg = cts.Token.Register(channel.Abort);
                await channel.Frames.WriteMessageAsync(Hello(ProtocolInfo.PurposePing), cts.Token).ConfigureAwait(false);
                await channel.Frames.ExpectAsync(MessageType.Hello, cts.Token).ConfigureAwait(false);
                _trust.RecordAddress(peer.Pin, channel.Remote.Address.ToString(), channel.Remote.Port);
                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task RunSendAsync(TransferJob job, TrustedDevice peer, IReadOnlyList<OutgoingFile> files)
    {
        CancellationToken ct = job.Token;
        SecureChannel? channel = null;
        try
        {
            if (IsPaused) throw new ClickDropException("paused", Messages.Describe("paused"));
            channel = await ConnectToPeerAsync(peer, ct).ConfigureAwait(false)
                ?? throw new ClickDropException("unreachable", Messages.Describe("unreachable"));
            using CancellationTokenRegistration reg = ct.Register(channel.Abort);
            _trust.RecordAddress(peer.Pin, channel.Remote.Address.ToString(), channel.Remote.Port);
            FrameStream f = channel.Frames;

            await f.WriteMessageAsync(Hello(ProtocolInfo.PurposeSend), ct).ConfigureAwait(false);
            await WithTimeout(t => f.ExpectAsync(MessageType.Hello, t), TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);

            var offer = new Message
            {
                T = MessageType.Offer,
                Tid = job.Id,
                Files = files.Select(x => new OfferedFile { Name = x.Name, Size = x.Size, Mime = x.Mime, Dir = x.Folder }).ToList(),
            };
            await f.WriteMessageAsync(offer, ct).ConfigureAwait(false);
            job.SetState(TransferState.WaitingForApproval);
            Publish(job);

            Message answer = await WithTimeout(t => f.ExpectAsync(MessageType.Answer, t),
                _options.ApprovalTimeout + TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (answer.Declined == true)
            {
                string reason = answer.Reason ?? Reasons.Declined;
                job.SetFiles((_, s) => s with { State = FileState.Skipped, Reason = reason });
                job.SetState(TransferState.Declined, Messages.Describe(reason));
                Publish(job);
                return;
            }
            List<FileAnswer> answers = answer.Answers ?? new List<FileAnswer>();
            if (answers.Count != files.Count) throw new ProtocolException("Answer doesn't match the offer");

            job.SetState(TransferState.Transferring);
            Publish(job);
            byte[] buffer = new byte[FrameStream.HeaderSize + ProtocolInfo.SendChunk];
            var lastPublish = DateTimeOffset.MinValue;

            for (int i = 0; i < files.Count; i++)
            {
                if (!answers[i].Ok)
                {
                    string reason = answers[i].Reason ?? Reasons.Declined;
                    job.SetFile(i, s => s with { State = FileState.Skipped, Reason = Messages.Describe(reason) });
                    continue;
                }
                job.SetFile(i, s => s with { State = FileState.Transferring });
                Publish(job);
                await f.WriteMessageAsync(new Message { T = MessageType.File, I = i }, ct).ConfigureAwait(false);

                long sent = 0;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var source = files[i].Open())
                {
                    while (true)
                    {
                        int read = await source.ReadAsync(buffer.AsMemory(FrameStream.HeaderSize, ProtocolInfo.SendChunk), ct).ConfigureAwait(false);
                        if (read == 0) break;
                        hash.AppendData(buffer, FrameStream.HeaderSize, read);
                        await f.WriteDataFrameAsync(buffer, read, ct).ConfigureAwait(false);
                        await Throttle.WaitAsync(read, ct).ConfigureAwait(false);
                        sent += read;
                        job.AddBytes(i, read);
                        if (DateTimeOffset.UtcNow - lastPublish > TimeSpan.FromMilliseconds(150))
                        {
                            lastPublish = DateTimeOffset.UtcNow;
                            Publish(job);
                        }
                    }
                }
                await f.WriteEndOfFileAsync(ct).ConfigureAwait(false);
                string sha = Convert.ToHexStringLower(hash.GetHashAndReset());
                await f.WriteMessageAsync(new Message { T = MessageType.FileEnd, I = i, Size = sent, Sha256 = sha }, ct).ConfigureAwait(false);

                Message result = await WithTimeout(t => f.ExpectAsync(MessageType.FileResult, t), _options.IdleTimeout, ct).ConfigureAwait(false);
                if (result.I != i) throw new ProtocolException("Result for the wrong file");
                if (result.Ok == true)
                {
                    job.SetFile(i, s => s with
                    {
                        State = FileState.Done, Sha256 = sha, Held = result.Held == true,
                        SavedPath = result.Saved, Size = sent,
                    });
                }
                else
                {
                    string reason = result.Reason ?? Reasons.WriteFailed;
                    job.SetFile(i, s => s with { State = FileState.Failed, Reason = Messages.Describe(reason), Sha256 = sha });
                }
                Publish(job);
            }

            await f.WriteMessageAsync(Message.Of(MessageType.Done), ct).ConfigureAwait(false);
            try
            {
                await WithTimeout(t => f.ExpectAsync(MessageType.Bye, t), TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Every file already has its own result; a missing goodbye changes nothing.
            }
            FinishFromFiles(job);
        }
        catch (Exception e)
        {
            Fail(job, e);
        }
        finally
        {
            channel?.Dispose();
            Publish(job);
        }
    }

    // ───────────────────────── receiving ─────────────────────────

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (ct.IsCancellationRequested) return;
                await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            var remote = client.Client.RemoteEndPoint as IPEndPoint;
            if (remote is null || !LocalNetwork.IsLocal(remote.Address) || IsPaused)
            {
                client.Dispose();
                continue;
            }
            if (!_connectionSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleConnectionAsync(client, ct).ConfigureAwait(false); }
                catch (Exception e)
                {
                    // Connection-level failures end that connection only.
                    if (Debug) Console.Error.WriteLine($"[clickdrop] incoming connection failed: {e.GetBaseException()}");
                }
                finally { _connectionSlots.Release(); }
            }, CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken runToken)
    {
        await using SecureChannel channel = await SecureChannel.AcceptAsync(client, _serverContext, TimeSpan.FromSeconds(10), runToken)
            .ConfigureAwait(false);
        using CancellationTokenRegistration runReg = runToken.Register(channel.Abort);
        FrameStream f = channel.Frames;
        Message hello = await WithTimeout(t => f.ReadMessageAsync(t), TimeSpan.FromSeconds(10), runToken).ConfigureAwait(false);
        if (hello.T != MessageType.Hello)
        {
            await TrySend(f, Message.Fail(Reasons.Protocol)).ConfigureAwait(false);
            return;
        }
        if (hello.V != ProtocolInfo.Version)
        {
            await TrySend(f, Message.Fail(Reasons.Version)).ConfigureAwait(false);
            return;
        }

        if (hello.Purpose == ProtocolInfo.PurposePair)
        {
            await HandlePairingAsync(channel, hello, runToken).ConfigureAwait(false);
            return;
        }

        TrustedDevice? peer = _trust.Find(channel.PeerPin);
        if (peer is null)
        {
            await TrySend(f, Message.Fail(Reasons.UnknownDevice)).ConfigureAwait(false);
            return;
        }
        _trust.RecordAddress(peer.Pin, channel.Remote.Address.ToString(), hello.Port is > 0 and <= 65535 ? hello.Port.Value : 0);
        // A copied item is refused before the sender writes anything, so the refusal can't be lost
        // when the connection closes with unread data (Windows then resets it).
        if (hello.Purpose == ProtocolInfo.PurposeBrowse && BrowseSource?.IsOpenTo(peer.Pin) != true)
        {
            await TrySend(f, Message.Fail(Reasons.BrowseOff)).ConfigureAwait(false);
            return;
        }
        if (hello.Purpose == ProtocolInfo.PurposeClip && ClipRefusal(peer) is string refusal)
        {
            await TrySend(f, Message.Fail(refusal)).ConfigureAwait(false);
            return;
        }
        await f.WriteMessageAsync(Hello(null), runToken).ConfigureAwait(false);

        if (hello.Purpose == ProtocolInfo.PurposeSend)
            await ReceiveTransferAsync(channel, _trust.Find(peer.Pin) ?? peer, runToken).ConfigureAwait(false);
        else if (hello.Purpose == ProtocolInfo.PurposeClip)
            await ReceiveClipAsync(channel, _trust.Find(peer.Pin) ?? peer, runToken).ConfigureAwait(false);
        else if (hello.Purpose == ProtocolInfo.PurposeBrowse)
            await ServeBrowseAsync(channel, _trust.Find(peer.Pin) ?? peer, runToken).ConfigureAwait(false);
    }

    private async Task HandlePairingAsync(SecureChannel channel, Message hello, CancellationToken runToken)
    {
        FrameStream f = channel.Frames;
        if (!TryConsumeInvite(hello.Token))
        {
            await TrySend(f, Message.Fail(Reasons.BadToken)).ConfigureAwait(false);
            return;
        }
        string token = hello.Token!;
        await f.WriteMessageAsync(Hello(null), runToken).ConfigureAwait(false);

        string peerName = CleanName(hello.Name, "Device");
        string code = PairingCode.Compute(_identity.Pin, channel.PeerPin, token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        cts.CancelAfter(TimeSpan.FromMinutes(3));
        using CancellationTokenRegistration reg = cts.Token.Register(channel.Abort);

        Task<PairingDecision?> local = _host.ConfirmPairingAsync(new PairingRequest(peerName, CleanKind(hello.Kind), code, channel.PeerPin), cts.Token);
        Task<Message> remote = f.ReadMessageAsync(cts.Token);
        try
        {
            Task first = await Task.WhenAny(local, remote).ConfigureAwait(false);
            if (first == remote)
            {
                Message m = await remote.ConfigureAwait(false);
                if (m.T != MessageType.PairConfirm)
                {
                    cts.Cancel();
                    PairingFailed?.Invoke("The other device canceled pairing.");
                    return;
                }
            }
            PairingDecision? decision = await local.ConfigureAwait(false);
            if (decision is null)
            {
                await TrySend(f, Message.Of(MessageType.PairNo)).ConfigureAwait(false);
                PairingFailed?.Invoke("Pairing refused.");
                return;
            }
            Message confirm = await remote.ConfigureAwait(false);
            if (confirm.T != MessageType.PairConfirm)
            {
                PairingFailed?.Invoke("The other device canceled pairing.");
                return;
            }

            var device = new TrustedDevice
            {
                Pin = channel.PeerPin,
                Name = peerName,
                Kind = CleanKind(hello.Kind),
                Port = hello.Port is > 0 and <= 65535 ? hello.Port.Value : ProtocolInfo.DefaultPort,
                Addresses = new List<string> { channel.Remote.Address.ToString() },
                AutoReceive = decision.AutoReceive,
                PairedAt = DateTimeOffset.UtcNow,
                LastSeen = DateTimeOffset.UtcNow,
            };
            _trust.Upsert(device);
            await f.WriteMessageAsync(Message.Of(MessageType.PairOk), cts.Token).ConfigureAwait(false);
            CancelInvite();
            Paired?.Invoke(device);
        }
        catch (Exception)
        {
            cts.Cancel();
            PairingFailed?.Invoke("Pairing didn't finish. Try again with a new code.");
        }
    }

    private async Task ReceiveTransferAsync(SecureChannel channel, TrustedDevice peer, CancellationToken runToken)
    {
        FrameStream f = channel.Frames;
        Message offer = await WithTimeout(t => f.ReadMessageAsync(t), TimeSpan.FromSeconds(30), runToken).ConfigureAwait(false);
        if (offer.T != MessageType.Offer || offer.Files is null || offer.Files.Count == 0)
        {
            await TrySend(f, Message.Fail(Reasons.Protocol)).ConfigureAwait(false);
            return;
        }
        List<OfferedFile> offered = offer.Files;
        if (offered.Count > _options.MaxFilesPerTransfer)
        {
            await f.WriteMessageAsync(new Message { T = MessageType.Answer, Declined = true, Reason = Reasons.TooMany }, runToken).ConfigureAwait(false);
            return;
        }

        string tid = string.IsNullOrEmpty(offer.Tid) || offer.Tid.Length > 64 ? Guid.NewGuid().ToString("N") : offer.Tid;
        string[] safeNames = offered.Select(o => FileNames.Sanitize(o.Name)).ToArray();
        // Each sent folder lands under a name of its own: a second "Trip" becomes "Trip (1)", never merged.
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string?[] safeDirs = offered.Select(o =>
        {
            string? dir = FileNames.SafeFolder(o.Dir);
            if (dir is null) return null;
            int slash = dir.IndexOf('/');
            string top = slash < 0 ? dir : dir[..slash];
            if (!roots.TryGetValue(top, out string? unique)) roots[top] = unique = _storage.UniqueFolderName(top);
            return slash < 0 ? unique : unique + dir[slash..];
        }).ToArray();
        var job = new TransferJob("in-" + Guid.NewGuid().ToString("N"), TransferDirection.Incoming, peer.Pin, peer.Name,
            safeNames.Select((n, i) => (n, offered[i].Size < -1 ? -1 : offered[i].Size)).ToList());
        _jobs[job.Id] = job;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(runToken, job.Token);
        CancellationToken ct = linked.Token;
        using CancellationTokenRegistration reg = ct.Register(channel.Abort);

        try
        {
            var answers = new List<FileAnswer>();
            long knownTotal = 0;
            for (int i = 0; i < offered.Count; i++)
            {
                bool blocked = _options.IsBlocked?.Invoke(safeNames[i]) == true || offered[i].Size < -1;
                answers.Add(blocked ? new FileAnswer { Ok = false, Reason = Reasons.BlockedType } : new FileAnswer { Ok = true });
                if (!blocked && offered[i].Size > 0) knownTotal += offered[i].Size;
                if (blocked)
                {
                    int index = i;
                    job.SetFile(index, s => s with { State = FileState.Skipped, Reason = "Blocked: this type never arrives through ClickDrop." });
                }
            }

            string? declineReason = null;
            if (knownTotal > _options.MaxTransferBytes) declineReason = Reasons.TooLarge;
            else if (knownTotal + _options.KeepFreeBytes > _storage.AvailableBytes()) declineReason = Reasons.NoSpace;
            if (declineReason is not null)
            {
                job.SetState(TransferState.Declined, declineReason == Reasons.NoSpace
                    ? "Not enough free space for these files. Free up space or choose another save folder, then ask for them again."
                    : "Larger than the limit set on this device.");
                await f.WriteMessageAsync(new Message { T = MessageType.Answer, Declined = true, Reason = declineReason }, ct).ConfigureAwait(false);
                return;
            }

            // A file this device asked for while browsing arrives without asking again (the usual checks still apply).
            bool requested = offer.Tid is not null && _requested.TryRemove(peer.Pin + "/" + offer.Tid, out _);
            bool burst = !requested && IsBurst(peer.Pin);
            if (!requested && (!peer.AutoReceive || burst))
            {
                job.SetState(TransferState.WaitingForApproval);
                Publish(job);
                bool approved;
                using (var approval = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    approval.CancelAfter(_options.ApprovalTimeout);
                    try
                    {
                        approved = await _host.ApproveIncomingAsync(new IncomingRequest(peer, offered, knownTotal, burst), approval.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        approved = false;
                    }
                }
                if (!approved)
                {
                    job.SetState(TransferState.Declined, "Declined.");
                    await TrySend(f, new Message { T = MessageType.Answer, Declined = true, Reason = Reasons.Declined }).ConfigureAwait(false);
                    return;
                }
            }

            await f.WriteMessageAsync(new Message { T = MessageType.Answer, Answers = answers }, ct).ConfigureAwait(false);
            job.SetState(TransferState.Transferring);
            Publish(job);

            byte[] buffer = new byte[ProtocolInfo.MaxDataChunk];
            var done = new bool[offered.Count];
            while (true)
            {
                Message m = await WithTimeout(t => f.ReadMessageAsync(t), _options.IdleTimeout, ct).ConfigureAwait(false);
                if (m.T == MessageType.Done)
                {
                    await TrySend(f, Message.Of(MessageType.Bye)).ConfigureAwait(false);
                    break;
                }
                if (m.T != MessageType.File || m.I is not int i || i < 0 || i >= offered.Count || !answers[i].Ok || done[i])
                    throw new ProtocolException("Unexpected message during transfer");
                done[i] = true;
                Message result = await ReceiveFileAsync(f, job, tid, i, safeNames[i], safeDirs[i], offered[i].Size, buffer, ct).ConfigureAwait(false);
                await f.WriteMessageAsync(result, ct).ConfigureAwait(false);
                Publish(job);
            }

            for (int i = 0; i < offered.Count; i++)
            {
                int index = i;
                if (answers[i].Ok && !done[i]) job.SetFile(index, s => s with { State = FileState.Skipped, Reason = "Not sent." });
            }
            FinishFromFiles(job);
        }
        catch (Exception e)
        {
            Fail(job, e);
        }
        finally
        {
            Publish(job);
        }
    }

    private async Task<Message> ReceiveFileAsync(FrameStream f, TransferJob job, string tid, int i, string safeName, string? safeDir,
        long declaredSize, byte[] buffer, CancellationToken ct)
    {
        job.SetFile(i, s => s with { State = FileState.Transferring });
        using IIncomingFile target = _storage.Create(tid, i, safeName, declaredSize, safeDir);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] header = new byte[FileTypes.SniffLength];
        int headerLength = 0;
        long received = 0;
        long nextSpaceCheck = 256L * 1024 * 1024;
        var lastPublish = DateTimeOffset.MinValue;

        while (true)
        {
            var (type, length) = await WithTimeout(t => f.ReadHeaderAsync(t), _options.IdleTimeout, ct).ConfigureAwait(false);
            if (type == FrameType.EndOfFile) break;
            if (type != FrameType.Data) throw new ProtocolException("Expected file data");
            if (declaredSize >= 0 && received + length > declaredSize) throw new ProtocolException("More data than announced");
            if (received + length > _options.MaxTransferBytes) throw new ProtocolException("File too large");

            await WithTimeout(t => f.ReadPayloadAsync(buffer.AsMemory(0, length), t).AsTask(), _options.IdleTimeout, ct).ConfigureAwait(false);
            hash.AppendData(buffer, 0, length);
            if (headerLength < header.Length)
            {
                int take = Math.Min(header.Length - headerLength, length);
                Array.Copy(buffer, 0, header, headerLength, take);
                headerLength += take;
            }
            try
            {
                await target.Stream.WriteAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);
            }
            catch (System.IO.IOException)
            {
                target.Abort();
                job.SetFile(i, s => s with { State = FileState.Failed, Reason = "Couldn't write the file. Is the disk full?" });
                throw;
            }
            received += length;
            job.AddBytes(i, length);
            await Throttle.WaitAsync(length, ct).ConfigureAwait(false);
            if (received >= nextSpaceCheck)
            {
                nextSpaceCheck += 256L * 1024 * 1024;
                if (_storage.AvailableBytes() < _options.KeepFreeBytes / 2) throw new ClickDropException(Reasons.NoSpace, "This device ran out of space.");
            }
            if (DateTimeOffset.UtcNow - lastPublish > TimeSpan.FromMilliseconds(150))
            {
                lastPublish = DateTimeOffset.UtcNow;
                Publish(job);
            }
        }

        Message end = await WithTimeout(t => f.ExpectAsync(MessageType.FileEnd, t), _options.IdleTimeout, ct).ConfigureAwait(false);
        string sha = Convert.ToHexStringLower(hash.GetHashAndReset());
        string? reason = null;
        if (end.I != i) throw new ProtocolException("End of the wrong file");
        if (end.Size != received || (declaredSize >= 0 && declaredSize != received)) reason = Reasons.SizeMismatch;
        else if (!string.Equals(end.Sha256, sha, StringComparison.Ordinal)) reason = Reasons.HashMismatch;

        if (reason is not null)
        {
            target.Abort();
            job.SetFile(i, s => s with { State = FileState.Failed, Reason = Messages.Describe(reason) });
            return new Message { T = MessageType.FileResult, I = i, Ok = false, Reason = reason };
        }

        ReceivedFile saved;
        try
        {
            saved = target.Commit(header.AsSpan(0, headerLength));
        }
        catch (Exception)
        {
            target.Abort();
            job.SetFile(i, s => s with { State = FileState.Failed, Reason = "Couldn't save the file in the chosen folder." });
            return new Message { T = MessageType.FileResult, I = i, Ok = false, Reason = Reasons.WriteFailed };
        }
        job.SetFile(i, s => s with
        {
            State = FileState.Done, SavedPath = saved.Path, Held = saved.Held, HoldReason = saved.HoldReason, Sha256 = sha, Size = received,
        });
        return new Message
        {
            T = MessageType.FileResult, I = i, Ok = true, Held = saved.Held ? true : null,
            Saved = System.IO.Path.GetFileName(saved.Path),
        };
    }

    // ───────────────────────── connecting ─────────────────────────

    private async Task<SecureChannel?> ConnectToPeerAsync(TrustedDevice peer, CancellationToken ct)
    {
        int port = peer.Port is > 0 and <= 65535 ? peer.Port : ProtocolInfo.DefaultPort;
        var known = peer.Addresses
            .Select(a => LocalNetwork.TryParseLocal(a, out IPAddress ip) ? new IPEndPoint(ip, port) : null)
            .Where(e => e is not null).Cast<IPEndPoint>().ToList();

        SecureChannel? channel = known.Count > 0 ? await ConnectFirstAsync(known, peer.Pin, ct).ConfigureAwait(false) : null;
        if (channel is not null) return channel;

        if (_discovery is null && !_options.EnableDiscovery) return null;
        var discovery = _discovery ?? new Discovery(_options.Port == 0 ? ProtocolInfo.DefaultPort : _options.Port, _identity.ShortId, Port, _ => false);
        IReadOnlyList<IPEndPoint> found = await discovery.FindAsync(peer.ShortId, TimeSpan.FromSeconds(1.5), ct).ConfigureAwait(false);
        var fresh = found.Where(e => !known.Contains(e)).ToList();
        return fresh.Count > 0 ? await ConnectFirstAsync(fresh, peer.Pin, ct).ConfigureAwait(false) : null;
    }

    /// <summary>Tries every address at once and keeps the first that proves it holds the expected key.</summary>
    private async Task<SecureChannel?> ConnectFirstAsync(IReadOnlyList<IPEndPoint> endpoints, string expectedPin, CancellationToken ct)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempts = endpoints.Select(ep => SecureChannel.ConnectAsync(ep, _identity, expectedPin, _options.ConnectTimeout, race.Token)).ToList();
        SecureChannel? winner = null;
        var pending = new List<Task<SecureChannel>>(attempts);
        while (pending.Count > 0)
        {
            Task<SecureChannel> done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            if (done.IsFaulted && Debug) Console.Error.WriteLine($"[clickdrop] connect failed: {done.Exception?.GetBaseException()}");
            if (done.IsCompletedSuccessfully)
            {
                if (winner is null)
                {
                    winner = done.Result;
                    race.Cancel();
                }
                else
                {
                    done.Result.Dispose();
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        return winner;
    }

    // ───────────────────────── helpers ─────────────────────────

    private static readonly bool Debug = Environment.GetEnvironmentVariable("CLICKDROP_DEBUG") == "1";

    private Message Hello(string? purpose, string? token = null) => new()
    {
        T = MessageType.Hello,
        V = ProtocolInfo.Version,
        Name = _options.DeviceName,
        Kind = _options.Kind,
        Purpose = purpose,
        Token = token,
        Port = Port > 0 ? Port : null,
    };

    private bool IsBurst(string pin)
    {
        Queue<DateTimeOffset> q = _offerTimes.GetOrAdd(pin, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            while (q.Count > 0 && now - q.Peek() > TimeSpan.FromMinutes(1)) q.Dequeue();
            q.Enqueue(now);
            return q.Count > _options.BurstLimitPerMinute;
        }
    }

    private void FinishFromFiles(TransferJob job)
    {
        TransferSnapshot s = job.Snapshot();
        int ok = s.Files.Count(x => x.State == FileState.Done);
        int bad = s.Files.Count(x => x.State is FileState.Failed or FileState.Skipped);
        if (ok > 0 && bad == 0) job.SetState(TransferState.Done);
        else if (ok > 0) job.SetState(TransferState.PartlyDone);
        else job.SetState(TransferState.Failed, s.Files.FirstOrDefault(x => x.Reason is not null)?.Reason ?? "Nothing was transferred.");
    }

    private static void Fail(TransferJob job, Exception e)
    {
        if (job.IsCanceled)
        {
            job.SetFiles((_, s) => s.State is FileState.Pending or FileState.Transferring ? s with { State = FileState.Failed, Reason = "Canceled." } : s);
            job.SetState(TransferState.Canceled, "Canceled.");
            return;
        }
        string message = e switch
        {
            ClickDropException c => c.Message,
            RemoteErrorException r => Messages.Describe(r.Code),
            TimeoutException => "The other device stopped responding.",
            OperationCanceledException => "The connection was closed.",
            System.IO.FileNotFoundException or System.IO.DirectoryNotFoundException =>
                "A file was moved or deleted before it was sent. Select it again and send it.",
            UnauthorizedAccessException => "ClickDrop isn't allowed to read a file. Copy it somewhere you own, then send it.",
            System.IO.EndOfStreamException or System.IO.IOException or SocketException =>
                "The connection dropped. When both devices are back on the same Wi-Fi, choose Try again.",
            ProtocolException => "The other device sent something unexpected, so the transfer stopped.",
            System.Security.Authentication.AuthenticationException => "The other device couldn't prove it's the paired device.",
            _ => "Something went wrong: " + e.Message,
        };
        job.SetFiles((_, s) => s.State is FileState.Pending or FileState.Transferring ? s with { State = FileState.Failed, Reason = message } : s);
        TransferSnapshot snap = job.Snapshot();
        job.SetState(snap.Files.Any(x => x.State == FileState.Done) ? TransferState.PartlyDone : TransferState.Failed, message);
    }

    private void Publish(TransferJob job)
    {
        try { TransferChanged?.Invoke(job.Snapshot()); }
        catch (Exception) { /* a UI handler must never break a transfer */ }
    }

    private static async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> action, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await action(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    private static async Task WithTimeout(Func<CancellationToken, Task> action, TimeSpan timeout, CancellationToken ct)
    {
        await WithTimeout<bool>(async t => { await action(t).ConfigureAwait(false); return true; }, timeout, ct).ConfigureAwait(false);
    }

    private static async Task TrySend(FrameStream f, Message m)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await f.WriteMessageAsync(m, cts.Token).ConfigureAwait(false);
        }
        catch (Exception) { }
    }

    private static string CleanName(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        string clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        clean = FileNames.Sanitize(clean);
        return clean.Length > 40 ? clean[..40] : clean;
    }

    private static string CleanKind(string? kind) =>
        kind is ProtocolInfo.KindAndroid or ProtocolInfo.KindWindows ? kind : "device";
}
