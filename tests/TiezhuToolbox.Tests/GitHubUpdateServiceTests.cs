using System.Net;
using Xunit;

namespace TiezhuToolbox.Tests;

public sealed class GitHubUpdateServiceTests
{
    [Fact]
    public async Task Fork_without_a_stable_release_returns_no_update()
    {
        using var client = new HttpClient(new ReleaseHandler(HttpStatusCode.NotFound));

        Assert.Null(await GitHubUpdateService.GetLatestReleaseAsync(client));
    }

    [Fact]
    public async Task Fork_release_selects_the_windows_x64_zip()
    {
        const string url = "https://github.com/hsj1992/TiezhuToolboxPRO/releases/download/v1.1.1/TiezhuToolboxPRO-v1.1.1-win-x64.zip";
        using var client = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, $$"""
            {
              "tag_name": "v1.1.1",
              "html_url": "https://github.com/hsj1992/TiezhuToolboxPRO/releases/tag/v1.1.1",
              "assets": [
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.invalid/checksums" },
                { "name": "TiezhuToolboxPRO-v1.1.1-win-x64.zip", "browser_download_url": "{{url}}" }
              ]
            }
            """));

        var release = Assert.IsType<GitHubReleaseInfo>(await GitHubUpdateService.GetLatestReleaseAsync(client));
        Assert.Equal(new Version(1, 1, 1, 0), release.Version);
        Assert.Equal(url, release.DownloadUrl);
    }

    private sealed class ReleaseHandler(HttpStatusCode status, string json = "") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/hsj1992/TiezhuToolboxPRO/releases/latest", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }
}
