using System;

namespace RerunXR.Client
{
    /// <summary>Numeric rates shared by replay clocks, controls and saved intent.</summary>
    public static class PlaybackRates
    {
        public static bool IsSupported(double value) => value == .5 || value == 1 || value == 2 || value == 3 || value == 5 || value == 10;
        public static double Next(double current)
        {
            return current switch
            {
                .5 => 1, 1 => 2, 2 => 3, 3 => 5, 5 => 10, 10 => .5,
                _ => throw new ArgumentOutOfRangeException(nameof(current), "Unsupported playback speed")
            };
        }
    }
}
