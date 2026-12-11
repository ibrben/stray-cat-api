using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StrayCat.API.Controllers;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Application.SocialImages;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;
using Xunit;

public class UploadOrderTests
{
    [Fact]
    public async Task Published_cover_replacement_is_deferred_until_uploaded_and_confirmation_commits_OG()
    {
        await using var f = await Fixture.Create();
        var request = new BlogPresignedUrlRequestDto { BlogId = f.Blog.Id, FileName = "cover.png", IsFeaturedImage = true };
        var upload = Assert.IsType<PresignedUrlResponseDto>(Assert.IsType<OkObjectResult>(await f.Controller.GetPresignedUrl(request)).Value);
        Assert.Equal("https://cdn.example/old.png", f.Blog.FeaturedImageUrl);
        Assert.Equal(1, f.Generator.Calls);
        f.Storage.Exists = true;
        var confirmation = new BlogConfirmUploadDto { BlogId = f.Blog.Id, FileName = upload.FileName, IsFeaturedImage = true };
        Assert.IsType<OkObjectResult>(await f.Controller.ConfirmUpload(confirmation));
        Assert.Equal(upload.ImageUrl, f.Blog.FeaturedImageUrl);
        Assert.Equal(2, f.Generator.Calls);
        Assert.Equal("https://cdn.example/og-2.png", f.Blog.SocialImageUrl);
        Assert.Equal("blog-images/" + upload.FileName, f.Storage.LastVerified);
        Assert.IsType<OkObjectResult>(await f.Controller.ConfirmUpload(confirmation));
        Assert.Equal(2, f.Generator.Calls);
        Assert.Equal(1, await f.Db.BlogImages.CountAsync(x => x.BlogId == f.Blog.Id));
    }

    [Fact]
    public async Task Confirmation_before_upload_returns_409_and_does_not_change_cover_or_OG()
    {
        await using var f = await Fixture.Create();
        var result = Assert.IsType<ObjectResult>(await f.Controller.ConfirmUpload(new()
        { BlogId = f.Blog.Id, FileName = BlogUploadNames.Create(f.Blog.Id, "new.png"), IsFeaturedImage = true }));
        Assert.Equal(409, result.StatusCode);
        Assert.Equal("upload_not_found", Assert.IsType<ProblemDetails>(result.Value).Title);
        Assert.Equal("https://cdn.example/old.png", f.Blog.FeaturedImageUrl);
        Assert.Equal("https://cdn.example/og-1.png", f.Blog.SocialImageUrl);
        Assert.Equal(0, await f.Db.BlogImages.CountAsync(x => x.BlogId == f.Blog.Id));
    }

    [Fact]
    public async Task Generation_failure_is_explicit_preserves_stored_cover_and_OG_and_can_retry()
    {
        await using var f = await Fixture.Create();
        f.Storage.Exists = true; f.Generator.Fail = true;
        var request = new BlogConfirmUploadDto { BlogId = f.Blog.Id,
            FileName = BlogUploadNames.Create(f.Blog.Id, "new.png"), IsFeaturedImage = true };
        var result = Assert.IsType<ObjectResult>(await f.Controller.ConfirmUpload(request));
        Assert.Equal(503, result.StatusCode);
        Assert.Equal("social_image_generation_failed", Assert.IsType<ProblemDetails>(result.Value).Title);
        await f.Db.Entry(f.Blog).ReloadAsync();
        Assert.Equal("https://cdn.example/old.png", f.Blog.FeaturedImageUrl);
        Assert.Equal("https://cdn.example/og-1.png", f.Blog.SocialImageUrl);
        Assert.Equal(0, await f.Db.BlogImages.CountAsync(x => x.BlogId == f.Blog.Id));
        f.Generator.Fail = false;
        Assert.IsType<OkObjectResult>(await f.Controller.ConfirmUpload(request));
    }

    [Fact]
    public async Task Current_editor_presigning_without_blogId_remains_compatible_and_is_versioned()
    {
        var storage = new Storage();
        var config = Configuration();
        var controller = new BlogsController(null!, storage, config);
        var first = Assert.IsType<PresignedUrlResponseDto>(Assert.IsType<OkObjectResult>(await controller.GetPresignedUrl(new() { FileName = "cover.png" })).Value);
        var second = Assert.IsType<PresignedUrlResponseDto>(Assert.IsType<OkObjectResult>(await controller.GetPresignedUrl(new() { FileName = "cover.png" })).Value);
        Assert.NotEqual(first.ImageUrl, second.ImageUrl);
        Assert.Contains("/blog-images/tmp/", first.ImageUrl);
        Assert.Equal(3600, first.ExpiresIn);
        Assert.StartsWith("https://upload.example/", first.PresignedUrl);
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        { ["CloudflareR2:CdnUrl"] = "https://cdn.example" }).Build();
    private sealed class Fixture : IAsyncDisposable
    {
        public StrayCatDbContext Db = null!;
        public Blog Blog = null!;
        public Storage Storage = new();
        public Generator Generator = new();
        public BlogImagesController Controller = null!;
        public static async Task<Fixture> Create()
        {
            var f = new Fixture();
            var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use tests/run_blog_social_images.py");
            Assert.Contains("straycat_og_tests", connection);
            f.Db = new(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options, f.Generator);
            await f.Db.Database.EnsureCreatedAsync();
            f.Blog = new() { Title = "Published", Author = "HomeStray", Content = "body", IsPublished = true, FeaturedImageUrl = "https://cdn.example/old.png" };
            f.Db.Blogs.Add(f.Blog); await f.Db.SaveChangesAsync();
            f.Controller = new(new BlogImageService(f.Db, f.Storage), f.Storage, Configuration());
            return f;
        }
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
    private sealed class Generator : IBlogSocialImageGenerator
    {
        public int Calls; public bool Fail;
        public Task GenerateAsync(Blog b, CancellationToken ct)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b.FeaturedImageUrl ?? "")));
            if (b.SocialImageHash == hash) return Task.CompletedTask;
            if (Fail) throw new SocialImageException(new IOException("simulated renderer/upload failure"));
            Calls++; b.SocialImageHash = hash; b.SocialImageUrl = $"https://cdn.example/og-{Calls}.png";
            return Task.CompletedTask;
        }
    }
    private sealed class Storage : IStorageService
    {
        public bool Exists; public string? LastVerified;
        public Task<bool> FileExistsAsync(string name, string folder, CancellationToken ct = default)
        { LastVerified = folder + "/" + name; return Task.FromResult(Exists); }
        public Task<bool> DeleteFileAsync(string url) => Task.FromResult(true);
        public Task<string> GeneratePresignedUrlAsync(string name, string folder = "trip-images", TimeSpan? expiry = null) => Task.FromResult("https://upload.example/" + folder + "/" + name);
    }
}
