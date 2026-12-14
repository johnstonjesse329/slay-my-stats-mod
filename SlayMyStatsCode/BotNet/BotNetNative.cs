using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// Makes the ONNX Runtime native library resolvable inside the game: the game loads the mod's assemblies by path, and its own
/// probing knows nothing of the mod's folder, so the managed OnnxRuntime assembly is told to take onnxruntime from the folder
/// the mod (and the library) were installed to. Only the managed assembly is touched; nothing is loaded until the first call into it.
/// </summary>
public static class BotNetNative
{
    private static readonly object Gate = new();
    private static bool _installed;
    private static string? _dir;

    /// <summary>The folder the library is taken from, once <see cref="Install"/> ran.</summary>
    public static string? Folder => _dir;

    /// <summary>How the folder was made to win: the resolver, the preload, or both.</summary>
    public static string Mode { get; private set; } = "";

    private static string LibraryFile(string dir) => Path.Combine(dir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "onnxruntime.dll"
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "libonnxruntime.dylib" : "libonnxruntime.so");

    /// <summary>
    /// Once, before the first call into ONNX Runtime. <paramref name="folder"/> defaults to the folder of this assembly (the mod folder).
    /// Sets the resolver (newer ONNX Runtime versions already set their own, which then stays, so this also loads the library by its full path:
    /// a library already loaded by that path is what a later load by name finds).
    /// </summary>
    public static void Install(string? folder = null)
    {
        lock (Gate)
        {
            if (_installed) return;
            string dir = folder ?? Path.GetDirectoryName(typeof(BotNetNative).Assembly.Location) ?? AppContext.BaseDirectory;
            string file = LibraryFile(dir);
            var modes = new List<string>();
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(OrtEnv).Assembly, (name, assembly, searchPath) =>
                    name == "onnxruntime" && File.Exists(file) && NativeLibrary.TryLoad(file, out IntPtr h) ? h : IntPtr.Zero); // zero: the default probing goes on
                modes.Add("resolver");
            }
            catch (InvalidOperationException)
            {
                // the library has set its own resolver; the preload below does the job
            }
            if (File.Exists(file) && NativeLibrary.TryLoad(file, out _)) modes.Add("preload");
            Mode = string.Join("+", modes);
            _dir = dir;
            _installed = true;
        }
    }
}
