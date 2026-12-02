namespace FolderLatch.Core.Tests;

public sealed class UnlockCodeTests
{
    // Low iteration count keeps the tests fast; the algorithm is the same.
    private const int FastIterations = 1_000;

    [Fact]
    public void Verify_AcceptsRightCode_RejectsWrongCode()
    {
        var code = UnlockCode.Create("open sesame", FastIterations);
        Assert.True(code.Verify("open sesame"));
        Assert.False(code.Verify("open Sesame"));
        Assert.False(code.Verify(""));
        Assert.False(code.Verify(null));
    }

    [Fact]
    public void Create_UsesRandomSalt()
    {
        var a = UnlockCode.Create("1234", FastIterations);
        var b = UnlockCode.Create("1234", FastIterations);
        Assert.Equal(16, a.Salt.Length);
        Assert.Equal(32, a.Hash.Length);
        Assert.NotEqual(a.Salt, b.Salt);
        Assert.NotEqual(a.Hash, b.Hash);
    }

    [Fact]
    public void DefaultIterations_Is600000()
    {
        Assert.Equal(600_000, UnlockCode.DefaultIterations);
        Assert.Equal(600_000, UnlockCode.Create("abcd").Iterations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public void Create_RejectsShortCodes(string code)
    {
        Assert.False(UnlockCode.IsValidNewCode(code));
        Assert.Throws<ArgumentException>(() => UnlockCode.Create(code, FastIterations));
    }

    [Fact]
    public void StoredRoundTrip_ThroughSettings_Verifies()
    {
        var settings = new LatchSettings();
        Assert.False(settings.HasCode);
        Assert.False(settings.VerifyCode("1234"));

        settings.SetCode(UnlockCode.Create("my-code", FastIterations));
        Assert.True(settings.HasCode);
        Assert.Equal(FastIterations, settings.CodeIterations);
        Assert.True(settings.VerifyCode("my-code"));
        Assert.False(settings.VerifyCode("my-cod"));
        Assert.DoesNotContain("my-code", settings.CodeHash!, StringComparison.Ordinal);
    }

    [Fact]
    public void FromStored_RejectsDamagedValues()
    {
        Assert.Throws<FormatException>(() => UnlockCode.FromStored("AAAA", "AAAA", FastIterations));
        Assert.Throws<FormatException>(() => UnlockCode.FromStored("not base64!", "AAAA", FastIterations));
        Assert.Throws<FormatException>(() => UnlockCode.FromStored("AAAA", Convert.ToBase64String(new byte[32]), 0));
    }
}
