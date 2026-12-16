using System.Text;
using Game.Api.Auth;
using Konscious.Security.Cryptography;

namespace Game.Api.Tests.Persistence;

/// <summary>Password hashes (ADR 010 P2), checked against values published elsewhere.</summary>
public sealed class PasswordHasherTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The package computes what RFC 9106, section 5.3, says it should.</summary>
    [Fact]
    public void Package_Rfc9106TestVector_Matches()
    {
        using var argon = new Argon2id([.. Enumerable.Repeat((byte)1, 32)])
        {
            Salt = [.. Enumerable.Repeat((byte)2, 16)],
            KnownSecret = [.. Enumerable.Repeat((byte)3, 8)],
            AssociatedData = [.. Enumerable.Repeat((byte)4, 12)],
            MemorySize = 32,
            Iterations = 3,
            DegreeOfParallelism = 4,
        };

        Assert.Equal("0D640DF58D78766C08C037A34A8B53C9D01EF0452D75B65EB52520E96B01E659", Convert.ToHexString(argon.GetBytes(32)));
    }

    /// <summary>And we give it the parameters the right way round: a value from the reference implementation's own tests.</summary>
    [Fact]
    public async Task Compute_ReferenceImplementationValue_Matches()
    {
        var hash = await PasswordHasher.ComputeAsync("password", Encoding.UTF8.GetBytes("somesalt"), 65536, 2, 1, 32);

        Assert.Equal("09316115D5CF24ED5A15A31A3BA326E5CF32EDC24702987C02B6566F61913CF7", Convert.ToHexString(hash));
    }

    [Fact]
    public async Task Hash_OnlyTheSamePasswordVerifies()
    {
        using var hasher = new PasswordHasher();
        var stored = await hasher.HashAsync("pässword with spaces", Ct);
        var again = await hasher.HashAsync("pässword with spaces", Ct);

        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", stored, StringComparison.Ordinal);
        Assert.NotEqual(stored, again); // salted
        Assert.True(await hasher.VerifyAsync("pässword with spaces", stored, Ct));
        Assert.False(await hasher.VerifyAsync("Pässword with spaces", stored, Ct));
        Assert.False(await hasher.VerifyAsync("pässword with spaces", null, Ct)); // no such account
        Assert.False(PasswordHasher.NeedsRehash(stored!));
    }

    [Fact]
    public async Task Verify_HashWithOldParameters_WorksAndAsksForANewOne()
    {
        using var hasher = new PasswordHasher();
        byte[] salt = [1, 2, 3, 4, 5, 6, 7, 8];
        var old = PasswordHasher.Format(1024, 1, 1, salt, await PasswordHasher.ComputeAsync("correct horse", salt, 1024, 1, 1, 24));

        Assert.True(await hasher.VerifyAsync("correct horse", old, Ct));
        Assert.True(PasswordHasher.NeedsRehash(old));
    }
}
