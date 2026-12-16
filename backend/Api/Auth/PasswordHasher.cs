using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Konscious.Security.Cryptography;

namespace Game.Api.Auth;

/// <summary>
/// Argon2id (ADR 010 P2). Text form <c>$argon2id$v=19$m=19456,t=2,p=1$salt$hash</c>: each hash names its own parameters, so
/// raising them here keeps the old ones working.
/// </summary>
internal sealed class PasswordHasher : IDisposable
{
    private const int MemoryKib = 19456;
    private const int Passes = 2;
    private const int Lanes = 1;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Verified when a name does not exist, so that this takes as long as a wrong password.</summary>
    private static readonly string Nobody =
        Format(MemoryKib, Passes, Lanes, new byte[SaltBytes], new byte[HashBytes]);

    // One hash needs 19 MiB and about a twentieth of a second of one core. Without a limit, a burst of log-ins takes both
    // from everything else on the machine.
    private readonly ConcurrencyLimiter _limiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 4,
        QueueLimit = 64,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    /// <summary>Null: too busy.</summary>
    public async Task<string?> HashAsync(string password, CancellationToken cancellationToken)
    {
        using var lease = await _limiter.AcquireAsync(1, cancellationToken);
        if (!lease.IsAcquired)
        {
            return null;
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return Format(MemoryKib, Passes, Lanes, salt, await ComputeAsync(password, salt, MemoryKib, Passes, Lanes, HashBytes));
    }

    /// <summary>
    /// Is this the password of <paramref name="stored"/> (null = there is no such account: always false, but not faster)?
    /// Null: too busy.
    /// </summary>
    public async Task<bool?> VerifyAsync(string password, string? stored, CancellationToken cancellationToken)
    {
        using var lease = await _limiter.AcquireAsync(1, cancellationToken);
        if (!lease.IsAcquired)
        {
            return null;
        }

        var (memory, passes, lanes, salt, hash) = Parse(stored ?? Nobody);
        var computed = await ComputeAsync(password, salt, memory, passes, lanes, hash.Length);
        return CryptographicOperations.FixedTimeEquals(computed, hash) && stored is not null;
    }

    /// <summary>Was it made with other parameters than the ones used now?</summary>
    public static bool NeedsRehash(string stored)
    {
        var (memory, passes, lanes, _, hash) = Parse(stored);
        return memory != MemoryKib || passes != Passes || lanes != Lanes || hash.Length != HashBytes;
    }

    public void Dispose() => _limiter.Dispose();

    internal static async Task<byte[]> ComputeAsync(
        string password, byte[] salt, int memoryKib, int passes, int lanes, int hashBytes)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKib,
            Iterations = passes,
            DegreeOfParallelism = lanes,
        };
        return await argon.GetBytesAsync(hashBytes);
    }

    internal static string Format(int memoryKib, int passes, int lanes, byte[] salt, byte[] hash) =>
        string.Create(CultureInfo.InvariantCulture, $"$argon2id$v=19$m={memoryKib},t={passes},p={lanes}${Encode(salt)}${Encode(hash)}");

    private static (int Memory, int Passes, int Lanes, byte[] Salt, byte[] Hash) Parse(string stored)
    {
        var parts = stored.Split('$');
        if (parts is not ["", "argon2id", "v=19", var parameters, var salt, var hash])
        {
            throw new FormatException("A stored password hash is not in the argon2id format.");
        }

        var values = parameters.Split(',').Select(p => int.Parse(p[2..], CultureInfo.InvariantCulture)).ToArray();
        return (values[0], values[1], values[2], Decode(salt), Decode(hash));
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) => Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));
}
