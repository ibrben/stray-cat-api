namespace StrayCat.Domain.Entities;

public interface IBlogSocialImageGenerator
{
    Task GenerateAsync(Blog blog, CancellationToken cancellationToken);
}
