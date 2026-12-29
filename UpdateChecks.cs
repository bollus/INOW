using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inow;

// Synthetic Release API and package responses. Self-checks never contact GitHub.
internal sealed class ReleaseFixture : HttpMessageHandler
{
    internal Version Version = new(SoftwareUpdates.Current.Major, SoftwareUpdates.Current.Minor + 1, 0);
    internal int? Size;
    internal bool Offline, Preview, BadUrl, BadDigest, Redirect, RateLimited;
    internal byte[] Data = [1,2,3,4];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Offline) throw new HttpRequestException();
        var release = new AppRelease(Version,Data.Length,Convert.ToHexString(SHA256.HashData(Data)));
        if (request.RequestUri!.AbsoluteUri == UpdateFeed.Endpoint) {
            if (RateLimited) {
                var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
                limited.Headers.Add("X-RateLimit-Remaining", "0");
                return Task.FromResult(limited);
            }
            var result = new {
                draft = false, prerelease = Preview, tag_name = "v" + Version,
                assets = new[] { new {
                    name = AppRelease.Asset, state = "uploaded", size = Size ?? Data.Length,
                    browser_download_url = BadUrl ? "https://example.com/file" : release.Download,
                    digest = "sha256:" + (BadDigest ? new string('0',64) : release.Digest)
                } }
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(result))
            });
        }
        if (request.RequestUri.AbsoluteUri == AppRelease.Repository + "/releases/latest")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) {
                Headers = { Location = new Uri(BadUrl ? "https://example.com/releases/tag/v9.9.9" : release.Notes) }
            });
        if (request.RequestUri.AbsoluteUri == release.Download + ".sha256")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(release.Digest + "  " + (BadDigest ? "wrong.zip" : AppRelease.Asset) + "\n")
            });
        if (request.RequestUri.AbsoluteUri != release.Download || RateLimited && request.Method != HttpMethod.Head)
            throw new InvalidOperationException();
        return Task.FromResult(Redirect
            ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.com/file") } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) });
    }

    internal static async Task Check()
    {
        var fixture = new ReleaseFixture();
        using var client = new HttpClient(fixture);
        var feed = new UpdateFeed(client);
        var token = CancellationToken.None;
        var current = SoftwareUpdates.Current;
        var release = await feed.LatestAsync(current,token) ?? throw new InvalidOperationException();
        if (await feed.LatestAsync(fixture.Version,token) != null ||
            await feed.LatestAsync(new Version(fixture.Version.Major + 1,0,0),token) != null)
            throw new InvalidOperationException("Update would downgrade an installation");
        fixture.Preview = true;
        if (await feed.LatestAsync(current,token) != null) throw new InvalidOperationException("Preview accepted");
        fixture.Preview = false;
        fixture.BadUrl = true;
        try {
            await feed.LatestAsync(current,token);
            throw new InvalidOperationException("Foreign asset accepted");
        } catch (InvalidDataException) { }
        fixture.BadUrl = false;
        fixture.RateLimited = true;
        if (await feed.LatestAsync(current,token) != release || await feed.LatestAsync(release.Version,token) != null)
            throw new InvalidOperationException("Release page disagrees with API");
        fixture.BadUrl = true;
        try {
            await feed.LatestAsync(current,token);
            throw new InvalidOperationException("Foreign release page accepted");
        } catch (InvalidDataException) { }
        fixture.BadUrl = false;
        fixture.BadDigest = true;
        try {
            await feed.LatestAsync(current,token);
            throw new InvalidOperationException("Checksum for another package accepted");
        } catch (InvalidDataException) { }
        fixture.RateLimited = fixture.BadDigest = false;
        string stage = Path.Combine(Path.GetTempPath(), "INOW-check-" + Guid.NewGuid().ToString("N"));
        var progress = new Progress<int>();
        try {
            fixture.Redirect = true;
            try {
                await feed.StageAsync(release,stage,progress,token);
                throw new InvalidOperationException("Foreign redirect accepted");
            } catch (HttpRequestException) { }
            fixture.Redirect = false;
            fixture.BadDigest = true;
            var corrupt = (await feed.LatestAsync(current,token))!;
            // A valid empty ZIP would fail on the entry check instead of the hash check.
            fixture.Data = [0x50,0x4b,0x05,0x06,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0];
            corrupt = corrupt with { Size = fixture.Data.Length };
            try {
                await feed.StageAsync(corrupt,stage,progress,token);
                throw new InvalidOperationException("Digest mismatch ignored");
            } catch (InvalidDataException) { }
            if (File.Exists(stage) || File.Exists(stage+".zip")) throw new IOException("Staging files left behind");
        } finally { UpdateHandoff.Remove(stage); UpdateHandoff.Remove(stage + ".zip"); }
    }
}
