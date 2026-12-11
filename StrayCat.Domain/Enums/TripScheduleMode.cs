namespace StrayCat.Domain.Enums;

// Independent of TripType: both trips and workshops can offer customer-selected dates.
public enum TripScheduleMode
{
    FixedDate = 0,
    ChooseDate = 1
}
