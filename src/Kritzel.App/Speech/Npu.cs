using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Kritzel.App.Speech;

/// <summary>
/// The NPU in this computer and whether kritzel may use it. Before the first
/// use its driver has to translate the model, which takes minutes; the result
/// holds until the driver or OpenVINO changes, and until then the processor
/// does the work.
/// </summary>
internal sealed class Npu(string model)
{
    /// <summary>Windows' class of devices for computing with neural networks.</summary>
    private const string DeviceClass = @"SYSTEM\CurrentControlSet\Control\Class\{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";

    public static string Runtime => Path.Combine(AppContext.BaseDirectory, "openvino");

    /// <summary>The translated model.</summary>
    public string Cache => Path.Combine(model, "cache");

    private string StateFile => Path.Combine(model, "npu.state");

    /// <summary>The version of the Intel NPU's driver, or null on a computer without one or a kritzel built without OpenVINO.</summary>
    public static string? Driver { get; } = FindDriver();

    private static string? FindDriver()
    {
        if (!File.Exists(Path.Combine(Runtime, "openvino_c.dll"))) return null;
        try
        {
            using var devices = Registry.LocalMachine.OpenSubKey(DeviceClass);
            foreach (var name in devices?.GetSubKeyNames().Where(name => name.All(char.IsAsciiDigit)) ?? [])
            {
                using var device = devices!.OpenSubKey(name);
                if (device?.GetValue("ProviderName") is string provider && provider.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                    && device.GetValue("DriverVersion") is string version) return version;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>What the translation was made with; a different one has to be made again.</summary>
    private static string Key =>
        $"driver {Driver}, OpenVINO {FileVersionInfo.GetVersionInfo(Path.Combine(Runtime, "openvino.dll")).FileVersion}";

    private string? State()
    {
        try
        {
            var lines = File.ReadAllLines(StateFile);
            return Driver is not null && lines.Length == 2 && lines[0] == Key ? lines[1] : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    public bool Ready => State() == "ready";

    /// <summary>Whether translating the model has neither worked nor failed yet with this driver.</summary>
    public bool Undecided => Driver is not null && State() is null;

    /// <summary>Translates the model and tries it out once; runs in a process of its own, for minutes.</summary>
    public int Prepare()
    {
        string state;
        try
        {
            if (Directory.Exists(Cache)) Directory.Delete(Cache, recursive: true);
            Directory.CreateDirectory(Cache);
            using var recognizer = new NpuRecognizer(Runtime, model, Cache);
            recognizer.Recognize(new float[16_000]);
            state = "ready";
        }
        catch (Exception exception)
        {
            state = "failed: " + exception.Message.ReplaceLineEndings(" ");
        }
        File.WriteAllLines(StateFile, [Key, state]);
        return state == "ready" ? 0 : 1;
    }
}
