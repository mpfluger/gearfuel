namespace Gearfuel;

/// <summary>
/// Notices you coming back after a while without input, when a mouse or keyboard asleep behind its receiver wakes:
/// the receiver stays plugged in, so Windows says nothing. Checked every second.
/// </summary>
sealed class Comeback
{
    // Longer than a pause in play; wireless mice fall asleep after a minute or more.
    public static readonly TimeSpan Away = TimeSpan.FromMinutes(1);
    // Time for a waking device to reconnect to its receiver before it's asked; a refresh 3 seconds later follows up.
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    bool _away;

    /// <returns>How long to wait before refreshing, as input just resumed after a while away; otherwise null.</returns>
    public TimeSpan? Check(TimeSpan sinceInput)
    {
        if (sinceInput >= Away)
        {
            _away = true;
            return null;
        }
        if (!_away) return null;
        _away = false;
        return sinceInput >= Settle ? TimeSpan.Zero : Settle - sinceInput;
    }
}
