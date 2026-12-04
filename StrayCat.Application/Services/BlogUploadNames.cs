namespace StrayCat.Application.Services;

public static class BlogUploadNames
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp", ".gif"];
    public static string Create(int blogId, string original)
    {
        var extension = Path.GetExtension(original).ToLowerInvariant();
        if (!Extensions.Contains(extension)) throw new ArgumentException("A supported image extension is required.");
        return $"{blogId}_{Guid.NewGuid():N}{extension}";
    }
    public static bool IsValid(int blogId, string name) => blogId > 0 &&
        !string.IsNullOrWhiteSpace(name) && name.StartsWith($"{blogId}_", StringComparison.Ordinal) &&
        name.Length == $"{blogId}_".Length + 32 + Path.GetExtension(name).Length &&
        Extensions.Contains(Path.GetExtension(name)) &&
        Guid.TryParseExact(name.Substring($"{blogId}_".Length, 32), "N", out _);
}

public sealed class BlogUploadNotFoundException : Exception { }
