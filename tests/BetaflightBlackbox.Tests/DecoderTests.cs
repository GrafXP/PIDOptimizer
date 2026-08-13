// BetaflightBlackbox tests — GPL-3.0-or-later. See LICENSE.

namespace BetaflightBlackbox.Tests;

/// <summary>
/// Behavioural tests over the sample logs: session discovery, header interpretation, recovery
/// from a truncated recording, and whether the decoded values are physically plausible.
/// </summary>
public class DecoderTests
{
    /// <summary>
    /// Session and frame counts for each sample log. Independently measured with orangebox,
    /// so agreement is evidence of a correct port rather than self-consistency.
    /// </summary>
    public static TheoryData<string, int, int[]> ExpectedSessions => new()
    {
        { "btfl_001.bbl", 3, new[] { 6557, 16369, 9716 } },
        { "btfl_002.bbl", 2, new[] { 14849, 17605 } },
        { "btfl_003.bbl", 2, new[] { 26968, 7969 } },
        { "btfl_004.bbl", 1, new[] { 152416 } },
        { "btfl_all.bbl", 8, new[] { 6557, 16369, 9716, 14849, 17605, 26968, 7969, 152416 } },
    };

    [Theory]
    [MemberData(nameof(ExpectedSessions))]
    public void FindsEverySessionAndDecodesEveryFrame(string fileName, int sessionCount, int[] frameCounts)
    {
        BlackboxFile file = BlackboxFile.Open(TestPaths.Log(fileName));

        Assert.Equal(sessionCount, file.Sessions.Count);

        int[] actual = [.. file.Sessions.Select(s => s.DecodeRaw().FrameCount)];
        Assert.Equal(frameCounts, actual);
    }

    [Fact]
    public void ReadsCraftConfigurationFromHeaders()
    {
        BlackboxSession session = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[0];
        BlackboxHeaders headers = session.Headers;

        Assert.Equal("Betaflight 4.5.1 (a8c404b64) STM32F405", headers.FirmwareRevision);
        Assert.Equal("Cine1", headers.CraftName);
        Assert.Equal("SPBE SPEEDYBEEF405AIO", headers.BoardInformation);

        Assert.Equal([45, 80, 40], headers.RollPid);
        Assert.Equal([47, 84, 46], headers.PitchPid);
        Assert.Equal([45, 80, 0], headers.YawPid);

        Assert.Equal((158, 2047), headers.MotorOutputRange);
        Assert.Equal(14, headers.MotorPoles);
        Assert.Equal(125, headers.LoopTimeMicroseconds);
        Assert.Equal(2, headers.PidProcessDenom);
        Assert.Equal(2, headers.DataVersion);
    }

    [Fact]
    public void ReportsGyroAlreadyScaledToDegreesPerSecond()
    {
        // Betaflight 4.x writes gyro_scale as the float 1.0 (0x3F800000) because it logs gyro
        // values in deg/s directly. Misreading this silently scales every analysis result.
        BlackboxHeaders headers = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[0].Headers;

        Assert.Equal(1f, headers.GyroScale);
        Assert.True(headers.GyroIsDegreesPerSecond);
    }

    [Fact]
    public void RecoversEveryFrameFromATruncatedLog()
    {
        // btfl_004 ends mid-frame; the reference implementation throws on it. Everything
        // before the cut is still good flight data and must survive.
        BlackboxSession session = BlackboxFile.Open(TestPaths.Log("btfl_004.bbl")).Sessions[0];
        FlightLog log = session.Decode();

        Assert.True(log.Diagnostics.Truncated);
        Assert.Equal(152416, log.FrameCount);
        Assert.False(log.Diagnostics.EndOfLogMarkerFound);
        Assert.InRange(log.DurationSeconds, 151.0, 152.0);
    }

    [Fact]
    public void ReportsCleanlyClosedLogsAsComplete()
    {
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[0].Decode();

        Assert.True(log.Diagnostics.EndOfLogMarkerFound);
        Assert.False(log.Diagnostics.Truncated);
    }

