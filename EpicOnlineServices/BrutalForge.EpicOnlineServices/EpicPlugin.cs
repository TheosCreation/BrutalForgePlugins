using System.Runtime.InteropServices;
using Brutal.Logging;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.EpicOnlineServices;

/// <summary>Registers Epic Online Services with the player's platform services.</summary>
public sealed class EpicPlugin : IEnginePlugin
{
    /// <summary>Package id in <c>plugin.json</c> and <c>packages.lock.json</c>.</summary>
    public const string Id = "brutalforge.epiconlineservices";
    /// <summary>Native EOS runtime file name for each player runtime.</summary>
    public static string NativeRuntimeFile => OperatingSystem.IsLinux() ? "libEOSSDK-Linux-Shipping.so" : "EOSSDK-Win64-Shipping.dll";
    internal static readonly LogCategory Log = LogCategory.Make("Epic");

    /// <inheritdoc />
    public void Initialize(PluginContext context)
    {
        // Load the SDK from the installed plugin folder first, then beside the player executable.
        NativeLibrary.SetDllImportResolver(typeof(EpicPlugin).Assembly, (name, _, _) =>
        {
            if (name != Eos.Library) return 0;
            foreach (var directory in new[] { context.Directory, AppContext.BaseDirectory })
            {
                var path = Path.Combine(directory, NativeRuntimeFile);
                if (File.Exists(path)) return NativeLibrary.Load(path);
            }
            throw new DllNotFoundException($"{NativeRuntimeFile} was not found. Copy it from the EOS SDK (SDK/Bin) into the installed Epic Online Services plugin folder.");
        });
        EpicServices.Register(new EpicClientFactory());
        context.RegisterPlatformServices(new EpicPlatformAdapter());
    }
}

internal sealed class EpicClientFactory : IEpicClientFactory
{
    public IEpicClient Create(EpicSettings settings, EpicLaunchArguments launch, string productName) => new EpicClient(settings, launch, productName);
}
