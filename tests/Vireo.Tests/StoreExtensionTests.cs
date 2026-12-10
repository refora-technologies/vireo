using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class StoreExtensionTests
{
    private static byte[] Zip(string manifest)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write(manifest);
            using (var w = new StreamWriter(zip.CreateEntry("content.js").Open())) w.Write("console.log(1)");
        }
        return ms.ToArray();
    }

    private const string Manifest = """{"manifest_version":3,"name":"Test helper","version":"1.0","permissions":["storage","tabs","contextMenus"],"host_permissions":["<all_urls>"]}""";

    [Fact]
    public void A_signed_file_is_accepted_with_the_id_its_key_makes()
    {
        using var key = RSA.Create(2048);
        var crx = Crx3.Pack(Zip(Manifest), key);
        var package = Crx3.Verify(crx);
        Assert.Equal(Crx3.IdForKey(key.ExportSubjectPublicKeyInfo()), package.Id);
        Assert.Matches("^[a-p]{32}$", package.Id);
    }

    [Fact]
    public void A_file_changed_after_signing_is_refused()
    {
        using var key = RSA.Create(2048);
        var crx = Crx3.Pack(Zip(Manifest), key);
        crx[^20] ^= 0xFF; // a byte of the .zip changed
        var e = Assert.Throws<InvalidDataException>(() => Crx3.Verify(crx));
        Assert.Contains("changed after it was signed", e.Message);
    }

    [Fact]
    public void Junk_and_old_formats_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => Crx3.Verify(Encoding.ASCII.GetBytes("PK\u0003\u0004 not a crx at all")));
        var v2 = new byte[64]; "Cr24"u8.CopyTo(v2); BitConverter.GetBytes(2u).CopyTo(v2, 4);
        Assert.Throws<InvalidDataException>(() => Crx3.Verify(v2));
        var big = new byte[64]; "Cr24"u8.CopyTo(big); BitConverter.GetBytes(3u).CopyTo(big, 4); BitConverter.GetBytes(10_000u).CopyTo(big, 8);
        Assert.Throws<InvalidDataException>(() => Crx3.Verify(big));
    }

    [Fact]
    public void Another_extensions_id_is_refused()
    {
        using var key = RSA.Create(2048);
        var crx = Crx3.Pack(Zip(Manifest), key);
        var e = Assert.Throws<InvalidDataException>(() => ExtensionManager.PrepareFromStore(crx, new string('a', 32)));
        Assert.Contains("different extension", e.Message);
    }

    [Fact]
    public void Prepared_from_a_store_its_manifest_carries_the_publisher_key()
    {
        using var key = RSA.Create(2048);
        var crx = Crx3.Pack(Zip(Manifest), key);
        var id = Crx3.IdForKey(key.ExportSubjectPublicKeyInfo());
        var (folder, json, package) = ExtensionManager.PrepareFromStore(crx, id);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            Assert.Equal(Convert.ToBase64String(package.PublicKey), doc.RootElement.GetProperty("key").GetString());
            Assert.Equal("Test helper", doc.RootElement.GetProperty("name").GetString());
            Assert.Contains("\"key\"", json);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh", ExtensionStore.Chrome, "ddkjiahejlhfcafbddmgiahcphecmpfh")]
    [InlineData("https://chromewebstore.google.com/detail/ddkjiahejlhfcafbddmgiahcphecmpfh", ExtensionStore.Chrome, "ddkjiahejlhfcafbddmgiahcphecmpfh")]
    [InlineData("https://chrome.google.com/webstore/detail/x/ddkjiahejlhfcafbddmgiahcphecmpfh?hl=en", ExtensionStore.Chrome, "ddkjiahejlhfcafbddmgiahcphecmpfh")]
    [InlineData("https://microsoftedge.microsoft.com/addons/detail/some-name/odfafepnkmbhccpbejgmiehpchacaeak", ExtensionStore.Edge, "odfafepnkmbhccpbejgmiehpchacaeak")]
    public void Store_pages_give_their_extension(string url, ExtensionStore store, string id)
    {
        Assert.Equal((store, id), StoreExtensions.FromPage(url));
    }

    [Theory]
    [InlineData("https://chromewebstore.google.com/")]
    [InlineData("https://chromewebstore.google.com/category/extensions")]
    [InlineData("http://chromewebstore.google.com/detail/x/ddkjiahejlhfcafbddmgiahcphecmpfh")] // not https
    [InlineData("https://chromewebstore.google.com.evil.test/detail/x/ddkjiahejlhfcafbddmgiahcphecmpfh")]
    [InlineData("https://example.com/detail/x/ddkjiahejlhfcafbddmgiahcphecmpfh")]
    [InlineData("https://chromewebstore.google.com/detail/x/ddkjiahejlhfcafbddmgiahcphecmpfz")] // z is no id letter
    public void Other_pages_are_not_store_pages(string url) => Assert.Null(StoreExtensions.FromPage(url));

    [Fact]
    public void Downloads_come_only_from_the_stores()
    {
        Assert.True(StoreExtensions.TrustedHost("clients2.googleusercontent.com"));
        Assert.True(StoreExtensions.TrustedHost("edge.microsoft.com"));
        Assert.True(StoreExtensions.TrustedHost("msedgeextensions.sf.tlu.dl.delivery.mp.microsoft.com"));
        Assert.False(StoreExtensions.TrustedHost("google.com.evil.test"));
        Assert.False(StoreExtensions.TrustedHost("evilmicrosoft.com"));
        Assert.True(StoreExtensions.MayFetch(new Uri("https://clients2.googleusercontent.com/crx/blobs/x.crx")));
        Assert.True(StoreExtensions.MayFetch(new Uri("http://msedgeextensions.f.tlu.dl.delivery.mp.microsoft.com/x.crx")));
        Assert.False(StoreExtensions.MayFetch(new Uri("http://clients2.googleusercontent.com/crx/blobs/x.crx"))); // plain http elsewhere: no
        Assert.False(StoreExtensions.MayFetch(new Uri("https://example.com/x.crx")));
    }

    [Fact]
    public void What_it_asks_is_said_plainly_and_what_may_not_work_is_named()
    {
        var asks = StoreExtensions.Describe(Manifest);
        Assert.Contains("Read and change what you see on every site", asks.Can);
        Assert.Contains("See the address and title of every tab", asks.Can);
        Assert.DoesNotContain(asks.Can, c => c.Contains("storage", StringComparison.OrdinalIgnoreCase)); // harmless: not listed
        Assert.Contains("its items in the right-click menu", asks.MayNotWork);

        var few = StoreExtensions.Describe("""{"name":"x","content_scripts":[{"matches":["https://*.example.com/*","https://news.test/*"]}]}""");
        Assert.Equal(["Read and change what you see on example.com, news.test"], few.Can);
        Assert.Empty(few.MayNotWork);
    }
}
