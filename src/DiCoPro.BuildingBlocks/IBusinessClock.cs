namespace DiCoPro.BuildingBlocks;

/// <summary>
/// Provides deterministic separation between UTC audit timestamps and Asia/Manila business calendar dates.
/// </summary>
public interface IBusinessClock
{
    DateTimeOffset UtcNow { get; }
    DateOnly BusinessDate { get; }
}

public sealed class ManilaBusinessClock : IBusinessClock
{
    private static readonly TimeZoneInfo ManilaTimeZone = ResolveManilaTimeZone();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public DateOnly BusinessDate
    {
        get
        {
            var manilaNow = TimeZoneInfo.ConvertTime(UtcNow, ManilaTimeZone);
            return DateOnly.FromDateTime(manilaNow.DateTime);
        }
    }

    private static TimeZoneInfo ResolveManilaTimeZone()
    {
        foreach (var id in new[] { "Asia/Manila", "Singapore Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("Asia/Manila", TimeSpan.FromHours(8), "Philippine Time", "Philippine Time");
    }
}
