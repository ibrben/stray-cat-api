using Microsoft.AspNetCore.Components.Routing;
using StrayCat.Domain.Enums;
using System.Text.Json.Serialization;

namespace StrayCat.Application.DTOs
{
    public class TripDto
    {
        [JsonPropertyName("tripId")]
        public int TripId { get; set; }
        // Null on update preserves the allowlist; omitted on create defaults to all supported online methods.
        [JsonPropertyName("paymentMethodCodes")]
        public List<string>? PaymentMethodCodes { get; set; }
        
        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;
        
        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;
        
        [JsonPropertyName("maxGuests")]
        public int MaxGuests { get; set; }
        
        [JsonPropertyName("price")]
        public int Price { get; set; }
        
        [JsonPropertyName("imageUrl")]
        public string ImageUrl { get; set; } = string.Empty;
        
        [JsonPropertyName("type")]
        public TripType Type { get; set; } = TripType.Trip;

        [JsonPropertyName("scheduleMode")]
        [JsonConverter(typeof(JsonStringEnumConverter<TripScheduleMode>))]
        public TripScheduleMode? ScheduleMode { get; set; }

        [JsonPropertyName("requiresDateSelection")]
        public bool RequiresDateSelection => ScheduleMode == TripScheduleMode.ChooseDate;

        // Null on input means preserve dates on update; an explicit list replaces the schedule.
        [JsonPropertyName("availableDates")]
        public List<TripDateDto>? AvailableDates { get; set; }
        
        [JsonPropertyName("category")]
        public TripCategory Category { get; set; }
        
        [JsonPropertyName("startDate")]
        public DateTime? StartDate { get; set; }
        
        [JsonPropertyName("endDate")]
        public DateTime? EndDate { get; set; }
        
        [JsonPropertyName("tags")]
        public List<string> Tags { get; set; } = new();
        
        [JsonPropertyName("organizer")]
        public OrganizerDto Organizer { get; set; } = new();
        
        [JsonPropertyName("bookedGuest")]
        public int BookedGuest { get; set; }
        [JsonPropertyName("location")]
        public string Location { get; set; } = string.Empty;
        [JsonPropertyName("currency")]
        public string Currency { get; set; } = "THB";
        
        [JsonPropertyName("highlights")]
        public List<string> Highlights { get; set; } = new();
        
        [JsonPropertyName("isPublished")]
        public bool IsPublished { get; set; } = true;
    }

    public class TripDateDto
    {
        [JsonPropertyName("tripDateId")]
        public int? TripDateId { get; set; }
        [JsonPropertyName("startDate")]
        public DateTime StartDate { get; set; }
        [JsonPropertyName("endDate")]
        public DateTime EndDate { get; set; }
        [JsonPropertyName("isActive")]
        public bool IsActive { get; set; } = true;
        [JsonPropertyName("bookedGuests")]
        public int BookedGuests { get; set; }
        [JsonPropertyName("remainingGuests")]
        public int RemainingGuests { get; set; }
        [JsonPropertyName("isBookable")]
        public bool IsBookable { get; set; }
    }

    public class OrganizerDto
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }
}
