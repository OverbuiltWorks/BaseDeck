namespace BaseDeck.Sound;

/// <summary>
/// What a head does to sound on its way to each ear: the spherical-head formulas of Brown and Duda,
/// "A Structural Model for Binaural Sound Synthesis" (IEEE Trans. Speech and Audio Processing 6(5), 1998).
/// Formulas only, so no measured ears and no licence are involved.
/// Angles to an ear: 0 is straight into it, 180 the opposite side.
/// </summary>
internal static class BinauralHead
{
    public const double Radius = 0.0875, SpeedOfSound = 343;
    /// <summary>The time sound needs for one head radius: 0.255 ms.</summary>
    public const double RadiusTime = Radius / SpeedOfSound;

    /// <summary>Angle to the left or right ear for a source at this azimuth: 0 in front, 90 right, -90 left, 180 behind.</summary>
    public static double EarAngle(double azimuth, bool right)
    {
        double toRight = Math.Asin(Math.Clamp(Math.Sin(azimuth * Math.PI / 180), -1, 1)) * 180 / Math.PI;
        return right ? 90 - toRight : 90 + toRight;
    }

    /// <summary>Arrival in seconds, compared with the middle of the head: negative at the near ear. Eq. 2.</summary>
    public static double Delay(double earAngle)
    {
        double t = Math.Abs(earAngle) * Math.PI / 180;
        return RadiusTime * (t < Math.PI / 2 ? -Math.Cos(t) : t - Math.PI / 2);
    }

    /// <summary>How much of the treble reaches the ear: 2 is twice, 0.1 a tenth. Eq. 5.</summary>
    public static double Alpha(double earAngle) => 1.05 + 0.95 * Math.Cos(1.2 * Math.Abs(earAngle) * Math.PI / 180);

    /// <summary>The head's shadow as a filter, y = b0 x + b1 x' - a1 y'. Eq. 3, bilinear transform.</summary>
    public static (double B0, double B1, double A1) Shadow(double earAngle, double sampleRate)
    {
        double alpha = Alpha(earAngle), q = sampleRate * RadiusTime;
        return ((1 + alpha * q) / (1 + q), (1 - alpha * q) / (1 + q), (1 - q) / (1 + q));
    }
}
