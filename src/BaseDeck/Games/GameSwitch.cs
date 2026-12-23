namespace BaseDeck.Games;

/// <summary>How patient the switching is.</summary>
/// <param name="Settle">In front for this long before a game counts, so passing it with Alt+Tab does nothing.</param>
/// <param name="Closed">After it closed: launchers and updaters close one program and open the next.</param>
/// <param name="Away">With another program in front while the game still runs.</param>
/// <param name="Check">How often to see whether a game that isn't in front still runs.</param>
internal sealed record GameTimes(TimeSpan Settle, TimeSpan Closed, TimeSpan Away, TimeSpan Check)
{
    public static readonly GameTimes Default = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2));
}

/// <summary>
/// Decides which game is being played. A game counts once it is in front, and goes on counting while another program is
/// in front for less than five minutes: looking something up or answering a message isn't the end of the game. Closing it is.
/// BaseDeck's own windows don't count as another program, so its sound can be adjusted for as long as that takes.
/// </summary>
internal sealed class GameSwitch(GameTimes times)
{
    private GameProfile? _next;
    private DateTime _nextSince;
    private DateTime? _awaySince, _closedSince;
    private int _blank;

    /// <summary>The game that is being played.</summary>
    public GameProfile? Active { get; private set; }
    /// <summary>The program that shows it.</summary>
    public RunningProgram? Program { get; private set; }
    /// <summary>Its profile was paused by the user, until the game is over.</summary>
    public bool Paused { get; set; }
    public GameProfile? Playing => Paused ? null : Active;

    /// <param name="front">What is in front; null when that can't be told.</param>
    /// <returns>When to look again, even if nothing else happens. Null: not before another window comes to the front.</returns>
    public TimeSpan? Step(DateTime now, RunningProgram? front, Func<RunningProgram, bool> running, IReadOnlyList<GameProfile> games)
    {
        if (Active is { } a && (!a.On || !games.Contains(a))) End();
        _blank = front == null ? _blank + 1 : 0;
        if (front is { Own: false } && GameMatch.Find(games, front) is { } game)
        {
            if (game != Active)
            {
                if (_next != game) { _next = game; _nextSince = now; }
                var left = _nextSince + times.Settle - now;
                if (left > TimeSpan.Zero) return left;
                End();
                Active = game;
            }
            Program = front;
            _next = null;
            _awaySince = _closedSince = null;
            return null; // in front, so it runs; when that changes, Windows says so
        }
        _next = null;
        // Between two windows nothing is in front, and a Store app's frame can come before the app. Not for ever, though: the lock screen is like that too.
        TimeSpan? again = front == null && _blank <= 10 ? times.Check : null;
        if (Active == null) return again;
        if (!running(Program!))
        {
            _closedSince ??= now;
            var left = _closedSince.Value + times.Closed - now;
            if (left > TimeSpan.Zero) return left;
            End();
            return again;
        }
        _closedSince = null;
        if (front is { Own: true }) _awaySince = null;
        else if (now - (_awaySince ??= now) >= times.Away) { End(); return again; }
        return times.Check;
    }

    private void End()
    {
        Active = null;
        Paused = false;
        Program = null;
        _awaySince = _closedSince = null;
    }
}
