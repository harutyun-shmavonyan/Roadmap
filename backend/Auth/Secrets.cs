using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;

namespace Roadmap.Api.Auth;

/// <summary>Random tokens, hashes and constant-time comparison, shared by every door.</summary>
public static class Secrets
{
    public static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[]? FromBase64Url(string s)
    {
        try
        {
            var t = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(t.PadRight(t.Length + (4 - t.Length % 4) % 4, '='));
        }
        catch (FormatException) { return null; }
    }

    /// <summary>SHA-256, hex. Enough for random tokens (their entropy is the protection); never for a password.</summary>
    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);
        return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
    }
}

/// <summary>
/// Short-lived signed tickets (HMAC-SHA256): the Google sign-in's state, the "first factor passed"
/// ticket, the consent form's CSRF token and one-posting CV links. Each purpose has its own key,
/// derived from <c>JWT_SECRET</c>, so a ticket for one purpose is worthless for another.
/// </summary>
public sealed class Signer(string secret)
{
    readonly byte[] _ikm = Encoding.UTF8.GetBytes(secret);

    byte[] Key(string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, _ikm, 32, info: Encoding.UTF8.GetBytes("roadmap/" + purpose));

    sealed record Envelope<T>(long E, T D);

    public string Sign<T>(string purpose, T payload, TimeSpan life)
    {
        var body = Secrets.Base64Url(JsonSerializer.SerializeToUtf8Bytes(
            new Envelope<T>(DateTimeOffset.UtcNow.Add(life).ToUnixTimeSeconds(), payload)));
        var mac = Secrets.Base64Url(HMACSHA256.HashData(Key(purpose), Encoding.ASCII.GetBytes(body)));
        return body + "." + mac;
    }

