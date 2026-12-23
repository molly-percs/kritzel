using System.IO;
using System.Net.Http;
using Kritzel.App;
using Xunit;

namespace Kritzel.Live.Tests;

public sealed class PerformanceModeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Efficiency_mode_follows_the_setting(bool performanceMode)
    {
        using var http = new HttpClient();
        var engine = new LocalTranscriptionEngine(new ModelManager(Path.GetTempPath(), http), "parakeet", null, performanceMode);
        Assert.Equal(performanceMode, engine.Efficient);
        Assert.False(new LocalTranscriptionEngine(new ModelManager(Path.GetTempPath(), http), "parakeet", null).Efficient);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_cli_runs_and_answers_in_either_mode(bool efficient)
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var output = await LocalTranscriptionEngine.RunCliAsync(cmd, ["/c", "echo", "kritzel"], efficient, CancellationToken.None);
        Assert.Equal("kritzel", output.Trim());
    }
}
