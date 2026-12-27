using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Variables;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of an SSH card: where it connects. Never a password, a passphrase, a key or anything the terminal showed.</summary>
public sealed record SshElementData
{
    /// <summary>A server's name or address, or a Host name of the user's own SSH settings. It can hold {{names}}, as can the user and the port.</summary>
    public string? Host { get; init; }

    public string? User { get; init; }

    public string? Port { get; init; }

    /// <summary>The path of a key file that the user named. The file itself is never opened here.</summary>
    public string? KeyFile { get; init; }

    /// <summary>The servers in between, as ssh's -J takes them.</summary>
    public string? Jump { get; init; }

    /// <summary>"local port:host:port". It listens on this computer only.</summary>
    public string? Forward { get; init; }

    /// <summary>What the server runs first. It must be allowed on this card (<see cref="SshElementCore.Mark"/>).</summary>
    public string? AfterConnect { get; init; }

    public bool KeepAlive { get; init; } = true;
}

/// <summary>
/// One server and the way to it. The text can come from another person, an agent or a file, so each part is checked when it is read
/// and again when its variables are filled in, and one bad part drops the whole server. ssh gets a list of arguments, never a line
/// for a shell.
/// </summary>
public sealed partial class SshElementCore : ElementCoreBase<SshElementData>
{
    public const int MaxAfterConnect = 2_000;

    private const int MaxPart = 255;
    private const int MaxPath = 1_000;
    private const string Shape = "Write user@host, user@host:port, or paste an ssh command.";

    public SshElementCore(SshElementData? data = null)
        : base(data ?? new SshElementData())
    {
        if (Problem(Data, isFilled: false) is not null)
        {
            Data = new SshElementData { KeepAlive = Data.KeepAlive };
        }
    }

    public static SshElementCore Load(string? stored) => new(LoadData(stored, () => new SshElementData()));

    public bool IsEmpty => Data.Host is null;

    public void Set(SshElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Problem(data, isFilled: false) is { } problem)
        {
            throw new ArgumentException(problem, nameof(data));
        }

