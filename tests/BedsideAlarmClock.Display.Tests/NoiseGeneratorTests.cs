using BedsideAlarmClock.Noise;

namespace BedsideAlarmClock.Display.Tests;

public class NoiseGeneratorTests
{
    [Theory]
    [InlineData("Brown", 6, 40)]
    [InlineData("Pink", 2, 8)]
    [InlineData("White", 0.6, 1.7)]
    [InlineData("Blue", 0.1, 0.6)]
    [InlineData("Violet", 0.02, 0.2)]
    public void NoiseHasExpectedSpectralBalance(string name, double minimum, double maximum)
    {
        var type = Enum.Parse<NoiseType>(name);
        var (low, high) = MeasureBands(type, 1000, 4000);
        Assert.InRange(low / high, minimum, maximum);
    }

    [Fact]
    public void GreenNoiseEmphasizesTheMiddleRange()
    {
        var (low, middle) = MeasureBands(NoiseType.Green, 100, 800);
        var (sameMiddle, high) = MeasureBands(NoiseType.Green, 800, 8000);
        Assert.True(middle > low * 1.5, $"Low={low}, middle={middle}");
        Assert.True(sameMiddle > high * 1.5, $"Middle={sameMiddle}, high={high}");
    }

    [Fact]
    public void NoiseSelectionFallsBackToBrownForUnknownValues()
    {
        Assert.Equal(NoiseType.Brown, ClockSettings.ReadNoiseType("invalid"));
        Assert.Equal(NoiseType.Pink, ClockSettings.ReadNoiseType("Pink"));
    }

    [Theory]
    [InlineData("Brown")]
    [InlineData("Pink")]
    [InlineData("White")]
    [InlineData("Blue")]
    [InlineData("Violet")]
    [InlineData("Green")]
    public void NoiseIsAudibleAndDoesNotClip(string name)
    {
        var buffer = new short[44100];
        new NoiseGenerator(42).Fill(buffer, Enum.Parse<NoiseType>(name));
        var rms = Math.Sqrt(buffer.Average(sample => Math.Pow(sample / (double)short.MaxValue, 2)));
        Assert.InRange(rms, 0.015, 0.2);
        Assert.All(buffer, sample => Assert.InRange((int)sample, -26214, 26214));
    }

    private static (double First, double Second) MeasureBands(NoiseType type, int firstHz, int secondHz)
    {
        const int length = 4096;
        const int frames = 48;
        const int rate = 44100;
        var generator = new NoiseGenerator(12345);
        var samples = new short[length];
        var first = 0d;
        var second = 0d;
        for (var frame = 0; frame < frames; frame++)
        {
            generator.Fill(samples, type);
            first += PowerAt(samples, firstHz, rate);
            second += PowerAt(samples, secondHz, rate);
        }
        return (first, second);
    }

    private static double PowerAt(short[] samples, int frequency, int sampleRate)
    {
        var coefficient = 2 * Math.Cos(2 * Math.PI * frequency / sampleRate);
        var previous = 0d;
        var previousPrevious = 0d;
        foreach (var sample in samples)
        {
            var value = sample + coefficient * previous - previousPrevious;
            previousPrevious = previous;
            previous = value;
        }
        return previous * previous + previousPrevious * previousPrevious - coefficient * previous * previousPrevious;
    }
}