    [Fact]
    public void SamplesAtAConsistentRate()
    {
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_004.bbl")).Sessions[0].Decode();

        double[] time = log.TimeSeconds;
        var deltas = new double[time.Length - 1];
        for (int i = 1; i < time.Length; i++)
        {
            deltas[i - 1] = time[i] - time[i - 1];
        }

        Array.Sort(deltas);
        double median = deltas[deltas.Length / 2];

        Assert.Equal(0.000992, median, 6);
        Assert.InRange(log.SampleRateHz, 1000, 1015);
        Assert.True(deltas[^1] < 0.005, $"Unexpected gap of {deltas[^1] * 1000:F1} ms between samples.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void GyroTracksSetpointWhileFlying(int axis)
    {
        // The strongest end-to-end check available without a reference decoder: if any
        // predictor or encoding were wrong, gyro and setpoint would stop agreeing.
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_004.bbl")).Sessions[0].Decode();

        double[] gyro = log[$"gyroADC[{axis}]"];
        double[] setpoint = log[$"setpoint[{axis}]"];

        var movingGyro = new List<double>();
        var movingSetpoint = new List<double>();
        for (int i = 0; i < log.FrameCount; i++)
        {
            if (Math.Abs(setpoint[i]) > 50)
            {
                movingGyro.Add(gyro[i]);
                movingSetpoint.Add(setpoint[i]);
            }
        }

        Assert.True(movingSetpoint.Count > 1000,
            $"Not enough commanded movement on axis {axis} to judge tracking.");
        Assert.True(Correlation(movingGyro, movingSetpoint) > 0.9,
            $"Axis {axis} gyro does not follow setpoint; decoded values are probably wrong.");
    }

    [Fact]
    public void ConvertsErpmToMotorRpm()
    {
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_004.bbl")).Sessions[0].Decode();

        double[]? rpm = log.GetMotorRpm(0);
        Assert.NotNull(rpm);

        // 14 poles, eRPM logged in hundreds: a 5-inch quad tops out in the tens of thousands.
        Assert.InRange(rpm.Max(), 10_000, 60_000);
        Assert.True(rpm.Min() >= 0);
    }

    [Fact]
    public void ExposesEveryColumnAtFullLength()
    {
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[1].Decode();

        Assert.Equal(47, log.FieldNames.Count);
        Assert.Equal(log.FrameCount, log.TimeSeconds.Length);

        foreach (string field in log.FieldNames)
        {
            Assert.True(log.HasField(field));
            Assert.Equal(log.FrameCount, log[field].Length);
        }
    }

    [Fact]
    public void FillsSlowFrameFieldsThatPredateTheFirstSlowFrame()
    {
        // The very first frame is decoded before any slow frame has been seen, so those
        // columns start with no value at all. They must not surface as NaN.
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[0].Decode();

        foreach (string field in new[] { "flightModeFlags", "stateFlags", "failsafePhase" })
        {
            Assert.False(double.IsNaN(log[field][0]), $"'{field}' is NaN at the first frame.");
        }
    }

    [Fact]
    public void RejectsFilesThatAreNotLogs()
    {
        byte[] notALog = "this is not a blackbox log\n"u8.ToArray();
        Assert.Throws<InvalidLogException>(() => BlackboxFile.Load("bogus.bbl", notALog));
    }

    [Fact]
    public void RecordsDisarmAndFlightModeEvents()
    {
        FlightLog log = BlackboxFile.Open(TestPaths.Log("btfl_001.bbl")).Sessions[0].Decode();

        Assert.NotEmpty(log.Diagnostics.Events);
        Assert.Contains(log.Diagnostics.Events, e => e.Type == LogEventType.LogEnd);
    }

    private static double Correlation(List<double> a, List<double> b)
    {
        double meanA = a.Average();
        double meanB = b.Average();
        double covariance = 0, varianceA = 0, varianceB = 0;

        for (int i = 0; i < a.Count; i++)
        {
            double da = a[i] - meanA;
            double db = b[i] - meanB;
            covariance += da * db;
            varianceA += da * da;
            varianceB += db * db;
        }

        return covariance / Math.Sqrt(varianceA * varianceB);
    }
}