        Data = data;
    }

    /// <summary>Nothing: a server is not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;

    // ---------------------------------------------------------------- reading what the user typed or pasted

    /// <summary>Reads "user@host", "user@host:port" or an ssh command. What the line does not say about the server is gone; the rest of <paramref name="now"/> stays.</summary>
    public static bool TryParse(string? line, SshElementData now, [NotNullWhen(true)] out SshElementData? data, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(now);
        data = null;
        problem = null;
        string text = (line ?? string.Empty).Trim();
        if (text.Any(IsUnseen))
        {
            problem = "This has line breaks or characters that nobody sees. " + Shape;
            return false;
        }

        if (Words(text) is not { Count: > 0 } words)
        {
            problem = Shape;
            return false;
        }

        bool isCommand = words[0].ToLowerInvariant() is "ssh" or "ssh.exe" && words.Count > 1;
        SshElementData read = new() { AfterConnect = now.AfterConnect, KeepAlive = now.KeepAlive };
        string? target = null;
        for (int i = isCommand ? 1 : 0; i < words.Count; i++)
        {
            string word = words[i];
            if (!word.StartsWith('-'))
            {
                if (target is not null)
                {
                    problem = isCommand
                        ? "There is more after the server's name. For something to run after connecting, use the right-click menu."
                        : Shape;
                    return false;
                }

                target = word;
                continue;
            }

            string option = word.Length > 1 ? word[..2] : word;
            if (!isCommand || option is not ("-p" or "-l" or "-i" or "-J" or "-L"))
            {
                problem = $"{(word.Length > 40 ? option : word)} is not taken over. An ssh command here can have -p, -l, -i, -J and -L.";
                return false;
            }

            string? value = word.Length > 2 ? word[2..] : ++i < words.Count ? words[i] : null;
            string? before = option switch { "-p" => read.Port, "-l" => read.User, "-i" => read.KeyFile, "-J" => read.Jump, _ => read.Forward };
            if (value is null || before is not null)
            {
                problem = value is null ? $"{option} has no value." : $"{option} is there twice. The card keeps one.";
                return false;
            }

            read = option switch
            {
                "-p" => read with { Port = value },
                "-l" => read with { User = value },
                "-i" => read with { KeyFile = value },
                "-J" => read with { Jump = value },
                _ => read with { Forward = value }
            };
        }

        if (target is null)
        {
            problem = "The server's name is missing. " + Shape;
            return false;
        }

        (string? user, string host, string? port) = Split(target);
        if ((user is not null && read.User is not null) || (port is not null && read.Port is not null))
        {
            problem = "The user or the port is there twice.";
            return false;
        }

        read = read with { Host = host, User = user ?? read.User, Port = port ?? read.Port };
        if (read.Forward is { } forward)
        {
            if (!TryParseForward(forward, out string? clean, out problem))
            {
                return false;
            }

            read = read with { Forward = clean };
        }

        problem = Problem(read, isFilled: false);
        if (problem is not null)
        {
            return false;
        }

        data = read;
        return true;
    }

    /// <summary>"8080:localhost:80", also with this computer's own address before it. Any other address would open the port to the network.</summary>
    public static bool TryParseForward(string? text, [NotNullWhen(true)] out string? forward, [NotNullWhen(false)] out string? problem)
    {
        forward = null;
        Match match = ForwardShape().Match(text?.Trim() ?? string.Empty);
        if (!match.Success || !IsPort(match.Groups["from"].Value) || !IsPort(match.Groups["to"].Value) || !IsHost(match.Groups["host"].Value.Trim('[', ']')))
        {
            problem = "Write the local port, the host and its port, like 8080:localhost:80. The local port is open on this computer only.";
            return false;
        }

        problem = null;
        forward = $"{match.Groups["from"].Value}:{match.Groups["host"].Value}:{match.Groups["to"].Value}";
        return true;
    }

    /// <summary>What is wrong with a command to run after connecting; null when nothing is.</summary>
    public static string? AfterConnectProblem(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.Length > MaxAfterConnect ? $"The command is longer than {MaxAfterConnect:N0} characters."
            : command.Any(IsUnseen) ? "The command has line breaks or characters that nobody sees."
            : command.TrimStart().StartsWith('-') ? "The command can't begin with a dash."
            : null;
    }

    // ---------------------------------------------------------------- filling and using it

    /// <summary>The server with its variables filled in, or what is wrong. A secret variable is refused: the line is shown and copied.</summary>
    public (SshElementData? Data, string? Problem) Fill(PadVariables? variables, Guid pad)
    {
        string? secret = null;
        string? missing = null;
        SshElementData filled = Data with { Host = Value(Data.Host), User = Value(Data.User), Port = Value(Data.Port) };
        string? problem = IsEmpty ? Shape
            : secret is not null ? $"{{{{{secret}}}}} is a secret, and a server's name, user and port are shown. Use a variable that is not secret."
            : missing is not null ? $"No value for {{{{{missing}}}}}."
            : Problem(filled, isFilled: true);
        return problem is null ? (filled, null) : (null, problem);

        string? Value(string? text) => text is null ? null : VariableSyntax.Replace(text, name =>
        {
            PadVariable? variable = variables?.Find(name, pad);
            if (variable is null)
            {
                missing ??= name;
            }
            else if (variable.IsSecret)
            {
                secret ??= name;
            }
            else
            {
                return variable.Stored;
            }

            return null;
        });
    }

    /// <summary>The arguments for ssh, one by one. Only for a server that <see cref="Fill"/> gave.</summary>
    public static IReadOnlyList<string> Arguments(SshElementData filled)
    {
        ArgumentNullException.ThrowIfNull(filled);
        if (Problem(filled, isFilled: true) is { } problem)
        {
            throw new ArgumentException(problem, nameof(filled));
        }

        List<string> arguments = Way(filled, withUser: true);
        if (filled.KeepAlive)
        {
            arguments.AddRange(["-o", "ServerAliveInterval=30", "-o", "ServerAliveCountMax=3"]);
        }

        if (filled.AfterConnect is not { } command)
        {
            arguments.Add(filled.Host!);
            return arguments;
        }

        // ssh reads options after the server's name too, so "--" ends them: without it a command could be an option.
        // The new line ends the command whatever it ends with; then the user's own shell goes on.
        arguments.AddRange(["-t", filled.Host!, "--", command + "\nexec $SHELL -l"]);
        return arguments;
    }

    /// <summary>What the card shows: the short form when that says all, else the ssh command.</summary>
    public static string Line(SshElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Host is null ? string.Empty
            : data.KeyFile is not null || data.Jump is not null || data.Forward is not null ? Command(data)
            : Name(data) + (data.Port is null ? string.Empty : ":" + data.Port);
    }

    /// <summary>The ssh command for the clipboard, without keep alive and without what runs after connecting.</summary>
    public static string Command(SshElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return string.Join(' ', Way(data, withUser: false).Prepend("ssh").Append(data.User is null ? data.Host! : $"{data.User}@{data.Host}").Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
    }

    /// <summary>"user@host".</summary>
    public static string Name(SshElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string host = data.Host is { } h && h.Contains(':') && data.Port is not null ? $"[{h}]" : data.Host ?? string.Empty;
        return data.User is null ? host : $"{data.User}@{host}";
    }

    /// <summary>
    /// Names this command for this server on this card. A computer remembers what its user allowed; a copy or an import is another
    /// card, so it is asked about again.
    /// </summary>
    public static string Mark(Guid card, SshElementData filled)
    {
        ArgumentNullException.ThrowIfNull(filled);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Ssh = card, Server = filled with { KeepAlive = true } })));
    }

    private static List<string> Way(SshElementData data, bool withUser)
    {
        List<string> way = [];
        Add("-p", data.Port);
        Add("-l", withUser ? data.User : null);
        Add("-i", data.KeyFile);
        Add("-J", data.Jump);
        Add("-L", data.Forward is { } forward ? "127.0.0.1:" + forward : null);
        return way;

        void Add(string option, string? value)
        {
            if (value is not null)
            {
                way.AddRange([option, value]);
            }
        }
    }

    // ---------------------------------------------------------------- the checks

    private static string? Problem(SshElementData data, bool isFilled)
    {
        if (data.Host is null)
        {
            return data == new SshElementData { KeepAlive = data.KeepAlive } ? null : Shape;
        }

        return !IsHost(Plain(data.Host, "x")) ? "This is not a server's name. " + Shape
            : data.User is { } user && !IsUser(Plain(user, "x")) ? "A user's name can have letters, digits and . _ - + @, and does not begin with a dash."
            : data.Port is { } port && !IsPort(Plain(port, port.Trim().StartsWith("{{", StringComparison.Ordinal) && port.Trim().EndsWith("}}", StringComparison.Ordinal) ? "22" : "x")) ? "A port is a number from 1 to 65535."
            : data.KeyFile is { } key && !IsKeyPath(key) ? "A key file is a full path on a drive of this computer, or one that begins with ~/."
            : data.Jump is { } jump && !(jump.Length <= MaxPath && jump.Split(',').All(IsJump)) ? "-J takes servers like user@host:port, with commas between them."
            : data.Forward is { } forward && !(TryParseForward(forward, out string? clean, out _) && clean == forward) ? "The port forward is not like 8080:localhost:80."
            : data.AfterConnect is { } command ? (string.IsNullOrWhiteSpace(command) ? "The command is empty." : AfterConnectProblem(command))
            : null;

        string Plain(string text, string standIn) => isFilled ? text : VariableSyntax.Replace(text, _ => standIn);
    }

    private static bool IsHost(string text) => text.Length <= MaxPart && (HostShape().IsMatch(text)
        || (text.Contains(':') && AddressShape().IsMatch(text) && IPAddress.TryParse(text, out IPAddress? address) && address.AddressFamily == AddressFamily.InterNetworkV6));

    private static bool IsUser(string text) => text.Length <= MaxPart && UserShape().IsMatch(text);

    private static bool IsPort(string text) =>
        text.Length is > 0 and <= 5 && text.All(char.IsAsciiDigit) && int.Parse(text, CultureInfo.InvariantCulture) is > 0 and <= 65_535;

    private static bool IsJump(string text)
    {
        (string? user, string host, string? port) = Split(text);
        return IsHost(host) && (user is null || IsUser(user)) && (port is null || IsPort(port));
    }

    /// <summary>Another computer is refused: only opening a file there would sign the user in. "%" and "$" are ssh's own signs for a path.</summary>
    private static bool IsKeyPath(string path) =>
        path.Length is >= 3 and <= MaxPath && !path.Any(IsUnseen) && path.AsSpan().IndexOfAny("\"<>|*?%$`&^;'") < 0
        && ((char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' && !path.AsSpan(3).Contains(':'))
            || (path[0] == '~' && path[1] is '\\' or '/' && !path.Contains(':')));

    private static bool IsUnseen(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned;

    private static (string? User, string Host, string? Port) Split(string target)
    {
        int at = target.LastIndexOf('@');
        string? user = at < 0 ? null : target[..at];
        string host = target[(at + 1)..];
        int colon = host.LastIndexOf(':');
        if (host.StartsWith('[') && host.IndexOf(']') is > 0 and var end)
        {
            string rest = host[(end + 1)..];
            return (user, rest.Length == 0 || rest[0] == ':' ? host[1..end] : host, rest.Length == 0 ? null : rest[1..]);
        }

        return colon > 0 && host.IndexOf(':') == colon ? (user, host[..colon], host[(colon + 1)..]) : (user, host, null);
    }

    /// <summary>The words of a line, with "…" and '…' around those that have spaces; null when a quote has no end. A backslash is a letter, as in a path.</summary>
    private static List<string>? Words(string line)
    {
        List<string> words = [];
        var word = new StringBuilder();
        bool isIn = false;
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
                _ = quote == '\0' ? word : word.Append(c);
            }
            else if (c is '"' or '\'')
            {
                (quote, isIn) = (c, true);
            }
            else if (line.AsSpan(i).StartsWith("{{") && line.IndexOf("}}", i, StringComparison.Ordinal) is > 0 and var end)
            {
                word.Append(line, i, end + 2 - i);
                (i, isIn) = (end + 1, true);
            }
            else if (c == ' ')
            {
                End();
            }
            else
            {
                word.Append(c);
                isIn = true;
            }
        }

        End();
        return quote == '\0' ? words : null;

        void End()
        {
            if (isIn)
            {
                words.Add(word.ToString());
                word.Clear();
                isIn = false;
            }
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._\-]*\z")]
    private static partial Regex HostShape();

    [GeneratedRegex(@"\A[0-9A-Fa-f:.]+\z")]
    private static partial Regex AddressShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._+@\-]*\z")]
    private static partial Regex UserShape();

    [GeneratedRegex(@"\A(?:(?:127\.0\.0\.1|localhost|\[::1\]):)?(?<from>[0-9]{1,5}):(?<host>\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9_][A-Za-z0-9._\-]*):(?<to>[0-9]{1,5})\z")]
    private static partial Regex ForwardShape();
}

