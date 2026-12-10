using System.Net.Http;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// The real stores' files pass Vireo's check (signed by the publisher, the id the page shows). Only on request, as it uses
/// the internet: VIREO_LIVE=1. One small, well-known extension from each store.
/// </summary>
public class StoreExtensionLiveTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("VIREO_LIVE") == "1";

    [Theory]
    [InlineData(ExtensionStore.Chrome, "ddkjiahejlhfcafbddmgiahcphecmpfh")] // uBlock Origin Lite
    [InlineData(ExtensionStore.Edge, "cimighlppcgcoapaliogpjjdehbnofhn")]   // uBlock Origin Lite on Edge Add-ons
    public async Task A_real_store_file_passes_the_check(ExtensionStore store, string id)
    {
        if (!Enabled) return;
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(6) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
        var url = new Uri(StoreExtensions.DownloadUrl(store, id, "143.0.0.0"));
        byte[]? file = null;
        for (var hop = 0; hop < 6 && file is null; hop++)
        {
            Assert.True(StoreExtensions.MayFetch(url), $"sent to {url}");
            using var res = await http.GetAsync(url);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } next) { url = new Uri(url, next); continue; }
            Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode} from {url.Host}");
            file = await res.Content.ReadAsByteArrayAsync();
        }
        Assert.NotNull(file);
        var package = Crx3.Verify(file!);
        Assert.Equal(id, package.Id);
    }
}
