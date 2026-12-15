using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Surface;

/// <summary>
/// Dual-mode Windows App Runtime initializer replacing the compile-time auto-initializer.
/// When <c>Microsoft.WindowsAppRuntime.dll</c> sits beside <c>Surface.dll</c> (both thin-assembled
/// matched hosts and self-contained provisioner builds), initializes Undocked RegFree WinRT against
/// <see cref="AppContext.BaseDirectory"/>. Otherwise (the bundled framework-dependent host), runs the
/// standard Dynamic Dependency bootstrapper with <c>OnPackageIdentity_NOOP</c>.
/// </summary>
internal static class HostRuntimeInit
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var baseDir = AppContext.BaseDirectory;
        var localRuntime = Path.Combine(baseDir, "Microsoft.WindowsAppRuntime.dll");
        if (File.Exists(localRuntime))
        {
            InitializeSelfContained(baseDir);
        }
        else
        {
            InitializeFrameworkDependent();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitializeSelfContained(string baseDir)
    {
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", baseDir);
        Environment.SetEnvironmentVariable(
            "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY_PID",
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        WindowsAppRuntime_EnsureIsLoaded();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitializeFrameworkDependent()
    {
        uint majorMinorVersion = global::Microsoft.WindowsAppSDK.Release.MajorMinor;
        string versionTag = global::Microsoft.WindowsAppSDK.Release.VersionTag;
        var minVersion = new global::Microsoft.Windows.ApplicationModel.DynamicDependency.PackageVersion(
            global::Microsoft.WindowsAppSDK.Runtime.Version.UInt64);
        var options = global::Microsoft.Windows.ApplicationModel.DynamicDependency.Bootstrap.InitializeOptions.OnPackageIdentity_NOOP;
        if (!global::Microsoft.Windows.ApplicationModel.DynamicDependency.Bootstrap.TryInitialize(
                majorMinorVersion, versionTag, minVersion, options, out int hr))
        {
            Environment.Exit(hr);
        }
    }

    [DllImport("Microsoft.WindowsAppRuntime.dll", ExactSpelling = true)]
    private static extern int WindowsAppRuntime_EnsureIsLoaded();
}
