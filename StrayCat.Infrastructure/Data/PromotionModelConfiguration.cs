using Microsoft.EntityFrameworkCore;
using StrayCat.Domain.Entities;
using StrayCat.Domain.Enums;

namespace StrayCat.Infrastructure.Data;

internal static class PromotionModelConfiguration
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<PaymentMethodDefinition>(e =>
        {
            e.ToTable("payment_methods");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasData(new PaymentMethodDefinition { Code = CheckoutPaymentMethods.Cash, Name = "Cash" },
                new PaymentMethodDefinition { Code = CheckoutPaymentMethods.Card, Name = "Card", IsOnline = true },
                new PaymentMethodDefinition { Code = CheckoutPaymentMethods.QrPromptPay, Name = "PromptPay QR", IsOnline = true },
                new PaymentMethodDefinition { Code = CheckoutPaymentMethods.MobileBanking, Name = "Bank payment (mobile banking)", IsOnline = true },
                new PaymentMethodDefinition { Code = CheckoutPaymentMethods.EWallets, Name = "E-wallets", IsOnline = true });
        });
        model.Entity<Promotion>(e =>
        {
            e.ToTable("promotions", t =>
            {
                t.HasCheckConstraint("CK_promotions_discount", "\"DiscountValue\" > 0 AND (\"DiscountType\" = 'FixedAmount' OR (\"DiscountType\" = 'Percentage' AND \"DiscountValue\" <= 100))");
                t.HasCheckConstraint("CK_promotions_limits", "\"MinimumSubtotal\" >= 0 AND (\"MaximumDiscountAmount\" IS NULL OR (\"DiscountType\" = 'Percentage' AND \"MaximumDiscountAmount\" > 0))");
                t.HasCheckConstraint("CK_promotions_window", "\"EndsAt\" IS NULL OR \"EndsAt\" > \"StartsAt\"");
                t.HasCheckConstraint("CK_promotions_currency", "\"CurrencyCode\" = 'THB'");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.DiscountType).HasMaxLength(20).IsRequired();
            e.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
            e.Property(x => x.DiscountValue).HasPrecision(18, 2);
            e.Property(x => x.MinimumSubtotal).HasPrecision(18, 2);
            e.Property(x => x.MaximumDiscountAmount).HasPrecision(18, 2);
            e.HasIndex(x => new { x.OrganizerId, x.IsActive });
            e.HasOne<Organizer>().WithMany().HasForeignKey(x => x.OrganizerId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TripPromotion>(e =>
        {
            e.ToTable("trip_promotions");
            e.HasKey(x => new { x.TripId, x.PromotionId });
            e.HasIndex(x => x.PromotionId);
            e.HasOne<Trip>().WithMany().HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Promotion>().WithMany(x => x.Trips).HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<PromotionPaymentMethod>(e =>
        {
            e.ToTable("promotion_payment_methods");
            e.HasKey(x => new { x.PromotionId, x.PaymentMethodCode });
            e.Property(x => x.PaymentMethodCode).HasMaxLength(32);
            e.HasOne<Promotion>().WithMany(x => x.PaymentMethods).HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentMethodDefinition>().WithMany().HasForeignKey(x => x.PaymentMethodCode).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TripPaymentMethod>(e =>
        {
            e.ToTable("trip_payment_methods");
            e.HasKey(x => new { x.TripId, x.PaymentMethodCode });
            e.Property(x => x.PaymentMethodCode).HasMaxLength(32);
            e.HasOne<Trip>().WithMany(x => x.PaymentMethods).HasForeignKey(x => x.TripId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentMethodDefinition>().WithMany().HasForeignKey(x => x.PaymentMethodCode).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Booking>(e =>
        {
            e.Property(x => x.PromotionName).HasMaxLength(200);
            e.Property(x => x.PromotionDiscountType).HasMaxLength(20);
            e.Property(x => x.PromotionDiscountValue).HasPrecision(18, 2);
            e.Property(x => x.PromotionMinimumSubtotal).HasPrecision(18, 2);
            e.Property(x => x.PromotionMaximumDiscountAmount).HasPrecision(18, 2);
            e.Property(x => x.DiscountAmount).HasPrecision(18, 2).HasDefaultValue(0m);
            e.Property(x => x.UnitPrice).HasPrecision(18, 2);
            e.Property(x => x.CurrencyCode).HasMaxLength(3);
            e.Property(x => x.CheckoutPaymentMethodCode).HasMaxLength(32);
            e.HasOne<Promotion>().WithMany().HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentMethodDefinition>().WithMany().HasForeignKey(x => x.CheckoutPaymentMethodCode).OnDelete(DeleteBehavior.Restrict);
            e.ToTable("bookings", t =>
            {
                t.HasCheckConstraint("CK_bookings_promotion", "(\"PromotionId\" IS NULL AND \"DiscountAmount\" = 0 AND \"PromotionName\" IS NULL AND \"PromotionDiscountType\" IS NULL AND \"PromotionDiscountValue\" IS NULL AND \"PromotionMinimumSubtotal\" IS NULL AND \"PromotionMaximumDiscountAmount\" IS NULL) OR (\"PromotionId\" IS NOT NULL AND \"PromotionName\" IS NOT NULL AND \"PromotionDiscountType\" IS NOT NULL AND \"PromotionDiscountValue\" IS NOT NULL AND \"PromotionMinimumSubtotal\" IS NOT NULL AND \"UnitPrice\" IS NOT NULL AND \"CurrencyCode\" IS NOT NULL AND \"CurrencyCode\" = 'THB' AND \"CheckoutPaymentMethodCode\" IS NOT NULL AND \"DiscountAmount\" > 0 AND \"DiscountAmount\" <= \"TotalPrice\" AND \"GrandTotal\" > 0 AND \"TotalPrice\" = \"UnitPrice\" * \"GuestCount\" AND \"GrandTotal\" = \"TotalPrice\" - \"DiscountAmount\" + \"ServiceFee\")");
            });
        });
    }
}
