using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClickDrop.Core.Protocol;

public static class ProtocolInfo
{
    public const int Version = 1;
    public const int DefaultPort = 47823;

    /// <summary>Largest JSON control frame either side will accept.</summary>
    public const int MaxControlFrame = 1 << 20;

    /// <summary>Largest data chunk either side will accept.</summary>
    public const int MaxDataChunk = 1 << 20;

    /// <summary>Chunk size used when sending.</summary>
    public const int SendChunk = 256 * 1024;

    public const string KindWindows = "windows";
    public const string KindAndroid = "android";

    public const string PurposePair = "pair";
    public const string PurposeSend = "send";
    public const string PurposePing = "ping";
    public const string PurposeClip = "clip";
    public const string PurposeBrowse = "browse";
}

/// <summary>Message types. The protocol has no message that asks the other side to read, open, run or install anything.</summary>
public static class MessageType
{
    public const string Hello = "hello";
    public const string PairConfirm = "pair-confirm";
    public const string PairOk = "pair-ok";
    public const string PairNo = "pair-no";
    public const string Offer = "offer";
    public const string Answer = "answer";
    public const string File = "file";
    public const string FileEnd = "file-end";
    public const string FileResult = "file-result";
    public const string Done = "done";
    public const string Bye = "bye";
    public const string Error = "error";
    public const string Clip = "clip";
    public const string ClipOk = "clip-ok";
    public const string List = "list";
    public const string Listing = "listing";
    public const string Get = "get";
    public const string GetOk = "get-ok";
}

public static class Reasons
{
    public const string Declined = "declined";
    public const string Timeout = "timeout";
    public const string BlockedType = "blocked-type";
    public const string NoSpace = "no-space";
    public const string TooMany = "too-many";
    public const string TooLarge = "too-large";
    public const string Busy = "busy";
    public const string HashMismatch = "hash-mismatch";
    public const string SizeMismatch = "size-mismatch";
    public const string WriteFailed = "write-failed";
    public const string UnknownDevice = "unknown-device";
    public const string BadToken = "bad-token";
    public const string Version = "version";
    public const string Protocol = "protocol";
    public const string ClipboardOff = "clipboard-off";
    public const string BrowseOff = "browse-off";
    public const string NotFound = "not-found";
}

/// <summary>One item in a browsed folder. Paths are "/"-separated and start with a shared root's id.</summary>
public sealed class BrowseEntry
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("dir")] public bool Dir { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; } = -1;
    /// <summary>Last change, milliseconds since 1970 (UTC).</summary>
    [JsonPropertyName("mtime")] public long Modified { get; set; }
}

/// <summary>One JSON control message. Every field except <see cref="T"/> is optional.</summary>
public sealed class Message
{
    [JsonPropertyName("t")] public string T { get; set; } = "";
    [JsonPropertyName("v")] public int? V { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    [JsonPropertyName("purpose")] public string? Purpose { get; set; }
    [JsonPropertyName("token")] public string? Token { get; set; }
    [JsonPropertyName("port")] public int? Port { get; set; }
    [JsonPropertyName("tid")] public string? Tid { get; set; }
    [JsonPropertyName("files")] public List<OfferedFile>? Files { get; set; }
    [JsonPropertyName("answers")] public List<FileAnswer>? Answers { get; set; }
    [JsonPropertyName("declined")] public bool? Declined { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("i")] public int? I { get; set; }
    [JsonPropertyName("size")] public long? Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("ok")] public bool? Ok { get; set; }
    [JsonPropertyName("held")] public bool? Held { get; set; }
    [JsonPropertyName("saved")] public string? Saved { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("mime")] public string? Mime { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("entries")] public List<BrowseEntry>? Entries { get; set; }
    [JsonPropertyName("more")] public bool? More { get; set; }

    public static Message Of(string type) => new() { T = type };

    public static Message Fail(string code) => new() { T = MessageType.Error, Code = code };
}

public sealed class OfferedFile
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    /// <summary>Size in bytes, or -1 when the sender does not know it in advance.</summary>
    [JsonPropertyName("size")] public long Size { get; set; } = -1;

    [JsonPropertyName("mime")] public string? Mime { get; set; }

    /// <summary>The folder it sits in, relative to the sent folder, segments split by "/". Null for a loose file.</summary>
    [JsonPropertyName("dir")] public string? Dir { get; set; }
}

public sealed class FileAnswer
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
}

internal static class MessageJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
        MaxDepth = 8,
    };
}
