namespace StrayCat.Domain.Enums;

public static class CheckoutPaymentMethods
{
    public const string Cash = "Cash";
    public const string Card = "Card";
    public const string QrPromptPay = "QrPromptPay";
    public const string MobileBanking = "MobileBanking";
    public const string EWallets = "EWallets";
    public static readonly IReadOnlyList<string> Online = Array.AsReadOnly(new[] { Card, QrPromptPay, MobileBanking, EWallets });
    public static bool IsKnown(string? code) => code == Cash || Online.Contains(code);
}
