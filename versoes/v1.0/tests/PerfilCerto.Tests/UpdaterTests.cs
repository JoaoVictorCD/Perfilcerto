using System;
using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class UpdaterTests
{
    [Theory]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.1", 1)]
    [InlineData("1.0.0-alpha.10", "1.0.0-alpha.9", 1)]
    [InlineData("1.0.0", "1.0.0-alpha.9", 1)]
    [InlineData("1.0.0-beta.1", "1.0.0-alpha.5", 1)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("v1.0.0-alpha.2", "1.0.0-alpha.2", 0)]
    [InlineData("1.0.0-alpha.1", "1.0.0", -1)]
    public void ComparesVersions(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(Updater.Compare(a, b)));

    [Fact]
    public void ExtractsHashFromUtf8AndUtf16()
    {
        const string h = "4D0A9E6F2B1C3D4E5F60718293A4B5C6D7E8F90112233445566778899AABBCCD";
        Assert.Equal(h, Updater.ExtractHash(System.Text.Encoding.UTF8.GetBytes(h.ToLowerInvariant() + "\r\n")));
        var utf16 = new List<byte> { 0xFF, 0xFE };
        utf16.AddRange(System.Text.Encoding.Unicode.GetBytes(h + "\r\n"));
        Assert.Equal(h, Updater.ExtractHash(utf16.ToArray()));
        Assert.Throws<InvalidOperationException>(() => Updater.ExtractHash(new byte[] { 1, 2, 3 }));
    }
}
