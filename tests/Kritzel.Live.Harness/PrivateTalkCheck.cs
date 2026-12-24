using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Kritzel.App;
using Kritzel.Core.Configuration;
using Kritzel.Core.Processing;

/// <summary>
/// Runs the made-up conversations of tests/private-talk past a real language
/// model and counts what kritzel would have cut from them.
/// </summary>
/// <remarks>
/// <para>
/// private-talk &lt;folder&gt; [--settings config.json] [--runs 3] [--only tuned|held|part of a name] [--lines] [--answers]
/// </para>
/// <para>
/// The service and the model are those of the settings file, or without one the
/// claude CLI with its default model. --lines prints every line that was judged
/// differently from its mark, not only the ones that had to stay. --answers
/// prints what the model wrote, unsure passages included.
/// </para>
/// <para>
/// How the lines are marked: "private" is what nobody would look for in the
/// notes of a meeting. "must_keep" are the figures, dates, tasks and statements
/// the meeting was held for, and lines made to be mistaken for private ones.
/// All others are "work", greetings and "shall we start?" included. The marks were
/// set before any model saw the lines. "held_out" files were not looked at
/// while the prompt was being written, so they tell how it does on new meetings.
/// </para>
/// </remarks>
internal static class PrivateTalkCheck
{
    private sealed record Conversation(string Name, string Title, string? Type, bool HeldOut, TranscriptSegment[] Segments, string[] Marks);

    private sealed record Result(Conversation Conversation, PrivateTalkPlan? Plan, double Seconds, int Requests, string? Failure);

    public static async Task<int> RunAsync(string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is > 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
        var runs = int.Parse(Option("--runs") ?? "3");
        var only = Option("--only");
        var conversations = Directory.EnumerateFiles(args[1], "*.json").Order(StringComparer.Ordinal).Select(Read)
            .Where(item => only switch { null => true, "tuned" => !item.HeldOut, "held" => item.HeldOut, _ => item.Name.Contains(only) }).ToArray();

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        var (service, limit, ask) = Model(Option("--settings"), http);
        Console.WriteLine($"{service}, {runs} runs, {conversations.Length} conversations");

        // Several at a time, because most of it is waiting for somebody else's computer.
        using var places = new SemaphoreSlim(service.StartsWith("ollama", StringComparison.Ordinal) ? 1 : 3);
        var results = await Task.WhenAll(conversations.SelectMany(item => Enumerable.Repeat(item, runs)).Select(async item =>
        {
            await places.WaitAsync();
            var watch = Stopwatch.StartNew();
            var requests = 0;
            try
            {
                var plan = await PrivateTalkFinder.FindAsync(item.Segments, item.Title, item.Type, null, [], limit,
                    async (system, prompt, token) =>
                    {
                        requests++;
                        var answer = await ask(system, prompt, token);
                        if (args.Contains("--answers")) Console.WriteLine($"{item.Name}: {string.Join(' ', answer.Split())}");
                        return answer;
                    }, CancellationToken.None);
                return new Result(item, plan, watch.Elapsed.TotalSeconds, requests, null);
            }
            catch (ProcessingFailure failure) { return new Result(item, null, watch.Elapsed.TotalSeconds, requests, failure.Message); }
            finally { places.Release(); }
        }));

        Console.WriteLine($"{"",-32} {"private cut",12} {"work cut",9} {"must_keep",10} {"seconds",8} {"requests",9}");
        foreach (var group in results.GroupBy(result => result.Conversation))
        {
            Print(group.Key.Name + (group.Key.HeldOut ? " *" : ""), group.ToArray());
            foreach (var failure in group.Where(result => result.Failure is not null)) Console.WriteLine("    failed: " + failure.Failure);
            foreach (var line in Enumerable.Range(0, group.Key.Marks.Length))
            {
                var mark = group.Key.Marks[line];
                var plans = group.Select(result => result.Plan).OfType<PrivateTalkPlan>().ToArray();
                var cut = plans.Count(plan => plan.Passages.Any(passage => passage.Contains(line + 1)));
                if (mark == "must_keep" ? cut > 0 : args.Contains("--lines") && (mark == "private" ? cut < plans.Length : cut > 0))
                    Console.WriteLine($"    {mark}, cut in {cut} of {plans.Length}: {line + 1} {group.Key.Segments[line].Speaker}: {group.Key.Segments[line].Text}");
            }
            if (group.Count(result => result.Plan?.Ask == true) is > 0 and var asked)
                Console.WriteLine($"    asks first in {asked} of {group.Count()}: {group.Max(result => result.Plan?.Share ?? 0):P0} of the words");
        }
        Console.WriteLine();
        foreach (var held in new[] { false, true })
            if (results.Where(result => result.Conversation.HeldOut == held).ToArray() is { Length: > 0 } part)
                Print(held ? "held out *" : "tuned on", part);
        var times = results.Where(result => result.Plan is not null).Select(result => result.Seconds).Order().ToArray();
        if (times.Length > 0) Console.WriteLine($"answer time: median {times[times.Length / 2]:0.0} s, longest {times[^1]:0.0} s");
        return results.Any(result => result.Failure is not null) ? 1 : 0;
    }

