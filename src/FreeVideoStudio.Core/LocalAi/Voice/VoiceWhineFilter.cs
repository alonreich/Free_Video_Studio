using System;

namespace FreeVideoStudio.Core.LocalAi.Voice;

public static class VoiceWhineFilter
{
    public const string Tag = "VOICECLEAN_01";

    public const double NotchQ = 25.0;

    public static readonly double[] NotchHz = [2400, 4800, 7200, 9600, 9600];

    public static void Apply(float[] samples, int sampleRate = KokoroVoice.SampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        foreach (double hz in NotchHz)
            if (hz < sampleRate / 2.0) Notch(samples, hz, NotchQ, sampleRate);
    }

    private static void Notch(float[] x, double hz, double q, int rate)
    {
        double w0 = 2 * Math.PI * hz / rate;
        double alpha = Math.Sin(w0) / (2 * q);
        double cos = Math.Cos(w0);
        double a0 = 1 + alpha;
        double b0 = 1 / a0, b1 = -2 * cos / a0, b2 = 1 / a0, a1 = -2 * cos / a0, a2 = (1 - alpha) / a0;
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double v = x[i];
            double y = b0 * v + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = v; y2 = y1; y1 = y;
            x[i] = (float)y;
        }
    }
}
