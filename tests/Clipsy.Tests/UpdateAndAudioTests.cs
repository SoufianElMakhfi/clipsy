using Clipsy;

namespace Clipsy.Tests;

public class UpdaterTests
{
    [Theory]
    [InlineData("v0.9.0", "0.9.0")]
    [InlineData("0.8.1+fdfa616e", "0.8.1")]
    [InlineData("V1.2.3-beta", "1.2.3")]
    public void Parses_versions(string input, string expected) =>
        Assert.Equal(Version.Parse(expected), Updater.ParseVersion(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void Rejects_bad_versions(string? input) => Assert.Null(Updater.ParseVersion(input));

    [Fact]
    public void Newer_version_wins() =>
        Assert.True(Updater.ParseVersion("v0.10.0") > Updater.ParseVersion("v0.9.9")); // numerisch, nicht als Text

    [Theory]
    [InlineData("https://github.com/SoufianElMakhfi/clipsy/releases/download/v0.9.0/Clipsy-win64.zip", true)]
    [InlineData("https://github.com/someone-else/clipsy/releases/download/v0.9.0/Clipsy-win64.zip", false)]
    [InlineData("http://github.com/SoufianElMakhfi/clipsy/releases/download/v0.9.0/Clipsy-win64.zip", false)]
    [InlineData("https://evil.example/SoufianElMakhfi/clipsy/releases/download/x.zip", false)]
    [InlineData(null, false)]
    public void Only_trusts_own_release_downloads(string? url, bool trusted) =>
        Assert.Equal(trusted, Updater.IsTrustedUrl(url));

    [Fact]
    public void Reads_sha256_file()
    {
        var hash = new string('a', 63) + "F";
        Assert.Equal(hash.ToLowerInvariant(), Updater.ParseSha256($"{hash}  Clipsy-win64.zip"));
        Assert.Null(Updater.ParseSha256("kaputt"));
        Assert.Null(Updater.ParseSha256(new string('z', 64)));
    }
}

public class SampleGainTests
{
    [Fact]
    public void Halves_float_samples()
    {
        var buf = new byte[8];
        BitConverter.GetBytes(0.8f).CopyTo(buf, 0);
        BitConverter.GetBytes(-0.4f).CopyTo(buf, 4);
        SampleGain.Apply(buf, 8, "f32le", 0.5f);
        Assert.Equal(0.4f, BitConverter.ToSingle(buf, 0), 5);
        Assert.Equal(-0.2f, BitConverter.ToSingle(buf, 4), 5);
    }

    [Fact]
    public void Clamps_s16_instead_of_overflowing()
    {
        var buf = BitConverter.GetBytes((short)30000);
        SampleGain.Apply(buf, 2, "s16le", 2f);
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(buf, 0));
    }

    [Fact]
    public void Scales_s24_with_sign()
    {
        // -1000 als 24-Bit little endian
        int v = -1000;
        var buf = new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16) };
        SampleGain.Apply(buf, 3, "s24le", 0.5f);
        int r = buf[0] | buf[1] << 8 | (sbyte)buf[2] << 16;
        Assert.Equal(-500, r);
    }

    [Fact]
    public void Volume_defaults_mic_50_game_100()
    {
        var s = new AppSettings().Normalize();
        Assert.Equal(50, s.MicVolume);
        Assert.Equal(100, s.GameVolume);
        Assert.True(s.AutoUpdate);
        var bad = new AppSettings { MicVolume = 999, GameVolume = -5 }.Normalize();
        Assert.Equal(200, bad.MicVolume);
        Assert.Equal(0, bad.GameVolume);
    }
}
