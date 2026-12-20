using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClickDrop.Core.Protocol;

public enum FrameType : byte
{
    Control = 1,
    Data = 2,
    EndOfFile = 3,
}

public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}

/// <summary>
/// Frames on the wire: [type: 1 byte][length: 4 bytes, big-endian][payload].
/// Control frames carry UTF-8 JSON. Data frames carry raw file bytes. An EndOfFile frame has no payload.
/// </summary>
public sealed class FrameStream
{
    public const int HeaderSize = 5;

    private readonly Stream _stream;
    private readonly byte[] _header = new byte[HeaderSize];

    public FrameStream(Stream stream)
    {
        _stream = stream;
    }

    public Stream BaseStream => _stream;

    public async Task WriteMessageAsync(Message message, CancellationToken ct)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, MessageJson.Options);
        if (json.Length > ProtocolInfo.MaxControlFrame)
            throw new ProtocolException("Control message too large");
        byte[] frame = new byte[HeaderSize + json.Length];
        frame[0] = (byte)FrameType.Control;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), json.Length);
        json.CopyTo(frame, HeaderSize);
        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a data frame. <paramref name="buffer"/> must hold the payload at offset <see cref="HeaderSize"/>;
    /// the header is written into its first bytes so the frame goes out in one write.
    /// </summary>
    public ValueTask WriteDataFrameAsync(byte[] buffer, int payloadLength, CancellationToken ct)
    {
        if (payloadLength <= 0 || payloadLength > ProtocolInfo.MaxDataChunk)
            throw new ArgumentOutOfRangeException(nameof(payloadLength));
        buffer[0] = (byte)FrameType.Data;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1), payloadLength);
        return _stream.WriteAsync(buffer.AsMemory(0, HeaderSize + payloadLength), ct);
    }

    public async Task WriteEndOfFileAsync(CancellationToken ct)
    {
        byte[] frame = new byte[HeaderSize];
        frame[0] = (byte)FrameType.EndOfFile;
        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task<(FrameType Type, int Length)> ReadHeaderAsync(CancellationToken ct)
    {
        await _stream.ReadExactlyAsync(_header, ct).ConfigureAwait(false);
        var type = (FrameType)_header[0];
        int length = BinaryPrimitives.ReadInt32BigEndian(_header.AsSpan(1));
        switch (type)
        {
            case FrameType.Control:
                if (length <= 0 || length > ProtocolInfo.MaxControlFrame) throw new ProtocolException("Bad control frame length");
                break;
            case FrameType.Data:
                if (length <= 0 || length > ProtocolInfo.MaxDataChunk) throw new ProtocolException("Bad data frame length");
                break;
            case FrameType.EndOfFile:
                if (length != 0) throw new ProtocolException("Bad end-of-file frame");
                break;
            default:
                throw new ProtocolException("Unknown frame type");
        }
        return (type, length);
    }

    public async Task<Message> ReadMessageAsync(CancellationToken ct)
    {
        var (type, length) = await ReadHeaderAsync(ct).ConfigureAwait(false);
        if (type != FrameType.Control) throw new ProtocolException("Expected a control message");
        return await ReadMessageBodyAsync(length, ct).ConfigureAwait(false);
    }

    public async Task<Message> ReadMessageBodyAsync(int length, CancellationToken ct)
    {
        byte[] body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        Message? message;
        try
        {
            message = JsonSerializer.Deserialize<Message>(body, MessageJson.Options);
        }
        catch (JsonException)
        {
            throw new ProtocolException("Malformed control message");
        }
        if (message is null || string.IsNullOrEmpty(message.T)) throw new ProtocolException("Control message without a type");
        return message;
    }

    public async Task<Message> ExpectAsync(string type, CancellationToken ct)
    {
        Message message = await ReadMessageAsync(ct).ConfigureAwait(false);
        if (message.T == MessageType.Error)
            throw new RemoteErrorException(message.Code ?? Reasons.Protocol);
        if (message.T != type) throw new ProtocolException($"Expected '{type}' but got '{message.T}'");
        return message;
    }

    public ValueTask ReadPayloadAsync(Memory<byte> buffer, CancellationToken ct) => _stream.ReadExactlyAsync(buffer, ct);
}

/// <summary>The other device reported an error and closed the conversation.</summary>
public sealed class RemoteErrorException : Exception
{
    public RemoteErrorException(string code) : base(code)
    {
        Code = code;
    }

    public string Code { get; }
}
