using System.Diagnostics;
using System.IO;
using Kritzel.Core.Processing;
using Microsoft.Win32;

namespace Kritzel.App.Speech;

/// <summary>
/// The NPU in this computer and whether kritzel may use it. Every new driver
/// has to show once that it runs the model: Intel's translates it first, which
/// takes minutes, and Qualcomm's gets it translated. The result holds until the
/// driver or the library changes, and until then the processor does the work.
/// </summary>
internal sealed class Npu(string model)
{
    /// <param name="Maker">Part of the name the driver's maker goes by.</param>
    /// <param name="Chips">Part of the name of every chip the model was made for; empty for all of the maker's.</param>
    /// <param name="Model">The model made for it, by its name in <see cref="SpeechModels"/>.</param>
    /// <param name="Folder">Where the libraries for it are, beside kritzel.exe.</param>
    /// <param name="Library">The library that tells which version they are.</param>
    /// <param name="Tested">The processor it was tried out on, for the settings.</param>
    private sealed record Kind(string Maker, string Chips, string Model, string Folder, string Library, string Tested);

    // Which libraries are there depends on the processor kritzel was built for.
    private static readonly Kind[] Kinds =
    [
        new("Intel", "", SpeechModels.ParakeetNpu, "openvino", "openvino.dll", "Intel Core Ultra 7 155U"),
        new("Qualcomm", " X1", SpeechModels.ParakeetHexagon, "hexagon", "QnnHtp.dll", "Snapdragon X Plus"),
    ];

    /// <summary>Windows' class of devices for computing with neural networks.</summary>
    private const string DeviceClass = @"SYSTEM\CurrentControlSet\Control\Class\{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";

    private static readonly (Kind Kind, string Driver)? Found = Find();

    /// <summary>The model for this computer's NPU, or null on a computer without one kritzel has the libraries for.</summary>
    public static string? Model => Found?.Kind.Model;

    /// <summary>The processor the model was tried out on.</summary>
    public static string? TestedOn => Found?.Kind.Tested;

    private static string Libraries(Kind kind) => Path.Combine(AppContext.BaseDirectory, kind.Folder);

    /// <summary>The model as Intel's driver translated it.</summary>
    private string Cache => Path.Combine(model, "cache");

    private string StateFile => Path.Combine(model, "npu.state");

    private static (Kind, string)? Find()
    {
        var kinds = Kinds.Where(kind => File.Exists(Path.Combine(Libraries(kind), kind.Library))).ToArray();
        if (kinds.Length == 0) return null;
        try
        {
            using var devices = Registry.LocalMachine.OpenSubKey(DeviceClass);
            foreach (var name in devices?.GetSubKeyNames().Where(name => name.All(char.IsAsciiDigit)) ?? [])
            {
                using var device = devices!.OpenSubKey(name);
                if (device?.GetValue("ProviderName") is not string maker || device.GetValue("DriverVersion") is not string version) continue;
                var chip = device.GetValue("DriverDesc") as string ?? "";
                if (kinds.FirstOrDefault(kind => maker.Contains(kind.Maker, StringComparison.OrdinalIgnoreCase)
                    && chip.Contains(kind.Chips, StringComparison.OrdinalIgnoreCase)) is { } kind) return (kind, version);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>What the model was tried out with; anything else has to be tried again.</summary>
    private static string? Key => Found is not { } found ? null
        : $"driver {found.Driver}, {found.Kind.Folder} {FileVersionInfo.GetVersionInfo(Path.Combine(Libraries(found.Kind), found.Kind.Library)).FileVersion}";

    private string? State()
    {
        try
        {
            var lines = File.ReadAllLines(StateFile);
            return lines.Length == 2 && lines[0] == Key ? lines[1] : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    public bool Ready => State() == "ready";

    /// <summary>Whether the model has neither worked nor failed yet with this driver.</summary>
    public bool Undecided => Found is not null && State() is null;

    public ISpeechRecognizer Load() => Found is not { } found ? throw new InvalidOperationException("This computer has no NPU kritzel can use.")
        : found.Kind.Model == SpeechModels.ParakeetHexagon ? new HexagonRecognizer(Libraries(found.Kind), model)
        : new NpuRecognizer(Libraries(found.Kind), model, Cache);

    /// <summary>Loads the model and tries it out once; runs in a process of its own, on an Intel NPU for minutes.</summary>
    public int Prepare()
    {
        string state;
        try
        {
            if (Directory.Exists(Cache)) Directory.Delete(Cache, recursive: true);
            Directory.CreateDirectory(Cache);
            using var recognizer = Load();
            recognizer.Recognize(new float[16_000]);
            state = "ready";
        }
        catch (Exception exception)
        {
            state = "failed: " + exception.Message.ReplaceLineEndings(" ");
        }
        File.WriteAllLines(StateFile, [Key ?? "", state]);
        return state == "ready" ? 0 : 1;
    }
}
