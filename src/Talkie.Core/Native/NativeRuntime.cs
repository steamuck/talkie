using System.Reflection;
using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>Finds the native libraries that lie beside the program.</summary>
public static class NativeRuntime
{
    static string? _root;
    static readonly Lock Gate = new();

    /// <summary>transcribe.cpp with files of its own; see tools/listen.ps1.</summary>
    public static string ListenFolder { get; private set; } = "";
    /// <summary>llama.cpp. It imports vulkan-1.dll, so without a graphics driver it cannot even be loaded.</summary>
    static string RewriteFolder => Path.Combine(_root!, "vulkan");

    /// <summary>Whether a graphics card may be used and has a driver that can compute.</summary>
    public static bool Graphics { get; private set; }

    static bool VulkanDriverPresent()
    {
        if (!NativeLibrary.TryLoad("vulkan-1.dll", typeof(NativeRuntime).Assembly, DllImportSearchPath.System32, out var h)) return false;
        NativeLibrary.Free(h);
        return true;
    }

    public static void Initialize(string nativeRoot, bool allowGpu)
    {
        lock (Gate)
        {
            if (_root != null) return;
            _root = nativeRoot;
            ListenFolder = Path.Combine(nativeRoot, "listen");
            Graphics = allowGpu && VulkanDriverPresent();
            // OpenMP workers otherwise spin while they wait.
            Environment.SetEnvironmentVariable("OMP_WAIT_POLICY", "PASSIVE");
            // ONNX Runtime needs the Microsoft runtime, but not every computer has it. A newer one of the system goes first.
            foreach (var name in (string[])["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll"])
                if (!NativeLibrary.TryLoad(name, typeof(NativeRuntime).Assembly, DllImportSearchPath.System32, out _)) NativeLibrary.TryLoad(Path.Combine(RewriteFolder, name), out _);
            NativeLibrary.SetDllImportResolver(typeof(NativeRuntime).Assembly, Resolve);
        }
    }

    static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        var file = Path.Combine(name == "transcribe" ? ListenFolder : RewriteFolder, name + ".dll");
        // Absolute paths are loaded with LOAD_WITH_ALTERED_SEARCH_PATH: sibling DLLs resolve from the same folder.
        return File.Exists(file) ? NativeLibrary.Load(file) : 0;
    }
}