/// <summary>The names in the user's own SSH settings. Only names: no addresses, users or key files are taken from there.</summary>
public static class SshSavedServers
{
    public const int Max = 500;

    /// <summary>The plain names of the "Host" lines, each once. Patterns are left out, and "Include" is not followed.</summary>
    public static IReadOnlyList<string> Names(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return [.. lines.Select(l => l.Trim())
            .Where(l => l.Length > 5 && l.StartsWith("Host", StringComparison.OrdinalIgnoreCase) && l[4] is ' ' or '\t' or '=')
            .SelectMany(l => l[4..].TrimStart(' ', '\t', '=').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).TakeWhile(n => !n.StartsWith('#')))
            .Select(n => n.Trim('"'))
            .Where(n => SshElementCore.TryParse(n, new SshElementData(), out SshElementData? data, out _) && data.Host == n)
            .Distinct(StringComparer.Ordinal)
            .Take(Max)];
    }
}

/// <summary>
/// Reads what ssh says, only to show a state and a reason. ssh has no other sign for "connected", and a server can write anything, so
/// nothing but words on the card may depend on it.
/// </summary>
public static partial class SshTalk
{
    /// <summary>The server has written something of its own, and ssh is not waiting for an answer.</summary>
    public static bool IsConnected(string screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        string[] lines = [.. screen.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        return lines.Length > 0 && !Question().IsMatch(lines[^1]) && lines.Any(l => !Question().IsMatch(l) && !Own().IsMatch(l));
    }

    /// <summary>Why it ended, in plain words. ssh itself ends with 255; every other code comes from the server.</summary>
    public static string Reason(string end, int code)
    {
        ArgumentNullException.ThrowIfNull(end);
        if (code != 255)
        {
            return code == 0 ? "The connection was closed." : string.Create(CultureInfo.InvariantCulture, $"The session ended with code {code}.");
        }

        return Has("IDENTIFICATION HAS CHANGED") ? "The server's identity is not the one this PC knows. ssh did not connect; read its warning above."
            : Has("Host key verification failed") ? "The server's identity was not accepted."
            : Has("Could not resolve hostname") ? "No server has this name."
            : Has("Connection refused") ? "The server refused the connection."
            : Has("Connection timed out") || Has("Operation timed out") ? "The server did not answer."
            : Has("No route to host") || Has("Network is unreachable") ? "The server can't be reached."
            : Has("Permission denied (") || Has("Too many authentication failures") ? "The server did not accept the sign-in."
            : Has("Connection reset") || Has("closed by remote host") || Has("Broken pipe") || Has("client_loop") || Has("not responding") || Has("Connection aborted") ? "The connection was lost."
            : "ssh ended with an error; read it above.";

        bool Has(string words) => end.Contains(words, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"'s password:|\AEnter passphrase for |\(yes/no(/\[fingerprint\])?\)\?|\APlease type 'yes'|\A(\([^)]*\) )?(Password|Passcode|Verification code|One-time password[^:]*|OTP[^:]*):\s*\z|\AEnter PIN for ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Question();

    [GeneratedRegex(@"\A(Warning: |\*\* |The authenticity of host |\S+ key fingerprint is |This key is not known |This host key is known |Permission denied, |ssh: |ssh_|kex_|bind |channel_|Could not request local forwarding|Received disconnect |Disconnected from |Connection |Host key )", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Own();
}
