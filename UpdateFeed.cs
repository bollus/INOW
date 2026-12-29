using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inow;

internal sealed record AppRelease(Version Version, long Size, string Digest)
{
    internal const string Repository = "https://github.com/bollus/INOW";
    internal const string Asset = "INOW-Windows-x64.zip";
    internal string Notes => $"{Repository}/releases/tag/v{Version}";
    internal string Download => $"{Repository}/releases/download/v{Version}/{Asset}";
}

internal sealed class UpdateFeed
{
    internal const string Endpoint = "https://api.github.com/repos/bollus/INOW/releases/latest";
    const int MaxZip = 256 * 1024 * 1024, MaxExe = 384 * 1024 * 1024;
    static readonly HttpClient PublicClient = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = 1024 * 1024 };
    readonly HttpClient http;
    internal UpdateFeed(HttpClient? client = null) => http = client ?? PublicClient;

    static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("INOW/" + SoftwareUpdates.Current);
        return request;
    }

    internal async Task<AppRelease?> LatestAsync(Version current, CancellationToken token)
    {
        using var request = Request(Endpoint);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString();
        if (tag is not {Length: > 1} || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}") throw new InvalidDataException();
        if (version <= current) return null;
        var asset = root.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == AppRelease.Asset);
        string digest = asset.GetProperty("digest").GetString() ?? "";
        if (digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !digest[7..].All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        var release = new AppRelease(version, asset.GetProperty("size").GetInt64(), digest[7..]);
        if (release.Size is <= 0 or > MaxZip || asset.GetProperty("state").GetString() != "uploaded" ||
            asset.GetProperty("browser_download_url").GetString() != release.Download) throw new InvalidDataException();
        return release;
    }

    async Task<HttpResponseMessage> GetPackageAsync(AppRelease release, CancellationToken token)
    {
        string url = release.Download;
        for (int i = 0; i < 4; i++) {
            using var request = Request(url);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.OK) return response;
            using (response) {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { IsAbsoluteUri: true } next ||
                    next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                    next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or
                        "github-releases.githubusercontent.com")) throw new HttpRequestException();
                url = next.AbsoluteUri;
            }
        }
        throw new HttpRequestException();
    }

    // Only the fixed executable is read from the archive. No ZIP paths become local paths.
    internal async Task StageAsync(AppRelease release, string destination, IProgress<int> progress, CancellationToken token)
    {
        using var response = await GetPackageAsync(release, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException();
        using var archive = new FileStream(destination + ".zip", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        int count, last = -1;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0) {
            if (archive.Length + count > release.Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, count);
            await archive.WriteAsync(buffer.AsMemory(0,count), token).ConfigureAwait(false);
            int percent = (int)(archive.Length * 100 / release.Size);
            if (percent != last) progress.Report(last = percent);
        }
        if (archive.Length != release.Size ||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
        var exe = zip.Entries.Single(e => e.FullName == "INOW/INOW.exe");
        if (exe.Length is <= 0 or > MaxExe) throw new InvalidDataException();
        using (var source = exe.Open())
        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true)) {
            while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0) {
                if (target.Length + count > exe.Length) throw new InvalidDataException();
                await target.WriteAsync(buffer.AsMemory(0,count), token).ConfigureAwait(false);
            }
            if (target.Length != exe.Length) throw new InvalidDataException();
        }
        var info = FileVersionInfo.GetVersionInfo(destination);
        if (info.ProductName != "INOW" || info.ProductVersion?.Split('+')[0] != release.Version.ToString())
            throw new InvalidDataException();
    }
}
