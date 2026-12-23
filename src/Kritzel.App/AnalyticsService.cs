using System.IO;
using System.Net.Http;
using Kritzel.Core.Configuration;

namespace Kritzel.App;

/// <summary>
/// kritzel sends no usage statistics, to anybody. The project it began as counted
/// anonymous feature use; what somebody records is nobody else's business, so
/// the calls that recorded an event record nothing, and there is no endpoint
/// here to send anything to.
/// </summary>
public sealed class AnalyticsService : IAsyncDisposable
{
    private readonly string dataDirectory;

    public AnalyticsService(string dataDirectory, Func<AppSettings> settings, Func<bool> permitted, HttpClient httpClient)
    {
        this.dataDirectory = dataDirectory;
    }

    /// <summary>Removes what an earlier version may have queued in this folder; it will never be sent.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        foreach (var name in new[] { "analytics.json", "analytics-pending.json" })
        {
            try { File.Delete(Path.Combine(dataDirectory, name)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return Task.CompletedTask;
    }

    public Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RecordAsync(
        string eventName,
        IReadOnlyDictionary<string, object?>? properties = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
