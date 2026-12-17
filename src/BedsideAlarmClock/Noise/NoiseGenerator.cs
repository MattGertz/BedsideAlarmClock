namespace BedsideAlarmClock.Noise;

internal enum NoiseType
{
    Brown,
    Pink,
    White,
    Blue,
    Violet,
    Green
}

internal sealed class NoiseGenerator
{
    private const int SampleRate = 44100;
    private static readonly double[] PinkFrequencies = [30, 60, 120, 240, 480, 960, 1920, 3840, 7680, 15360];
    private readonly Random random;
    private readonly double[] pinkStates = new double[PinkFrequencies.Length];
    private readonly double[] pinkCoefficients = PinkFrequencies.Select(Coefficient).ToArray();
    private readonly double[] pinkWeights = PinkFrequencies.Select(f => Math.Sqrt(30 / f)).ToArray();
    private readonly double brownCoefficient = Coefficient(20);
    private readonly double greenLowCoefficient = Coefficient(250);
    private readonly double greenHighCoefficient = Coefficient(2000);
    private double brown;
    private double greenLow;
    private double greenHigh;
    private double previousWhite;
    private double previousPink;

    public NoiseGenerator(int? seed = null) => random = seed is { } value ? new Random(value) : new Random();

    public void Fill(short[] buffer, NoiseType type)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type));

        for (var i = 0; i < buffer.Length; i++)
        {
            var white = 2 * random.NextDouble() - 1;
            brown += brownCoefficient * (white - brown);
            greenLow += greenLowCoefficient * (white - greenLow);
            greenHigh += greenHighCoefficient * (white - greenHigh);
            var pink = 0d;
            for (var j = 0; j < pinkStates.Length; j++)
            {
                pinkStates[j] += pinkCoefficients[j] * (white - pinkStates[j]);
                pink += pinkStates[j] * pinkWeights[j];
            }

            var sample = type switch
            {
                NoiseType.Brown => brown * 4,
                NoiseType.Pink => pink * 0.45,
                NoiseType.White => white * 0.16,
                NoiseType.Blue => (pink - previousPink) * 0.8,
                NoiseType.Violet => (white - previousWhite) * 0.11,
                NoiseType.Green => (greenHigh - greenLow) * 0.5,
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            previousWhite = white;
            previousPink = pink;
            buffer[i] = (short)(Math.Clamp(sample, -0.8, 0.8) * short.MaxValue);
        }
    }

    private static double Coefficient(double frequency) => 1 - Math.Exp(-2 * Math.PI * frequency / SampleRate);
}
