using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Sharing;

/// <summary>
/// One message between the owner's and a guest's Maswadda: <see cref="T"/> says what it is, the rest is filled as that
/// kind needs. Fields that are not known are ignored; another <see cref="ShareLink.Version"/> is refused in the greeting.
/// </summary>
public sealed record ShareMessage
{
    // Guest to owner
    public const string Hello = "hello";
    public const string File = "file";
    public const string Leave = "leave";

    /// <summary>A change by a guest: all of it is taken, or nothing. Answered with <see cref="Done"/> or <see cref="Refused"/>.</summary>
    public const string Edit = "edit";

    /// <summary>The guest types in the card <see cref="Id"/>, or, without one, no longer types.</summary>
    public const string Lock = "lock";

    /// <summary>The guest would like to edit.</summary>
    public const string Ask = "ask";

    // Owner to guest (File too, with a part of the bytes)
    public const string Wait = "wait";
    public const string Welcome = "welcome";
    public const string Changes = "changes";
    public const string People = "people";
    public const string NoFile = "nofile";
    public const string Done = "done";
    public const string Refused = "refused";
    public const string Locks = "locks";
    public const string Bye = "bye";

    // Both
    public const string Ping = "ping";

    /// <summary>A guest's messages are small, unless they may edit; before the owner allowed them, even smaller.</summary>
    public const int MaxFromStranger = 4 * 1024;
    public const int MaxFromGuest = 64 * 1024;
    public const int MaxFromEditor = 2 * 1024 * 1024;
    public const int MaxFromOwner = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 16,
        NumberHandling = JsonNumberHandling.Strict,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // Arabic stays two bytes a letter; nothing here is put into a web page
    };

    public string T { get; init; } = string.Empty;

    /// <summary>The version of the messages (greeting and goodbye).</summary>
    public int? V { get; init; }

    public string? Key { get; init; }

    /// <summary>Given to an allowed guest, so that a lost connection comes back without asking the owner again.</summary>
    public string? Pass { get; init; }

    public string? Name { get; init; }

    /// <summary>Which run of the share <see cref="Since"/> and <see cref="Rev"/> count in.</summary>
    public string? Epoch { get; init; }

    /// <summary>The last state the guest has.</summary>
    public long? Since { get; init; }

    public long? Rev { get; init; }

    /// <summary>The whole pad follows: forget what was there.</summary>
    public bool? All { get; init; }

    /// <summary>The state is complete only after the next message.</summary>
    public bool? More { get; init; }

    public SharedPadLook? Pad { get; init; }
    public IReadOnlyList<SharedCard>? Cards { get; init; }
    public IReadOnlyList<SharedLine>? Lines { get; init; }

    /// <summary>Cards and lines that are gone.</summary>
    public IReadOnlyList<Guid>? Gone { get; init; }

    /// <summary>The number of an edit, counted by the guest. The same number again is the same edit, sent again after a lost connection.</summary>
    public long? N { get; init; }

    /// <summary>Of an edit: what to delete. Of its answer: the versions the cards and lines have now.</summary>
    public IReadOnlyList<SharedRef>? Refs { get; init; }

    /// <summary>The cards that others type in now.</summary>
    public IReadOnlyList<SharedLock>? Held { get; init; }

    /// <summary>The names of who is there, the owner first.</summary>
    public IReadOnlyList<string>? Names { get; init; }

    /// <summary>"preview" or "control".</summary>
    public string? Right { get; init; }

    /// <summary>The owner has not answered the guest's wish to edit yet.</summary>
    public bool? Asked { get; init; }

    public bool? Copy { get; init; }

    /// <summary>The card of a file; empty for the pad's background picture.</summary>
    public Guid? Id { get; init; }
    public string? Tag { get; init; }
    public int? Size { get; init; }
    public byte[]? Data { get; init; }
    public string? Why { get; init; }

    public byte[] Write() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <exception cref="ShareProtocolException">It is not a message.</exception>
    public static ShareMessage Read(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<ShareMessage>(bytes, Json) is { T.Length: > 0 } message ? message : throw new ShareProtocolException("Empty message.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            // The text of the exception can quote the message, which may hold a key.
            throw new ShareProtocolException("Not a message.");
        }
    }

    internal static string Text<T>(T value) => JsonSerializer.Serialize(value, Json);
}

