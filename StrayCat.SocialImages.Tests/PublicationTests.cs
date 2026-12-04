using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StrayCat.Application.Services;
using StrayCat.Application.SocialImages;
using StrayCat.Domain.Entities;
using StrayCat.Domain.Enums;
using StrayCat.Infrastructure.Data;
using Xunit;

public class PublicationTests
{
    [Fact]
    public async Task Publication_lifecycle_real_Thai_rendering_and_failures_are_atomic()
    {
        var connection = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION") ?? throw new Exception("Use tests/run_blog_social_images.py");
        Assert.Contains("straycat_og_tests", connection);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        { ["SocialImages:PythonExecutable"] = Environment.GetEnvironmentVariable("OG_TEST_PYTHON") ?? "python3" }).Build();
        var store = new Store();
        var generator = new BlogSocialImages(store, config);
        var options = new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(connection).Options;
        await using var db = new StrayCatDbContext(options, generator);
        await db.Database.EnsureCreatedAsync();
        var blog = new Blog { Title = "ลมหายใจที่ปาย : เมื่อเรารู้จักกัน การเดินทางและความทรงจำที่งดงาม", Content = "text", Author = "HomeStray", PublicationStatus = PublicationStatus.PendingReview };
        db.Blogs.Add(blog); await db.SaveChangesAsync(); Assert.Equal(0, store.Count); Assert.Null(blog.SocialImageUrl);
        blog.IsPublished = true; await db.SaveChangesAsync(); Assert.Equal(1, store.Count); Assert.NotNull(blog.SocialImageUrl);
        Assert.Equal(PublicationStatus.Published, blog.PublicationStatus);
        File.WriteAllBytes("/tmp/straycat-og-thai.png", store.Last!);
        var first = blog.SocialImageUrl;
        blog.Content = "unrelated edit"; await db.SaveChangesAsync(); Assert.Equal(1, store.Count);
        blog.Title = "A changed English title with Thai ภาษาไทย"; await db.SaveChangesAsync(); Assert.Equal(2, store.Count); Assert.NotEqual(first, blog.SocialImageUrl);
        blog.PublisherName = "ผู้เขียน"; await db.SaveChangesAsync(); Assert.Equal(3, store.Count);
        blog.PublishedAt = blog.PublishedAt!.Value.AddDays(1); await db.SaveChangesAsync(); Assert.Equal(4, store.Count);
        var service = new BlogService(db);
        Assert.Equal(blog.SocialImageUrl, (await service.GetBlogByIdAsync(blog.Id))!.SocialImageUrl);
        Assert.Equal(blog.SocialImageUrl, (await service.GetAllBlogsAsync()).Single().SocialImageUrl);
        var storedTitle = blog.Title;
        store.Fail = true; blog.Title = "Must not be saved";
        await Assert.ThrowsAsync<SocialImageException>(() => db.SaveChangesAsync());
        await db.Entry(blog).ReloadAsync(); Assert.Equal(storedTitle, blog.Title);
        store.Fail = false;
        blog.FeaturedImageUrl = "http://127.0.0.1/secret";
        await Assert.ThrowsAsync<SocialImageException>(() => db.SaveChangesAsync());
        await db.Entry(blog).ReloadAsync(); Assert.Null(blog.FeaturedImageUrl);
        blog.IsPublished = false; await db.SaveChangesAsync(); Assert.Null(blog.SocialImageUrl);
        blog.Title = "Draft change"; await db.SaveChangesAsync(); Assert.Null(blog.SocialImageUrl);
    }
    private sealed class Store : ISocialImageStore
    {
        public int Count; public bool Fail; public byte[]? Last;
        public Task<string> PutAsync(string key, byte[] bytes, CancellationToken ct)
        {
            if (Fail) throw new IOException("simulated upload failure");
            Assert.Equal(new byte[] {137,80,78,71,13,10,26,10}, bytes.Take(8).ToArray());
            Count++; Last = bytes; return Task.FromResult("https://cdn.example/" + key);
        }
    }
}
