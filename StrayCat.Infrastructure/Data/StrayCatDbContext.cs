using Microsoft.EntityFrameworkCore;
using StrayCat.Domain.Entities;

namespace StrayCat.Infrastructure.Data
{
    public class StrayCatDbContext : DbContext
    {
        private readonly IBlogSocialImageGenerator? socialImages;
        public StrayCatDbContext(DbContextOptions<StrayCatDbContext> options, IBlogSocialImageGenerator? socialImages = null) : base(options)
        {
            this.socialImages = socialImages;
        }

        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            foreach (var entry in ChangeTracker.Entries<Blog>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToArray())
            {
                var blog = entry.Entity;
                if (!blog.IsPublished)
                {
                    blog.SocialImageUrl = null;
                    blog.SocialImageHash = null;
                    continue;
                }
                blog.PublicationStatus = StrayCat.Domain.Enums.PublicationStatus.Published;
                blog.PublishedAt ??= DateTime.UtcNow;
                if (socialImages is null) throw new InvalidOperationException("Blog social image generator is not configured.");
                await socialImages.GenerateAsync(blog, cancellationToken);
            }
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            if (ChangeTracker.Entries<Blog>().Any(e => e.State is EntityState.Added or EntityState.Modified))
                throw new NotSupportedException("Use SaveChangesAsync for blog writes so publication images are generated before saving.");
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public DbSet<Trip> Trips { get; set; }
        public DbSet<TripDate> TripDates { get; set; }
        public DbSet<TripTag> TripTags { get; set; }
        public DbSet<Organizer> Organizers { get; set; }
        public DbSet<Booking> Bookings { get; set; }
        public DbSet<TripImage> TripImages { get; set; }
        public DbSet<Highlight> Highlights { get; set; }
        public DbSet<Blog> Blogs { get; set; }
        public DbSet<BlogImage> BlogImages { get; set; }
        public DbSet<BlogWritingInvitation> BlogWritingInvitations { get; set; }
        public DbSet<OAuthTransaction> OAuthTransactions { get; set; }
        public DbSet<Promotion> Promotions { get; set; }
        public DbSet<PaymentMethodDefinition> PaymentMethods { get; set; }
        public DbSet<TripPromotion> TripPromotions { get; set; }
        public DbSet<TripPaymentMethod> TripPaymentMethods { get; set; }
        public DbSet<PromotionPaymentMethod> PromotionPaymentMethods { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            PromotionModelConfiguration.Configure(modelBuilder);

            modelBuilder.Entity<Trip>(entity =>
            {
                entity.ToTable("trips");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
                entity.Property(e => e.Description).HasMaxLength(1000);
                entity.Property(e => e.Location).HasMaxLength(200);
                entity.Property(e => e.Duration).HasMaxLength(50);
                entity.Property(e => e.Currency).HasMaxLength(3);
                entity.Property(e => e.Type).HasConversion<int>();
                entity.Property(e => e.ScheduleMode).HasConversion<int>().HasDefaultValue(StrayCat.Domain.Enums.TripScheduleMode.FixedDate);
                entity.Property(e => e.ImageUrl).HasMaxLength(500);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Organizer
                entity.HasOne(t => t.Organizer)
                      .WithMany(o => o.Trips)
                      .HasForeignKey(t => t.OrganizerId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<TripDate>(entity =>
            {
                entity.ToTable("trip_dates");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Trip
                entity.HasOne(td => td.Trip)
                      .WithMany(t => t.TripDates)
                      .HasForeignKey(td => td.TripId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<TripTag>(entity =>
            {
                entity.ToTable("trip_tags");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Trip
                entity.HasOne(tt => tt.Trip)
                      .WithMany(t => t.TripTags)
                      .HasForeignKey(tt => tt.TripId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<Organizer>(entity =>
            {
                entity.ToTable("organizers");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
                entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
                entity.Property(e => e.PasswordHash).IsRequired().HasMaxLength(255);
                entity.Property(e => e.AcceptCash).HasDefaultValue(false);
                entity.Property(e => e.AvatarInitial).HasMaxLength(10);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            });
            
            modelBuilder.Entity<Booking>(entity =>
            {
                entity.ToTable("bookings");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.CustomerName).IsRequired().HasMaxLength(200);
                entity.Property(e => e.CustomerPhoneNo).HasMaxLength(20);
                entity.Property(e => e.CustomerEmail).IsRequired().HasMaxLength(255);
                entity.Property(e => e.Notes).HasMaxLength(1000);
                entity.Property(e => e.Status).IsRequired().HasMaxLength(50);
                entity.Property(e => e.ReferenceCode).IsRequired().HasMaxLength(7).IsFixedLength();
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.IdCard).HasMaxLength(20);
                entity.Property(e => e.PaymentConfirmationId).HasMaxLength(100);
                entity.Property(e => e.PaymentMethod).HasMaxLength(20);
                entity.Property(e => e.AdditionalPaymentConfirmationId).HasMaxLength(100);
                entity.Property(e => e.CancellationReason).HasMaxLength(50);
                entity.Property(e => e.LatePaymentConfirmationId).HasMaxLength(100);
                entity.HasIndex(e => new { e.PaymentDueAt, e.Id })
                      .HasFilter("\"Status\" = 'Waiting for Payment' AND \"PaymentDueAt\" IS NOT NULL");

                
                entity.HasOne(b => b.TripDate).WithMany().HasForeignKey(b => b.TripDateId)
                      .OnDelete(DeleteBehavior.Restrict);

                // Add unique constraint for ReferenceCode
                entity.HasIndex(e => e.ReferenceCode).IsUnique();
                
                // Configure relationship with Trip
                entity.HasOne(b => b.Trip)
                      .WithMany(t => t.Bookings)
                      .HasForeignKey(b => b.TripId)
                      .OnDelete(DeleteBehavior.Restrict);
            });
            
            modelBuilder.Entity<TripImage>(entity =>
            {
                entity.ToTable("trip_images");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.ImageUrl).IsRequired().HasMaxLength(500);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Trip
                entity.HasOne(ti => ti.Trip)
                      .WithMany(t => t.TripImages)
                      .HasForeignKey(ti => ti.TripId)
                      .OnDelete(DeleteBehavior.Cascade);
            });
            
            modelBuilder.Entity<Highlight>(entity =>
            {
                entity.ToTable("highlights");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Item).IsRequired().HasMaxLength(500);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Trip
                entity.HasOne(h => h.Trip)
                      .WithMany(t => t.Highlights)
                      .HasForeignKey(h => h.TripId)
                      .OnDelete(DeleteBehavior.Cascade);
            });
            
            modelBuilder.Entity<Blog>(entity =>
            {
                entity.ToTable("blogs");
                entity.Property(e => e.SocialImageUrl).HasMaxLength(2048);
                entity.Property(e => e.SocialImageHash).HasMaxLength(64).IsConcurrencyToken();
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
                entity.Property(e => e.Content).IsRequired();
                entity.Property(e => e.Author).IsRequired().HasMaxLength(200);
                entity.Property(e => e.FeaturedImageUrl).HasMaxLength(500);
                entity.Property(e => e.Slug).HasMaxLength(200);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // New fields for guest blog writing
                entity.Property(e => e.PublisherName).HasMaxLength(120);
                entity.Property(e => e.SourceInviteId).HasMaxLength(50);
                entity.Property(e => e.Excerpt).HasMaxLength(500);
                entity.Property(e => e.Category).HasMaxLength(100);
                entity.Property(e => e.PublicationStatus).HasConversion<int>();
                
                // Add unique constraint for Slug
                entity.HasIndex(e => e.Slug).IsUnique();
                
                // Configure relationship with Trip (optional)
                entity.HasOne(b => b.Trip)
                      .WithMany(t => t.Blogs)
                      .HasForeignKey(b => b.TripId)
                      .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<BlogImage>(entity =>
            {
                entity.ToTable("blog_images");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.ImageUrl).IsRequired().HasMaxLength(500);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                entity.Property(e => e.UpdatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Configure relationship with Blog
                entity.HasOne(bi => bi.Blog)
                      .WithMany(b => b.BlogImages)
                      .HasForeignKey(bi => bi.BlogId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<BlogWritingInvitation>(entity =>
            {
                entity.ToTable("blog_writing_invitations");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).HasMaxLength(50).ValueGeneratedOnAdd();
                entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(255);
                entity.Property(e => e.ExpiresAt).IsRequired();
                entity.Property(e => e.MaxSubmissions).IsRequired();
                entity.Property(e => e.SubmissionCount).IsRequired().HasDefaultValue(0);
                entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
                
                // Add unique constraint for TokenHash
                entity.HasIndex(e => e.TokenHash).IsUnique();
                
                // Configure relationship with Organizer
                entity.HasOne(bwi => bwi.Owner)
                      .WithMany(o => o.BlogWritingInvitations)
                      .HasForeignKey(bwi => bwi.OwnerUserId)
                      .OnDelete(DeleteBehavior.Cascade);
                
                // Configure relationship with Trip (optional)
                entity.HasOne(bwi => bwi.Trip)
                      .WithMany(t => t.BlogWritingInvitations)
                      .HasForeignKey(bwi => bwi.TripId)
                      .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<OAuthTransaction>(entity =>
            {
                entity.ToTable("oauth_transactions");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Provider).IsRequired().HasMaxLength(20);
                entity.Property(e => e.ProviderStateHash).IsRequired().HasMaxLength(64);
                entity.Property(e => e.ProviderCodeVerifier).IsRequired().HasMaxLength(128);
                entity.Property(e => e.NonceHash).IsRequired().HasMaxLength(64);
                entity.Property(e => e.FrontendState).IsRequired().HasMaxLength(128);
                entity.Property(e => e.HandoffChallenge).IsRequired().HasMaxLength(43);
                entity.Property(e => e.HandoffCodeHash).HasMaxLength(64);
                entity.HasIndex(e => e.ProviderStateHash).IsUnique();
                entity.HasIndex(e => e.HandoffCodeHash).IsUnique();
                entity.HasIndex(e => e.ExpiresAt);
            });
        }
    }
}
