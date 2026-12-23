using System.IO;
using System.Runtime.InteropServices;

namespace Kritzel.App.Speech;

/// <summary>
/// The few calls of Intel's OpenVINO that running a finished model on the NPU
/// takes, through its C interface: load, fill the inputs, run, read the outputs.
/// </summary>
internal sealed unsafe class OpenVino : IDisposable
{
    private const string Library = "openvino_c";
    private static string? folder;
    private readonly nint core;

    /// <param name="runtime">The folder with OpenVINO's DLLs.</param>
    /// <param name="cache">Where the NPU's translation of a model is kept; making it takes minutes, reading it seconds.</param>
    public OpenVino(string runtime, string cache)
    {
        if (Interlocked.Exchange(ref folder, Path.GetFullPath(runtime)) is null)
            NativeLibrary.SetDllImportResolver(typeof(OpenVino).Assembly, static (name, _, _) => name == Library
                ? NativeLibrary.Load(Path.Combine(folder!, "openvino_c.dll"), typeof(OpenVino).Assembly, DllImportSearchPath.UseDllDirectoryForDependencies)
                : 0);
        Check(ov_core_create(out core));
        // The driver on the computer translates the model, so OpenVINO's own compiler, a hundred megabytes, stays out of the installer.
        Check(ov_core_set_property(core, "NPU", "NPU_COMPILER_TYPE", "DRIVER"));
        Check(ov_core_set_property(core, "NPU", "CACHE_DIR", cache));
        // Without the weights, which are on the disk already: seventeen megabytes instead of more than a thousand.
        Check(ov_core_set_property(core, "NPU", "CACHE_MODE", "OPTIMIZE_SIZE"));
        // For models this small a second thread waits longer than it works.
        Check(ov_core_set_property(core, "CPU", "INFERENCE_NUM_THREADS", "1"));
    }

    /// <summary>The NPU's name, or null when this computer has none that OpenVINO can use.</summary>
    public string? NpuName()
    {
        if (ov_core_get_property(core, "NPU", "FULL_DEVICE_NAME", out var name) != 0) return null;
        try { return Marshal.PtrToStringUTF8(name); }
        finally { ov_free(name); }
    }

    public Model Load(string path, string device)
    {
        Check(ov_core_compile_model_from_file_unicode(core, path, device, 0, out var compiled));
        Check(ov_compiled_model_create_infer_request(compiled, out var request));
        return new Model(compiled, request);
    }

    public void Dispose() => ov_core_free(core);

    private static void Check(int status)
    {
        if (status == 0) return;
        throw new InvalidOperationException($"OpenVINO ({status}): {Marshal.PtrToStringUTF8(ov_get_last_err_msg())}");
    }

    /// <summary>One model on the NPU with its inputs and outputs, which stay in place from run to run.</summary>
    public sealed class Model(nint compiled, nint request) : IDisposable
    {
        public Span<T> Input<T>(int index) where T : unmanaged
        {
            Check(ov_infer_request_get_input_tensor_by_index(request, (nuint)index, out var tensor));
            return Data<T>(tensor);
        }

        public Span<T> Output<T>(int index) where T : unmanaged
        {
            Check(ov_infer_request_get_output_tensor_by_index(request, (nuint)index, out var tensor));
            return Data<T>(tensor);
        }

        public void Run() => Check(ov_infer_request_infer(request));

        private static Span<T> Data<T>(nint tensor) where T : unmanaged
        {
            try
            {
                Check(ov_tensor_get_byte_size(tensor, out var bytes));
                Check(ov_tensor_data(tensor, out var data));
                return new Span<T>(data, (int)bytes / sizeof(T));
            }
            finally { ov_tensor_free(tensor); }
        }

        public void Dispose()
        {
            ov_infer_request_free(request);
            ov_compiled_model_free(compiled);
        }
    }

    [DllImport(Library)] private static extern int ov_core_create(out nint core);
    [DllImport(Library)] private static extern void ov_core_free(nint core);
    [DllImport(Library)] private static extern nint ov_get_last_err_msg();
    [DllImport(Library)] private static extern void ov_free(nint text);
    // Both take a varying number of arguments in C, which x64 passes like any others.
    [DllImport(Library)] private static extern int ov_core_set_property(nint core, [MarshalAs(UnmanagedType.LPUTF8Str)] string device, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Library)] private static extern int ov_core_compile_model_from_file_unicode(nint core, [MarshalAs(UnmanagedType.LPWStr)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string device, nuint properties, out nint compiled);
    [DllImport(Library)] private static extern int ov_core_get_property(nint core, [MarshalAs(UnmanagedType.LPUTF8Str)] string device, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, out nint value);
    [DllImport(Library)] private static extern int ov_compiled_model_create_infer_request(nint compiled, out nint request);
    [DllImport(Library)] private static extern void ov_compiled_model_free(nint compiled);
    [DllImport(Library)] private static extern int ov_infer_request_infer(nint request);
    [DllImport(Library)] private static extern void ov_infer_request_free(nint request);
    [DllImport(Library)] private static extern int ov_infer_request_get_input_tensor_by_index(nint request, nuint index, out nint tensor);
    [DllImport(Library)] private static extern int ov_infer_request_get_output_tensor_by_index(nint request, nuint index, out nint tensor);
    [DllImport(Library)] private static extern int ov_tensor_get_byte_size(nint tensor, out nuint bytes);
    [DllImport(Library)] private static extern int ov_tensor_data(nint tensor, out void* data);
    [DllImport(Library)] private static extern void ov_tensor_free(nint tensor);
}
