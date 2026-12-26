using System.Reflection;
using System.Runtime.InteropServices;

namespace Talkie.Native;

/// <summary>
/// Chooses which native engine folder to load. The Vulkan build imports vulkan-1.dll statically, so on a
/// machine without a Vulkan driver it cannot even be loaded; those machines get the CPU-only build.
/// </summary>
public static class NativeRuntime
{
    static string? _dir;
    static readonly Lock Gate = new();

    public static string? LoadedFlavor { get; private set; }

    public static bool VulkanDriverPresent()
    {
        if (!NativeLibrary.TryLoad("vulkan-1.dll", typeof(NativeRuntime).Assembly, DllImportSearchPath.System32, out var h)) return false;
        NativeLibrary.Free(h);
        return true;
    }

    public static void Initialize(string nativeRoot, bool allowGpu)
    {
        lock (Gate)
        {
            if (_dir != null) return;
            // The OpenMP workers otherwise spin between audio chunks; sleeping instead halves the CPU use of live speech.
            Environment.SetEnvironmentVariable("OMP_WAIT_POLICY", "PASSIVE");
            var flavor = allowGpu && VulkanDriverPresent() && File.Exists(Path.Combine(nativeRoot, "vulkan", "ggml-vulkan.dll")) ? "vulkan" : "cpu";
            _dir = Path.Combine(nativeRoot, flavor);
            LoadedFlavor = flavor;
            NativeLibrary.SetDllImportResolver(typeof(NativeRuntime).Assembly, Resolve);
        }
    }

    static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (_dir == null) return 0;
        var file = Path.Combine(_dir, name + ".dll");
        // Absolute paths are loaded with LOAD_WITH_ALTERED_SEARCH_PATH: sibling DLLs resolve from the same folder.
        return File.Exists(file) ? NativeLibrary.Load(file) : 0;
    }
}