    public T? Verify<T>(string purpose, string? ticket) where T : class
    {
        if (string.IsNullOrEmpty(ticket)) return null;
        var dot = ticket.IndexOf('.');
        if (dot <= 0) return null;
        var body = ticket[..dot];
        var mac = Secrets.Base64Url(HMACSHA256.HashData(Key(purpose), Encoding.ASCII.GetBytes(body)));
        if (!Secrets.FixedTimeEquals(mac, ticket[(dot + 1)..])) return null;
        var raw = Secrets.FromBase64Url(body);
        if (raw is null) return null;
        try
        {
            var env = JsonSerializer.Deserialize<Envelope<T>>(raw);
            return env is null || env.E < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? null : env.D;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Password hashing (Argon2id) and the strength estimate behind the bar. The parameters are one of
/// the settings OWASP's password-storage guidance lists as equivalent — 9 MiB with 4 passes, 1 lane
/// — chosen over the 19 MiB one because the production heap is capped at 128 MB (see the
/// Dockerfile). They are stored with each hash, so they can be raised later without invalidating
/// the password already set.
/// </summary>
public static class Passwords
{
    public const int MinLength = 12;
    public const int MaxLength = 256;
    /// <summary>zxcvbn's 0–4; 3 is "safely unguessable" (about 10^8 guesses or more).</summary>
    public const int MinScore = 3;
    const int MemoryKb = 9216, Iterations = 4, Lanes = 1;

    // One at a time: each hash holds 9 MiB of a capped heap.
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string> HashAsync(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = await DeriveAsync(password, salt, MemoryKb, Iterations, Lanes);
        return $"argon2id$m={MemoryKb},t={Iterations},p={Lanes}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static async Task<bool> VerifyAsync(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "argon2id") return false;
        int m = 0, t = 0, p = 0;
        foreach (var kv in parts[1].Split(','))
        {
            var i = kv.IndexOf('=');
            if (i < 1 || !int.TryParse(kv[(i + 1)..], out var v)) return false;
            switch (kv[..i]) { case "m": m = v; break; case "t": t = v; break; case "p": p = v; break; }
        }
        if (m < 8 || m > 1 << 20 || t < 1 || t > 16 || p < 1 || p > 8) return false;
        byte[] salt, expected;
        try { salt = Convert.FromBase64String(parts[2]); expected = Convert.FromBase64String(parts[3]); }
        catch (FormatException) { return false; }
        var actual = await DeriveAsync(password, salt, m, t, p, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    static async Task<byte[]> DeriveAsync(string password, byte[] salt, int memoryKb, int iterations, int lanes, int length = 32)
    {
        await Gate.WaitAsync();
        try
        {
            using var a = new Argon2id(Encoding.UTF8.GetBytes(password))
            {
                Salt = salt, MemorySize = memoryKb, Iterations = iterations, DegreeOfParallelism = lanes,
            };
            return await a.GetBytesAsync(length);
        }
        finally { Gate.Release(); }
    }

    public sealed record StrengthResult(int Score, string Label, string CrackTime, string? Warning,
        IReadOnlyList<string> Suggestions, bool Acceptable, string? Problem);

    static readonly string[] Labels = ["Very weak", "Weak", "Fair", "Strong", "Very strong"];

    /// <summary>
    /// zxcvbn's estimate of how many guesses the password takes, which counts patterns a person
    /// would try (words, dates, keyboard runs, l33t) rather than character classes. The server is
    /// the rule: at least <see cref="MinLength"/> characters and a score of <see cref="MinScore"/>.
    /// </summary>
    public static StrengthResult Strength(string? password, IEnumerable<string?> context)
    {
        password ??= "";
        if (password.Length == 0)
            return new(0, Labels[0], "", null, [], false, $"Use at least {MinLength} characters.");
        if (password.Length > MaxLength)
            return new(0, Labels[0], "", null, [], false, $"Use at most {MaxLength} characters.");
        // zxcvbn's cost grows quickly with length; the first 72 characters decide the score.
        var sample = password.Length > 72 ? password[..72] : password;
        var inputs = context.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!)
            .Append("roadmap").ToList();
        var r = Zxcvbn.Core.EvaluatePassword(sample, inputs);
        var score = Math.Clamp(r.Score, 0, 4);
        string? problem =
            password.Length < MinLength ? $"Use at least {MinLength} characters ({MinLength - password.Length} more)."
            : score < MinScore ? "Too easy to guess. Add unrelated words or make it longer."
            : null;
        return new(score, Labels[score], r.CrackTimeDisplay?.OfflineSlowHashing1e4PerSecond ?? "",
            string.IsNullOrWhiteSpace(r.Feedback?.Warning) ? null : r.Feedback!.Warning,
            r.Feedback?.Suggestions?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [],
            problem is null, problem);
    }
}

/// <summary>
/// Time-based one-time codes (RFC 6238: HMAC-SHA1, 30-second steps, 6 digits), which is what
/// every authenticator app speaks. A code is accepted for its own step and one either side, and
/// never for a step at or before the last one accepted.
/// </summary>
public static class Totp
{
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    public static long StepNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    public static string Code(string secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var h = HMACSHA1.HashData(FromBase32(secret), counter);
        var o = h[^1] & 0x0f;
        var bin = ((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    /// <summary>The step the code matches, or null. <paramref name="lastStep"/> blocks replay.</summary>
    public static long? Match(string secret, string? code, long lastStep)
    {
        code = new string((code ?? "").Where(char.IsAsciiDigit).ToArray());
        if (code.Length != 6) return null;
        var now = StepNow();
        long? found = null;
        for (var s = now - 1; s <= now + 1; s++)
            if (s > lastStep && Secrets.FixedTimeEquals(Code(secret, s), code)) found ??= s;
        return found;
    }

    public static string Uri(string secret, string account, string issuer = "Roadmap") =>
        $"otpauth://totp/{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(account)}" +
        $"?secret={secret}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period=30";

    static string Base32(byte[] data)
    {
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5) { sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    static byte[] FromBase32(string s)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in s.ToUpperInvariant())
        {
            var v = Alphabet.IndexOf(c);
            if (v < 0) continue;
            buffer = (buffer << 5) | v; bits += 5;
            if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xff)); bits -= 8; }
        }
        return [.. bytes];
    }
}

/// <summary>
/// Wrong guesses: ten in fifteen minutes close that door for the rest of the window. Global, not
/// per address — X-Forwarded-For is the caller's to forge — and in memory, so a restart clears
/// it. Passwords and second-factor codes are counted apart: only someone who already passed the
/// first factor can reach the second, so guessing passwords cannot lock the owner out of a
/// Google sign-in.
/// </summary>
public sealed class Throttle
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    readonly ConcurrentDictionary<string, ConcurrentQueue<DateTime>> _failures = new();

    public TimeSpan? LockedFor(string door)
    {
        var q = _failures.GetOrAdd(door, _ => new());
        var now = DateTime.UtcNow;
        while (q.TryPeek(out var t) && now - t > Window) q.TryDequeue(out _);
        if (q.Count < MaxFailures || !q.TryPeek(out var oldest)) return null;
        return oldest + Window - now;
    }

    public void Fail(string door) => _failures.GetOrAdd(door, _ => new()).Enqueue(DateTime.UtcNow);

    public static string Wait(TimeSpan wait) =>
        $"Too many wrong tries. Try again in {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} min.";
}
