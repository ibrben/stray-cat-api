namespace StrayCat.Application.DTOs;

// Unknown includes mismatched identities, unsupported states and incomplete provider responses.
// A failed paid check alone is never evidence that a booking is unpaid.
public enum PaymentVerification { Unknown, Unpaid, Paid }