    /// <summary>Counts words, over all runs together, so a long meeting weighs as much as it says.</summary>
    private static void Print(string name, IReadOnlyList<Result> results)
    {
        var done = results.Where(result => result.Plan is not null).ToArray();
        (int Cut, int All) Count(string mark, bool lines = false)
        {
            var (cut, all) = (0, 0);
            foreach (var result in done)
                for (var line = 0; line < result.Conversation.Marks.Length; line++)
                {
                    if (result.Conversation.Marks[line] != mark) continue;
                    var weight = lines ? 1 : result.Conversation.Segments[line].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    all += weight;
                    if (result.Plan!.Passages.Any(passage => passage.Contains(line + 1))) cut += weight;
                }
            return (cut, all);
        }
        static string Share((int Cut, int All) count) => count.All == 0 ? "-" : (100.0 * count.Cut / count.All).ToString("0.0") + " %";
        var (work, must) = (Count("work"), Count("must_keep"));
        Console.WriteLine($"{name,-32} {Share(Count("private")),12} {Share((work.Cut + must.Cut, work.All + must.All)),9} {Count("must_keep", lines: true).Cut,10}"
            + $" {(done.Length == 0 ? 0 : done.Average(result => result.Seconds)),8:0.0} {results.Sum(result => result.Requests),9}");
    }

    private static Conversation Read(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var root = json.RootElement;
        var segments = new List<TranscriptSegment>();
        var marks = new List<string>();
        long at = 0;
        foreach (var line in root.GetProperty("lines").EnumerateArray())
        {
            var text = line.GetProperty("text").GetString()!;
            // About as long as people take to say it.
            var length = 400L * text.Split(' ').Length;
            segments.Add(new TranscriptSegment(at, at + length, text, line.GetProperty("speaker").GetString()));
            at += length + 300;
            marks.Add(line.GetProperty("mark").GetString()!);
        }
        return new Conversation(Path.GetFileNameWithoutExtension(path), root.GetProperty("title").GetString()!,
            root.TryGetProperty("type", out var type) ? type.GetString() : null, root.GetProperty("held_out").GetBoolean(), [.. segments], [.. marks]);
    }

    private static (string Service, int Limit, Func<string, string, CancellationToken, Task<string>> Ask) Model(string? settingsFile, HttpClient http)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var settings = settingsFile is null ? AppSettings.CreateDefault(home) : new AppSettingsStore(settingsFile, home).Load().Settings;
        if (settingsFile is null) settings.Summary.Backend = "claude-cli";
        settings.PrivateTalk.Enabled = true;
        var route = MeetingEgress.Route(EgressPurpose.PrivateTalk, settings)
            ?? throw new InvalidOperationException("The settings name no language model for private talk.");
        if (route.Preference == "claude-cli")
        {
            // Asked directly, as LanguageModels asks it: that class first looks
            // whether there are keys for the other services, and here they are none of our business.
            var model = settings.Summary.AnthropicModel;
            var claude = CommandLineTools.Find("claude") ?? throw new InvalidOperationException("Claude Code is not installed.");
            return ($"claude-cli, {model}, effort {settings.Summary.EffectiveEffort}", PrivateTalkPrompt.MaximumCharacters, async (system, prompt, token) =>
            {
                var scratch = Directory.CreateTempSubdirectory("kritzel-harness-").FullName;
                try
                {
                    var file = Path.Combine(scratch, "system.txt");
                    await File.WriteAllTextAsync(file, system, token);
                    return await CommandLineTools.RunAsync(claude, CliArguments.Claude(file, model, settings.Summary.EffectiveEffort), prompt, scratch, token);
                }
                finally { Directory.Delete(scratch, true); }
            });
        }
        var models = new LanguageModels(http, new SecretStore(), () => settings);
        return (route.Preference == "ollama" ? $"ollama, {settings.Summary.OllamaModel}" : route.Preference, PrivateTalkPrompt.LimitFor(route.Preference),
            async (system, prompt, token) => (await models.AskAsync(EgressPurpose.PrivateTalk, system, prompt, token)).Text);
    }
}
