using System.Security.Cryptography;
using System.Text;

namespace FolderLatch.Core.Tests;

public sealed class DpapiTests
{
    [Fact]
    public void RoundTrip()
    {
        var data = Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef");
        var entropy = Encoding.UTF8.GetBytes("e");

        var protectedData = Dpapi.Protect(data, entropy);

        Assert.NotEqual(data, protectedData);
        Assert.Equal(data, Dpapi.Unprotect(protectedData, entropy));
    }

    [Fact]
    public void WrongEntropy_Fails()
    {
        var protectedData = Dpapi.Protect([1, 2, 3], [9]);

        Assert.ThrowsAny<CryptographicException>(() => Dpapi.Unprotect(protectedData, [8]));
    }

    [Fact]
    public void StoreId_RoundTrip_HidesTheId()
    {
        const string id = "0123456789abcdef0123456789abcdef";

        var text = Dpapi.ProtectStoreId(id);

        Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(id, Dpapi.TryUnprotectStoreId(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AQIDBA==")]
    public void StoreId_Unreadable_IsNull(string? text)
    {
        Assert.Null(Dpapi.TryUnprotectStoreId(text));
    }
}
