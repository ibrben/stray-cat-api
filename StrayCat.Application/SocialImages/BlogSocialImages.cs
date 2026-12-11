using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using StrayCat.Domain.Entities;

namespace StrayCat.Application.SocialImages;

public sealed class SocialImageException : Exception
{
    public SocialImageException(Exception inner) : base("Blog publication was not saved because its social image could not be generated or uploaded. Check the configured cover host, renderer and storage, then retry.", inner) { }
}

public interface ISocialImageStore
{
    Task<string> PutAsync(string key, byte[] png, CancellationToken ct);
}

public sealed class R2SocialImageStore(IConfiguration configuration) : ISocialImageStore
{
    public async Task<string> PutAsync(string key, byte[] png, CancellationToken ct)
    {
        var section = configuration.GetSection("CloudflareR2");
        var cdn = section["CdnUrl"] ?? section["BaseUrl"];
        if (!Uri.TryCreate(cdn, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo != "" || uri.Query != "")
            throw new InvalidOperationException("Configure a public HTTPS CloudflareR2:CdnUrl.");
        using var client = new AmazonS3Client(section["AccessKeyId"], section["SecretAccessKey"], new AmazonS3Config
        { ServiceURL = section["ServiceUrl"], ForcePathStyle = true, AuthenticationRegion = "auto" });
        using var data = new MemoryStream(png);
        var response = await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = section["BucketName"], Key = key, InputStream = data, ContentType = "image/png",
            Headers = { CacheControl = "public,max-age=31536000,immutable" }
        }, ct);
        if (response.HttpStatusCode != HttpStatusCode.OK) throw new IOException("R2 upload failed.");
        return cdn!.TrimEnd('/') + "/" + key;
    }
}

public sealed class BlogSocialImages(ISocialImageStore store, IConfiguration configuration) : IBlogSocialImageGenerator
{
    public async Task GenerateAsync(Blog blog, CancellationToken cancellationToken)
    {
        var publisher = string.IsNullOrWhiteSpace(blog.PublisherName) ? blog.Author : blog.PublisherName;
        var date = (blog.PublishedAt ?? blog.CreatedAt).ToUniversalTime().ToString("MMM dd, yyyy", CultureInfo.InvariantCulture);
        var root = Path.Combine(AppContext.BaseDirectory, "SocialImages");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var renderer = Path.Combine(root, "render.py");
            var templateHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(renderer, cancellationToken)));
            var fontHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, "assets", "NotoSansThai.ttf"), cancellationToken)));
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { version = templateHash, fontHash, title = blog.Title, cover = blog.FeaturedImageUrl, publisher, date })));
            if (blog.SocialImageHash == hash && blog.SocialImageUrl is not null) return;
            byte[]? cover = null;
            if (!string.IsNullOrWhiteSpace(blog.FeaturedImageUrl)) cover = await FetchCover(blog.FeaturedImageUrl, deadline.Token);
            var start = new ProcessStartInfo(configuration["SocialImages:PythonExecutable"] ?? "python3")
            { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add(renderer);
            using var process = Process.Start(start) ?? throw new IOException("Renderer did not start.");
            using var kill = deadline.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
            using var output = new MemoryStream();
            var drain = process.StandardOutput.BaseStream.CopyToAsync(output, deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new
            { title = blog.Title, publisher, date, cover = cover is null ? null : Convert.ToBase64String(cover) }));
            process.StandardInput.Close();
            await Task.WhenAll(drain, process.WaitForExitAsync(deadline.Token), errors);
            if (process.ExitCode != 0 || output.Length < 8 || output.Length > 10 * 1024 * 1024) throw new IOException("Social image rendering failed.");
            var url = await store.PutAsync("blog-social/" + hash.ToLowerInvariant() + ".png", output.ToArray(), deadline.Token);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var publicUrl) || publicUrl.Scheme != "https" || publicUrl.Query != "" || publicUrl.UserInfo != "")
                throw new IOException("Storage did not return a public HTTPS URL.");
            blog.SocialImageUrl = url;
            blog.SocialImageHash = hash;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        { throw new SocialImageException(ex); }
    }

    private async Task<byte[]> FetchCover(string cover, CancellationToken ct)
    {
        var hosts = configuration.GetSection("SocialImages:AllowedCoverHosts").Get<string[]>() ?? [];
        var cdn = configuration["CloudflareR2:CdnUrl"] ?? configuration["CloudflareR2:BaseUrl"];
        if (Uri.TryCreate(cdn, UriKind.Absolute, out var cdnUri)) hosts = [.. hosts, cdnUri.IdnHost];
        if (!Uri.TryCreate(cover, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            !hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase) || IPAddress.TryParse(uri.Host, out _))
            throw new IOException("Cover must be on an approved public HTTPS storage host.");
        var addresses = await Dns.GetHostAddressesAsync(uri.IdnHost, ct);
        if (addresses.Length == 0 || addresses.Any(IsPrivate)) throw new IOException("Cover host resolved to a non-public address.");
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        // Pin validated DNS results to prevent DNS rebinding between validation and connection.
        handler.ConnectCallback = async (context, token) =>
        {
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            try { await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token); return new System.Net.Sockets.NetworkStream(socket, true); }
            catch { socket.Dispose(); throw; }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > 8 * 1024 * 1024 ||
            response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png" or "image/webp"))
            throw new IOException("Cover response is not a supported bounded image.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (bytes.Length + read > 8 * 1024 * 1024) throw new IOException("Cover exceeds the byte limit.");
            bytes.Write(buffer, 0, read);
        }
        return bytes.ToArray();
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal || (address.GetAddressBytes()[0] & 0xfe) == 0xfc || address.Equals(IPAddress.IPv6Any);
        var b = address.GetAddressBytes();
        return b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254 ||
            b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127;
    }
}
