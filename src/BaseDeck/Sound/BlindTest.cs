namespace BaseDeck.Sound;

/// <summary>Which of two sounds someone prefers when they can't know which is which.</summary>
internal sealed class BlindTest
{
    public const int Rounds = 8;

    private readonly bool[] _swapped; // in this round, sound 1 is B
    private readonly int[] _wins = new int[2];

    public BlindTest(Random? random = null)
    {
        // As often first as second, so that a liking for "sound 1" can't decide it.
        _swapped = Enumerable.Range(0, Rounds).Select(i => i % 2 == 0).ToArray();
        (random ?? Random.Shared).Shuffle(_swapped);
    }

    /// <summary>From 0; equal to <see cref="Rounds"/> when done.</summary>
    public int Round { get; private set; }
    public bool Done => Round == Rounds;
    public int WinsA => _wins[0];
    public int WinsB => _wins[1];
    public int Undecided => Round - WinsA - WinsB;

    /// <summary>0 for A or 1 for B: what plays as sound <paramref name="number"/> (1 or 2) in this round.</summary>
    public int Behind(int number) => (number == 2) ^ _swapped[Round] ? 1 : 0;

    /// <param name="number">The sound that was better, 1 or 2, or 0 for no difference.</param>
    public void Answer(int number)
    {
        if (Done) return;
        if (number != 0) _wins[Behind(number)]++;
        Round++;
    }

    /// <summary>How often pure guessing gets a result at least this one-sided: 0 to 1.</summary>
    public double Luck
    {
        get
        {
            int n = WinsA + WinsB, k = Math.Max(WinsA, WinsB);
            if (2 * k == n) return 1;
            double sum = 0, c = 1; // c = n over i
            for (int i = 0; i <= n; i++) { if (i >= k) sum += c; c = c * (n - i) / (i + 1); }
            return Math.Min(1, 2 * sum / Math.Pow(2, n));
        }
    }

    /// <summary>The better one, 0 or 1; null when it is a draw.</summary>
    public int? Favourite => WinsA == WinsB ? null : WinsA > WinsB ? 0 : 1;

    public (string Title, string Text) Result(string a, string b)
    {
        string count = $"{a}: {WinsA} of {Rounds}. {b}: {WinsB} of {Rounds}." + (Undecided > 0 ? $" No difference: {Undecided}." : "");
        if (Favourite is not { } best || Luck > 0.5)
            return ("No clear favorite", $"{count} That's close to random guessing, so pick whichever you prefer.");
        string name = best == 0 ? a : b;
        string luck = Luck < 0.01 ? "less than 1" : $"{Luck * 100:0}";
        return Luck <= 0.1 ? ($"You prefer {name}", $"{count} Random guessing {(Luck < 0.01 ? "scores this high " : "only scores this high ")}{luck}% of the time.")
            : ($"You lean toward {name}", $"{count} That could still be chance (guessing scores this high {luck}% of the time). Try another run or a different track to be sure.");
    }
}
