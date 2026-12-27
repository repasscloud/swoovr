/// <summary>
/// The current time at PostgreSQL's precision (microseconds). A Linux clock is finer than that, so a raw
/// <see cref="DateTimeOffset.UtcNow"/> saved to the database reads back slightly different and an equality check fails
/// there while passing on macOS (D560). Database checks take their "now" from here.
/// </summary>
static class PgClock
{
    public static DateTimeOffset UtcNow
    {
        get { var now = DateTimeOffset.UtcNow; return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)); }
    }
}
