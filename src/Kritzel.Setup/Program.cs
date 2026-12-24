using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace Kritzel.Setup;

/// <summary>
/// The one download for every Windows computer: looks which processor it has,
/// fetches the kritzel made for it and hands over to that installer.
/// </summary>
/// <remarks>
/// It takes nothing but the two installers it was built with: their SHA-256
/// sums are in here, and a file that differs is deleted instead of started.
/// With --silent it shows nothing and says by its exit code how it went.
/// </remarks>
internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        if (arguments.Contains("--silent"))
        {
            try { return InstallAsync(arguments, progress: null, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.GetBaseException().Message);
                return 1;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window = new SetupWindow(arguments);
        Application.Run(window);
        return window.Code;
    }

    /// <summary>Downloads, checks and runs the installer for this computer, and returns its exit code.</summary>
    /// <param name="progress">Told the share that has arrived, from 0 to 1.</param>
    internal static async Task<int> InstallAsync(string[] arguments, IProgress<double>? progress, CancellationToken stop)
    {
        var channel = NativeMachine() == Arm64 ? "win-arm64" : "win";
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kritzel-setup-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var installer = Path.Combine(folder, $"kritzel-{channel}-Setup.exe");
            await DownloadAsync($"{BuiltIn("DownloadFrom")}/{Path.GetFileName(installer)}", installer, progress, stop).ConfigureAwait(false);
            if (!string.Equals(SumOf(installer), BuiltIn(channel), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(T("The download is damaged or was changed on the way.", "Der Download ist beschädigt oder wurde unterwegs verändert."));

            using var process = Process.Start(new ProcessStartInfo(installer, string.Join(" ", arguments)) { UseShellExecute = false })!;
            await Task.Run(process.WaitForExit).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            // A virus scanner may still hold the file; Windows clears the folder for temporary files in time.
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(string url, string file, IProgress<double>? progress, CancellationToken stop)
    {
        using var http = new HttpClient();
        using var answer = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        var length = answer.Content.Headers.ContentLength;
        using var from = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var to = File.Create(file);
        var buffer = new byte[1 << 17];
        for (long done = 0; await from.ReadAsync(buffer, 0, buffer.Length, stop).ConfigureAwait(false) is > 0 and var read;)
        {
            await to.WriteAsync(buffer, 0, read, stop).ConfigureAwait(false);
            done += read;
            if (length > 0) progress?.Report((double)done / length.Value);
        }
    }

    private static string SumOf(string file)
    {
        using var stream = File.OpenRead(file);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static string BuiltIn(string key) =>
        typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(data => data.Key == key).Value!;

    internal static string T(string english, string german) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? german : english;

    private const ushort Arm64 = 0xAA64;

    /// <summary>The computer's own processor. The usual questions answer x64 on an ARM computer that is imitating one for this process.</summary>
    private static ushort NativeMachine() =>
        IsWow64Process2(GetCurrentProcess(), out _, out var native) ? native : (ushort)0;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process2(IntPtr process, out ushort imitated, out ushort native);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}

/// <summary>A line of text and a bar while the download runs. Closing the window ends it.</summary>
internal sealed class SetupWindow : Form
{
    private readonly CancellationTokenSource stop = new();
    private readonly string[] arguments;
    private readonly Label text = new() { AutoSize = true, Text = Program.T("Downloading kritzel for this computer …", "kritzel für diesen Computer wird heruntergeladen …") };
    private readonly ProgressBar bar = new() { Maximum = 1000, Style = ProgressBarStyle.Continuous };

    public SetupWindow(string[] arguments)
    {
        this.arguments = arguments;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        Text = "kritzel";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(400, 92);
        text.Location = new Point(24, 22);
        bar.SetBounds(24, 50, 352, 14);
        Controls.Add(text);
        Controls.Add(bar);
    }

    /// <summary>What the process answers: the installer's own code, or 1 when it never ran.</summary>
    public int Code { get; private set; } = 1;

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var arrived = new Progress<double>(share =>
        {
            bar.Value = (int)(share * bar.Maximum);
            // The installer brings its own window.
            if (share >= 1) Hide();
        });
        try { Code = await Program.InstallAsync(arguments, arrived, stop.Token); }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            MessageBox.Show(
                Program.T("kritzel could not be downloaded.", "kritzel konnte nicht heruntergeladen werden.") + "\n\n" + exception.GetBaseException().Message,
                "kritzel", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        stop.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) stop.Dispose();
        base.Dispose(disposing);
    }
}