/// <summary>Why the owner's side ended a connection.</summary>
public static class ShareBye
{
    public const string Version = "version";
    public const string Key = "key";
    public const string Denied = "denied";
    public const string Removed = "removed";
    public const string Stopped = "stopped";
    public const string Full = "full";
}

/// <summary>Why the owner's side did not take an edit. The guest then has the current cards.</summary>
public static class ShareRefusal
{
    public const string Preview = "preview";

    /// <summary>Somebody changed the card since the version the edit was made on.</summary>
    public const string Changed = "changed";
    public const string Gone = "gone";
    public const string Locked = "locked";

    /// <summary>A placeholder, a card that needs a file, or one that guests may not have at all.</summary>
    public const string Kind = "kind";
    public const string Size = "size";
    public const string Full = "full";

    /// <summary>Too much at once: the same edit may come again a moment later.</summary>
    public const string Slow = "slow";
    public const string Error = "error";
}

/// <summary>A card or a line in the version <paramref name="V"/>.</summary>
public sealed record SharedRef(Guid Id, int V);

/// <summary>A card and who types in it.</summary>
public sealed record SharedLock(Guid Id, string Name);

/// <summary>The pad itself: its title, and its background without the key or path of a picture.</summary>
public sealed record SharedPadLook
{
    public string Title { get; init; } = string.Empty;
    public string? Background { get; init; }
    public SharedFile? Picture { get; init; }
}

/// <summary>A file a guest may ask for. <see cref="Tag"/> changes when the file does and says nothing about where it is.</summary>
public sealed record SharedFile(string Tag, string? Name = null, long? Size = null);

public sealed record SharedReaction(string Emoji, int Count);

public sealed record SharedLine
{
    public Guid Id { get; init; }

    /// <summary>Goes up by one with every change of the line, for conflict checks.</summary>
    public int V { get; init; }
    public Guid From { get; init; }
    public Guid To { get; init; }
    public string? Label { get; init; }
    public int Style { get; init; }
}

/// <summary>A card as it leaves the owner's computer: only what <see cref="SharedCards"/> lets through.</summary>
public sealed record SharedCard
{
    /// <summary>The <see cref="Kind"/> of a card whose content stays with the owner; <see cref="Of"/> says what it is.</summary>
    public const string Hidden = "Hidden";

    public Guid Id { get; init; }

    /// <summary>The Panel card it is in, when that is on the pad.</summary>
    public Guid? In { get; init; }

    /// <summary>Goes up by one with every change of the card, for conflict checks.</summary>
    public int V { get; init; }
    public string Kind { get; init; } = Hidden;
    public string? Of { get; init; }
    public string? Title { get; init; }
    public string? Text { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public int Z { get; init; }
    public string? Accent { get; init; }
    public string? Color { get; init; }
    public string? Back { get; init; }
    public string? Border { get; init; }
    public string? Font { get; init; }
    public double? FontSize { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public int Align { get; init; }
    public bool Minimal { get; init; }
    public bool Folded { get; init; }
    public bool Task { get; init; }
    public bool Done { get; init; }
    public string? Due { get; init; }
    public string? Language { get; init; }
    public bool? LineNumbers { get; init; }
    public string? Marker { get; init; }
    public string? Frame { get; init; }
    public string? Fit { get; init; }
    public string? Direction { get; init; }
    public IReadOnlyList<SharedReaction>? Reactions { get; init; }
    public long? Milliseconds { get; init; }
    public SharedFile? File { get; init; }
}
