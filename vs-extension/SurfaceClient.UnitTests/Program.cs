#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WinUIXamlPreview.Protocol;

namespace WinUIXamlPreview.UnitTests;

/// <summary>
/// Pure-logic unit tests for the extension's discovery code. Each test builds a throwaway project tree under
/// %TEMP% and asserts the decision the production code makes. Prints one PASS/FAIL line per check and a
/// "===== UNIT: N passed, M failed =====" summary; exit code 0 only when every check passes.
/// </summary>
internal static partial class Program
{
    private static int s_pass;
    private static int s_fail;
    private static readonly List<string> s_failures = new();
    private static string s_root = string.Empty;

    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == LogWriterChildArg)
        {
            return LogWriterChild(args[1], args[2], int.Parse(args[3]));
        }

        s_root = Path.Combine(Path.GetTempPath(), "wxp-unit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(s_root);
        try
        {
            Run("HostArch", HostArchTests);
            Run("WasdkVersionDiscovery", WasdkVersionDiscoveryTests);
            Run("ProjectDllLocator", ProjectDllLocatorTests);
            Run("IsWinUiXaml", IsWinUiXamlTests);
            Run("SurfaceResolver", SurfaceResolverTests);
            Run("MatchedHostResolver", MatchedHostResolverTests);
            Run("ThinHost", ThinHostTests);
            Run("LineDecoder", LineDecoderTests);
            Run("XamlSourceMap", XamlSourceMapTests);
            Run("PreviewerSelection", PreviewerSelectionTests);
            Run("MatchedHostBuild", MatchedHostBuildTests);
            Run("MatchedHostPrebuild", MatchedHostPrebuildTests);
            Run("SurfaceIdentity", SurfaceIdentityTests);
            Run("PreviewSettings", PreviewSettingsTests);
            Run("CommandLine", CommandLineTests);
            Run("Session", SessionTests);
            Run("EditorSync", EditorSyncTests);
            Run("ProjectOutputWatcher", ProjectOutputWatcherTests);
            Run("SurfaceHangWatchdog", SurfaceHangWatchdogTests);
            Run("Telemetry", TelemetryTests);
            Run("Logging", LoggingTests);
        }
        finally
        {
            TryDelete(s_root);
            CleanBinStaging();
        }

        foreach (var f in s_failures)
        {
            Console.WriteLine("  FAILED: " + f);
        }
        Console.WriteLine($"===== UNIT: {s_pass} passed, {s_fail} failed =====");
        return s_fail == 0 ? 0 : 1;
    }

    private static void Run(string group, Action body)
    {
        Console.WriteLine($"--- {group}");
        try
        {
            body();
        }
        catch (Exception ex)
        {
            Check($"{group}: no unexpected exception", false, ex.ToString());
        }
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            s_pass++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            s_fail++;
            var line = detail is null ? name : $"{name} ({detail})";
            s_failures.Add(line);
            Console.WriteLine("FAIL " + line);
        }
    }

    private static void Eq<T>(string name, T expected, T actual) =>
        Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected '{expected}', got '{actual}'");

    // ---------------------------------------------------------------- fixtures

    private static void SurfaceHangWatchdogTests()
    {
        var tick = TimeSpan.FromMilliseconds(50);
        var hungAfter = TimeSpan.FromMilliseconds(400);

        // Brief unresponsiveness below the threshold never fires; the clock resets on a good probe.
        var fired = 0;
        var n = 0;
        using (new SurfaceHangWatchdog(() => Interlocked.Increment(ref n) % 4 == 0, _ => Interlocked.Increment(ref fired), tick, hungAfter))
        {
            Thread.Sleep(1500);
        }
        Eq("intermittent stalls under the threshold: not fired", 0, fired);

        // Continuously unresponsive fires exactly once, after the threshold.
        var hung = new System.Collections.Concurrent.ConcurrentQueue<TimeSpan>();
        using (new SurfaceHangWatchdog(() => false, hung.Enqueue, tick, hungAfter))
        {
            WaitFor(() => hung.Count > 0, 5000);
            Thread.Sleep(500);
        }
        Eq("hung: fired once", 1, hung.Count);
        Check("hung: after the threshold", hung.TryPeek(out var after) && after >= hungAfter, $"{after}");

        // Window gone: stop watching, never fire.
        fired = 0;
        var probes = 0;
        using (new SurfaceHangWatchdog(() => { Interlocked.Increment(ref probes); return null; }, _ => Interlocked.Increment(ref fired), tick, hungAfter))
        {
            Thread.Sleep(600);
        }
        Check("window gone: stops probing", probes == 1, $"probes={probes}");
        Eq("window gone: not fired", 0, fired);

        // Disposed: no callback afterwards.
        fired = 0;
        new SurfaceHangWatchdog(() => false, _ => Interlocked.Increment(ref fired), tick, hungAfter).Dispose();
        Thread.Sleep(700);
        Eq("disposed: not fired", 0, fired);

        // PR1: stopped in a debugger is never reported hung; pause/resume are reported once each.
        fired = 0;
        var debugged = true;
        var pausedEvents = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        var responsiveNow = false;
        using (new SurfaceHangWatchdog(() => Volatile.Read(ref responsiveNow), _ => Interlocked.Increment(ref fired), tick, hungAfter,
            () => Volatile.Read(ref debugged), pausedEvents.Enqueue))
        {
            Thread.Sleep(1000);
            Eq("debugger-paused: not fired", 0, fired);
            Volatile.Write(ref responsiveNow, true);
            Check("debugger-paused: resume reported", WaitFor(() => pausedEvents.Count >= 2, 3000));
            Volatile.Write(ref debugged, false);
            Volatile.Write(ref responsiveNow, false);
            Check("debugger detached and hung: fires", WaitFor(() => Volatile.Read(ref fired) > 0, 5000));
        }
        Check("debugger-paused: paused then resumed, once each", pausedEvents.SequenceEqual(new[] { true, false }), string.Join(",", pausedEvents));
        Check("IsProcessDebugged: this process", SurfaceHangWatchdog.IsProcessDebugged(System.Diagnostics.Process.GetCurrentProcess().Id) == System.Diagnostics.Debugger.IsAttached);
        Check("IsProcessDebugged: bogus pid", !SurfaceHangWatchdog.IsProcessDebugged(-1));

        // Real window: responsive while its thread pumps, reported hung once the thread stops pumping.
        using var win = new PumpedWindow();
        hung = new System.Collections.Concurrent.ConcurrentQueue<TimeSpan>();
        using (SurfaceHangWatchdog.Start(win.Hwnd, hung.Enqueue, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1)))
        {
            Thread.Sleep(2000);
            Eq("real window, pumping: not fired", 0, hung.Count);
            win.Stall = true;
            Check("real window, stalled: fired", WaitFor(() => hung.Count > 0, 8000));
        }
    }

    /// <summary>A real top-level window on its own thread that pumps messages until <see cref="Stall"/> is set.</summary>
    private sealed class PumpedWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _created = new();
        private volatile bool _quit;
        public volatile bool Stall;
        public IntPtr Hwnd { get; private set; }

        public PumpedWindow()
        {
            _thread = new Thread(() =>
            {
                Hwnd = CreateWindowEx(0, "STATIC", "hang-watchdog-test", 0, 0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                _created.Set();
                while (!_quit)
                {
                    if (Stall)
                    {
                        Thread.Sleep(50); // not pumping: the window is unresponsive
                        continue;
                    }
                    while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1))
                    {
                        TranslateMessage(ref msg);
                        DispatchMessage(ref msg);
                    }
                    Thread.Sleep(10);
                }
                DestroyWindow(Hwnd);
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _created.Wait(5000);
        }

        public void Dispose()
        {
            Stall = false;
            _quit = true;
            _thread.Join(5000);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    }

    private static void ProjectOutputWatcherTests()
    {
        var quiet = TimeSpan.FromMilliseconds(300);

        Check("no project: no watcher", ProjectOutputWatcher.Create(null, null, quiet, _ => { }, _ => { }) == null);

        // A DLL rebuild settles once (a burst of writes is one event) and reports assetsChanged=false.
        var d = NewDir("pow");
        var csproj = Csproj(d, "App");
        var assets = Write(Path.Combine(d, "obj", "project.assets.json"), "{\"v\":1}");
        var dll = Write(Path.Combine(d, "bin", "x64", "Debug", "App.dll"), "a");
        var events = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using (var w = ProjectOutputWatcher.Create(csproj, dll, quiet, events.Enqueue, _ => { })!)
        {
            Check("watcher created", w != null);
            Check("unchanged at start", !w!.HasChanged);
            for (var i = 0; i < 4; i++) { File.WriteAllText(dll, new string('b', i + 2)); System.Threading.Thread.Sleep(50); }
            WaitFor(() => events.Count > 0, 5000);
            System.Threading.Thread.Sleep(800);
            Eq("dll burst: one settle", 1, events.Count);
            Check("dll burst: assets unchanged", events.TryPeek(out var a) && !a);

            // A restore that changes the graph reports assetsChanged=true.
            while (events.TryDequeue(out _)) { }
            File.WriteAllText(assets, "{\"v\":22}");
            WaitFor(() => events.Count > 0, 5000);
            Check("assets change: assetsChanged", events.TryPeek(out var b) && b);

            // Rewriting identical bytes with the same timestamp isn't a change.
            while (events.TryDequeue(out _)) { }
            var stamp = File.GetLastWriteTimeUtc(assets);
            File.WriteAllText(assets, "{\"v\":22}");
            File.SetLastWriteTimeUtc(assets, stamp);
            System.Threading.Thread.Sleep(1000);
            Eq("touch without change: no settle", 0, events.Count);
        }

        // HasChanged catches a change even when no event is delivered (e.g. after Dispose of the FSW).
        var d2 = NewDir("pow2");
        var csproj2 = Csproj(d2, "App");
        var dll2 = Write(Path.Combine(d2, "bin", "App.dll"), "a");
        using (var w2 = ProjectOutputWatcher.Create(csproj2, dll2, TimeSpan.FromMinutes(5), _ => { }, _ => { })!)
        {
            File.WriteAllText(dll2, "longer");
            Check("HasChanged after DLL rewrite", w2.HasChanged);
        }

        // Not built yet (no obj/bin): the first build that creates them is still seen.
        var d3 = NewDir("pow3");
        var csproj3 = Csproj(d3, "Fresh");
        var fresh = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using (ProjectOutputWatcher.Create(csproj3, null, quiet, fresh.Enqueue, _ => { }))
        {
            Write(Path.Combine(d3, "obj", "project.assets.json"), "{}");
            WaitFor(() => fresh.Count > 0, 5000);
            Check("first restore seen without obj\\", fresh.TryPeek(out var c) && c);
        }

        // A clean that deletes obj\ doesn't kill the watcher: the next restore is still seen.
        var d4 = NewDir("pow4");
        var csproj4 = Csproj(d4, "App");
        var obj4 = Path.Combine(d4, "obj");
        Write(Path.Combine(obj4, "project.assets.json"), "{}");
        var cleaned = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using (ProjectOutputWatcher.Create(csproj4, null, quiet, cleaned.Enqueue, _ => { }))
        {
            Directory.Delete(obj4, recursive: true);
            WaitFor(() => cleaned.Count > 0, 5000);
            while (cleaned.TryDequeue(out _)) { }
            System.Threading.Thread.Sleep(300);
            Write(Path.Combine(obj4, "project.assets.json"), "{\"v\":2}");
            WaitFor(() => cleaned.Count > 0, 5000);
            Check("restore after obj\\ deleted is seen", cleaned.TryPeek(out var e) && e);
        }

        // BB-003: the first build of a never-built project (no bin\) produces a DLL, which is a rebuild.
        var d5 = NewDir("pow5");
        var csproj5 = Csproj(d5, "Unbuilt");
        var built = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using (ProjectOutputWatcher.Create(csproj5, null, quiet, built.Enqueue, _ => { }))
        {
            Write(Path.Combine(d5, "bin", "x64", "Debug", "net8.0", "Unbuilt.dll"), "a");
            WaitFor(() => built.Count > 0, 5000);
            Check("first build of an unbuilt project is seen", built.TryPeek(out var f) && !f);
        }

        // BB-019: building another configuration (a new output folder) is seen too, not only the loaded DLL.
        var d6 = NewDir("pow6");
        var csproj6 = Csproj(d6, "App");
        var dll6 = Write(Path.Combine(d6, "bin", "x64", "Debug", "App.dll"), "a");
        var config = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using (ProjectOutputWatcher.Create(csproj6, dll6, quiet, config.Enqueue, _ => { }))
        {
            Write(Path.Combine(d6, "bin", "x64", "Release", "App.dll"), "b");
            WaitFor(() => config.Count > 0, 5000);
            Check("first build of another configuration is seen", config.TryPeek(out var g) && !g);
        }
    }

    private static bool WaitFor(Func<bool> cond, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < ms) System.Threading.Thread.Sleep(25);
        return cond();
    }

    private static string NewDir(string name)
    {
        var d = Path.Combine(s_root, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Csproj(string dir, string name, string body = "") =>
        Write(Path.Combine(dir, name + ".csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\">{body}</Project>");

    private static string PkgRef(string version) =>
        $"<ItemGroup><PackageReference Include=\"Microsoft.WindowsAppSDK\" Version=\"{version}\" /></ItemGroup>";

    // obj\project.assets.json with package libraries; hasPri adds a .pri to the package's files.
    private static string Assets(string dir, params (string Lib, bool HasPri)[] libs) =>
        Write(Path.Combine(dir, "obj", "project.assets.json"), "{\"version\":3,\"libraries\":{" + string.Join(",", libs.Select(l =>
            $"\"{l.Lib}\":{{\"type\":\"package\",\"files\":[\"lib/net8.0/x.dll\"{(l.HasPri ? ",\"lib/net8.0/x.pri\"" : "")}]}}")) + "}}");

    private static string Page(string dir, string name = "MainPage.xaml", string markup =
        "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />") =>
        Write(Path.Combine(dir, name), markup);

    /// <summary>Minimal PE image: MZ + e_lfanew → "PE\0\0" + IMAGE_FILE_HEADER.Machine.</summary>
    private static byte[] Pe(ushort machine, int peOffset = 0x80)
    {
        var b = new byte[Math.Max(peOffset + 64, 0x100)];
        b[0] = (byte)'M';
        b[1] = (byte)'Z';
        BitConverter.GetBytes(peOffset).CopyTo(b, 0x3C);
        b[peOffset] = (byte)'P';
        b[peOffset + 1] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(b, peOffset + 4);
        return b;
    }

    /// <summary>I386 PE32 with one section holding a CLR header whose Flags are <paramref name="corFlags"/>.</summary>
    private static byte[] ManagedI386Pe(uint corFlags)
    {
        var b = new byte[0x400];
        Pe(HostArch.MachineI386).CopyTo(b, 0);
        const int pe = 0x80, optional = pe + 24, table = optional + 0xE0;
        BitConverter.GetBytes((ushort)1).CopyTo(b, pe + 6);
        BitConverter.GetBytes((ushort)0xE0).CopyTo(b, pe + 20);
        BitConverter.GetBytes((ushort)0x10b).CopyTo(b, optional);
        BitConverter.GetBytes(0x2008u).CopyTo(b, optional + 96 + (14 * 8));
        BitConverter.GetBytes(0x200u).CopyTo(b, table + 8);
        BitConverter.GetBytes(0x2000u).CopyTo(b, table + 12);
        BitConverter.GetBytes(0x200u).CopyTo(b, table + 16);
        BitConverter.GetBytes(0x200u).CopyTo(b, table + 20);
        BitConverter.GetBytes(corFlags).CopyTo(b, 0x200 + 8 + 16);
        return b;
    }

    private static string WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static bool HasDir(IEnumerable<string> dirs, string dir) =>
        dirs.Any(d => string.Equals(d.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    private static void SetTime(string path, int minutesAgo) =>
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // best effort
        }
    }

    private static ushort ForeignMachine => HostArch.Machine == HostArch.MachineArm64 ? HostArch.MachineAmd64 : HostArch.MachineArm64;

    // ---------------------------------------------------------------- HostArch

    private static void HostArchTests()
    {
        var d = NewDir("arch");
        Eq("ReadMachine: AMD64 header", (ushort?)HostArch.MachineAmd64, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "a.dll"), Pe(HostArch.MachineAmd64))));
        Eq("ReadMachine: ARM64 header", (ushort?)HostArch.MachineArm64, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "b.dll"), Pe(HostArch.MachineArm64))));
        Eq("ReadMachine: I386 header (non-default e_lfanew)", (ushort?)HostArch.MachineI386, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "c.dll"), Pe(HostArch.MachineI386, 0xC0))));
        Eq("ReadMachine: missing file -> null", (ushort?)null, HostArch.ReadMachine(Path.Combine(d, "nope.dll")));
        Eq("ReadMachine: too short -> null", (ushort?)null, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "short.dll"), new byte[] { (byte)'M', (byte)'Z', 0, 0 })));

        var noMz = Pe(HostArch.MachineAmd64);
        noMz[0] = (byte)'X';
        Eq("ReadMachine: no MZ -> null", (ushort?)null, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "nomz.dll"), noMz)));

        var badPe = Pe(HostArch.MachineAmd64);
        badPe[0x81] = (byte)'X';
        Eq("ReadMachine: bad PE signature -> null", (ushort?)null, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "badpe.dll"), badPe)));

        var negOffset = Pe(HostArch.MachineAmd64);
        BitConverter.GetBytes(-4).CopyTo(negOffset, 0x3C);
        Eq("ReadMachine: negative e_lfanew -> null", (ushort?)null, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "neg.dll"), negOffset)));

        var pastEnd = Pe(HostArch.MachineAmd64);
        BitConverter.GetBytes(pastEnd.Length - 2).CopyTo(pastEnd, 0x3C);
        Eq("ReadMachine: e_lfanew past end -> null", (ushort?)null, HostArch.ReadMachine(WriteBytes(Path.Combine(d, "past.dll"), pastEnd)));

        Check("CanHostLoad: native machine", HostArch.CanHostLoad(WriteBytes(Path.Combine(d, "native.dll"), Pe(HostArch.Machine))));
        Check("CanHostLoad: I386 (AnyCPU IL) loads anywhere", HostArch.CanHostLoad(Path.Combine(d, "c.dll")));
        Check("CanHostLoad: foreign machine refused", !HostArch.CanHostLoad(WriteBytes(Path.Combine(d, "foreign.dll"), Pe(ForeignMachine))));
        Check("CanHostLoad: unreadable header -> permissive", HostArch.CanHostLoad(Path.Combine(d, "short.dll")));

        // BB-024: I386 managed images are told apart by their CLR header flags.
        var x86Only = WriteBytes(Path.Combine(d, "x86only.dll"), ManagedI386Pe(0x1 | 0x2));
        var anyCpu = WriteBytes(Path.Combine(d, "anycpu.dll"), ManagedI386Pe(0x1));
        var prefer32 = WriteBytes(Path.Combine(d, "prefer32.dll"), ManagedI386Pe(0x1 | 0x2 | 0x20000));
        Check("IsX86Only: 32BITREQUIRED", HostArch.IsX86Only(x86Only));
        Check("IsX86Only: AnyCPU -> false", !HostArch.IsX86Only(anyCpu));
        Check("IsX86Only: AnyCPU prefer-32-bit -> false", !HostArch.IsX86Only(prefer32));
        Check("IsX86Only: minimal header -> false", !HostArch.IsX86Only(Path.Combine(d, "c.dll")));
        Check("CanHostLoad: x86-only refused", !HostArch.CanHostLoad(x86Only));
        Check("CanHostLoad: AnyCPU managed loads", HostArch.CanHostLoad(anyCpu));
        Eq("MismatchedArch: x86-only", "x86", HostArch.MismatchedArch(x86Only));
        Eq("MismatchedArch: foreign machine", HostArch.IsArm64 ? "x64" : "ARM64", HostArch.MismatchedArch(Path.Combine(d, "foreign.dll")));
        Eq("MismatchedArch: loadable -> null", (string?)null, HostArch.MismatchedArch(anyCpu));
        Eq("MismatchedArch: null path -> null", (string?)null, HostArch.MismatchedArch(null));

        Eq("Platform/Rid/SurfaceDirName agree",
            HostArch.IsArm64 ? "ARM64|win-arm64|Surface-arm64" : "x64|win-x64|Surface",
            $"{HostArch.Platform}|{HostArch.Rid}|{HostArch.SurfaceDirName}");

        var ext = NewDir("ext");
        Eq("BundledSurfaceDir: nothing -> null", (string?)null, HostArch.BundledSurfaceDir(ext));
        Directory.CreateDirectory(Path.Combine(ext, HostArch.SurfaceDirName));
        Eq("BundledSurfaceDir: native dir without Surface.exe -> null", (string?)null, HostArch.BundledSurfaceDir(ext));
        if (HostArch.SurfaceDirName != "Surface")
        {
            Write(Path.Combine(ext, "Surface", "Surface.exe"), "x");
            Eq("BundledSurfaceDir: falls back to Surface\\", Path.Combine(ext, "Surface"), HostArch.BundledSurfaceDir(ext));
        }
        Write(Path.Combine(ext, HostArch.SurfaceDirName, "Surface.exe"), "x");
        Eq("BundledSurfaceDir: prefers native dir", Path.Combine(ext, HostArch.SurfaceDirName), HostArch.BundledSurfaceDir(ext));
    }

    // ---------------------------------------------------------------- WasdkVersionDiscovery

    private static void WasdkVersionDiscoveryTests()
    {
        Eq("null path -> NotFound", WasdkVersionSource.NotFound, WasdkVersionDiscovery.Discover(null).Source);
        Eq("whitespace path -> NotFound", WasdkVersionSource.NotFound, WasdkVersionDiscovery.Discover("   ").Source);
        Eq("nonexistent path -> NotFound", WasdkVersionSource.NotFound, WasdkVersionDiscovery.Discover(Path.Combine(s_root, "no", "where", "x.xaml")).Source);

        // No project at all (isolated volume-root-free tree: s_root itself has no csproj).
        var bare = NewDir("bare");
        var r = WasdkVersionDiscovery.Discover(Page(bare));
        Check("no csproj -> NotFound", !r.Found && r.Source == WasdkVersionSource.NotFound, $"{r.Source} {r.Version}");

        // csproj PackageReference only.
        var p1 = NewDir("csproj-only");
        Csproj(p1, "App1", PkgRef("1.6.250108002"));
        r = WasdkVersionDiscovery.Discover(Page(p1));
        Eq("csproj PackageReference version", "1.6.250108002", r.Version);
        Eq("csproj PackageReference source", WasdkVersionSource.CsprojPackageReference, r.Source);

        // Page in a sub-folder still finds the owning csproj.
        var sub = Page(Path.Combine(p1, "Views", "Deep"), "Sub.xaml");
        Eq("nested page walks up to csproj", "1.6.250108002", WasdkVersionDiscovery.Discover(sub).Version);
        Eq("FindOwningCsproj from nested page", Path.Combine(p1, "App1.csproj"), WasdkVersionDiscovery.FindOwningCsproj(sub));

        // BB-066: several csproj in one folder -> the restored one beats an alphabetically-earlier decoy.
        var multi = NewDir("multi-csproj");
        Csproj(multi, "Aaa.Decoy", "");
        Csproj(multi, "RealApp", PkgRef("1.7.1"));
        Write(Path.Combine(multi, "obj", "RealApp.csproj.nuget.g.props"), "<Project />");
        Eq("multi csproj picks restored", Path.Combine(multi, "RealApp.csproj"), ProjectDllLocator.FindOwningCsproj(Page(multi)));

        // ...and with nothing restored, the one named after the folder.
        var named = Path.Combine(NewDir("named"), "Named");
        Csproj(named, "Aaa", "");
        Csproj(named, "Named", "");
        Eq("multi csproj picks folder-named", Path.Combine(named, "Named.csproj"), ProjectDllLocator.FindOwningCsproj(Page(named)));

        // A linked page (outside the project tree) uses the owner Visual Studio reported; null forgets it.
        var shared = NewDir("shared-xaml");
        var linked = Page(shared, "Linked.xaml");
        ProjectDllLocator.RememberOwner(linked, Path.Combine(p1, "App1.csproj"));
        Eq("remembered owner wins", Path.Combine(p1, "App1.csproj"), ProjectDllLocator.FindOwningCsproj(linked));
        Eq("remembered owner drives WASDK discovery", "1.6.250108002", WasdkVersionDiscovery.Discover(linked).Version);
        ProjectDllLocator.RememberOwner(linked, null);
        Eq("forgotten owner -> walk-up", null, ProjectDllLocator.FindOwningCsproj(linked));

        // Central package management (Include and Update forms, attribute and child <Version>).
        var cpm = NewDir("cpm");
        Write(Path.Combine(cpm, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Include=\"Microsoft.WindowsAppSDK\" Version=\" 2.2.5 \" /></ItemGroup></Project>");
        var cpmProj = Path.Combine(cpm, "src", "App");
        Csproj(cpmProj, "App", "<ItemGroup><PackageReference Include=\"Microsoft.WindowsAppSDK\" /></ItemGroup>");
        r = WasdkVersionDiscovery.Discover(Page(cpmProj));
        Eq("Directory.Packages.props (walked up, trimmed)", "2.2.5", r.Version);
        Eq("Directory.Packages.props source", WasdkVersionSource.DirectoryPackagesProps, r.Source);

        var cpm2 = NewDir("cpm-update");
        Write(Path.Combine(cpm2, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Update=\"Microsoft.WindowsAppSDK\"><Version>2.0.1</Version></PackageVersion></ItemGroup></Project>");
        Csproj(cpm2, "App");
        Eq("Directory.Packages.props Update= + child <Version>", "2.0.1", WasdkVersionDiscovery.Discover(Page(cpm2)).Version);

        // project.assets.json wins over everything; Foundation sub-package must not be mistaken for the metapackage.
        var assets = NewDir("assets");
        Write(Path.Combine(assets, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Include=\"Microsoft.WindowsAppSDK\" Version=\"2.0.0\" /></ItemGroup></Project>");
        Csproj(assets, "App", PkgRef("1.0.0"));
        Write(Path.Combine(assets, "obj", "project.assets.json"),
            "{ \"version\": 3, \"libraries\": { " +
            "\"Microsoft.WindowsAppSDK.Foundation/9.9.9\": { \"type\": \"package\" }, " +
            "\"microsoft.windowsappsdk/2.2.7\": { \"type\": \"package\" } } }");
        r = WasdkVersionDiscovery.Discover(Page(assets));
        Eq("project.assets.json resolved version wins", "2.2.7", r.Version);
        Eq("project.assets.json source", WasdkVersionSource.ProjectAssetsJson, r.Source);

        // Assets file without the metapackage (only Foundation) falls through to the next source.
        var foundationOnly = NewDir("assets-foundation-only");
        Csproj(foundationOnly, "App", PkgRef("1.7.0"));
        Write(Path.Combine(foundationOnly, "obj", "project.assets.json"),
            "{ \"libraries\": { \"Microsoft.WindowsAppSDK.Foundation/9.9.9\": {} } }");
        r = WasdkVersionDiscovery.Discover(Page(foundationOnly));
        Check("assets with only Foundation falls through to csproj", r.Version == "1.7.0" && r.Source == WasdkVersionSource.CsprojPackageReference, $"{r.Source} {r.Version}");

        // Malformed sources fall through instead of throwing.
        var bad = NewDir("malformed");
        Write(Path.Combine(bad, "Directory.Packages.props"), "<Project><ItemGroup>");
        Csproj(bad, "App", PkgRef("1.5.0"));
        Write(Path.Combine(bad, "obj", "project.assets.json"), "{ not json");
        r = WasdkVersionDiscovery.Discover(Page(bad));
        Check("malformed assets + props fall through to csproj", r.Version == "1.5.0" && r.Source == WasdkVersionSource.CsprojPackageReference, $"{r.Source} {r.Version}");

        var badProj = NewDir("malformed-csproj");
        Write(Path.Combine(badProj, "App.csproj"), "<Project <<<");
        r = WasdkVersionDiscovery.Discover(Page(badProj));
        Check("malformed csproj -> NotFound (no throw)", !r.Found, $"{r.Source} {r.Version}");

        // Non-WinUI project.
        var wpf = NewDir("wpf");
        Csproj(wpf, "Wpf", "<PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>");
        Check("project without WASDK -> NotFound", !WasdkVersionDiscovery.Discover(Page(wpf)).Found);

        // WinUI Gallery layout: BaseIntermediateOutputPath=obj\$(MSBuildProjectName)\ puts the assets one level down.
        var perProject = NewDir("assets-per-project");
        Csproj(perProject, "Gallery", PkgRef("$(WindowsAppSdkPackageVersion)"));
        Write(Path.Combine(perProject, "obj", "Gallery", "project.assets.json"),
            "{ \"libraries\": { \"Microsoft.WindowsAppSDK/2.5.4-experimental\": { \"type\": \"package\" } } }");
        r = WasdkVersionDiscovery.Discover(Page(perProject));
        Check("assets under obj\\<ProjectName>\\ found", r.Version == "2.5.4-experimental" && r.Source == WasdkVersionSource.ProjectAssetsJson, $"{r.Source} {r.Version}");

        // Unrestored: the declared $(Property) is expanded through Directory.Build.props -> parent props -> imported props.
        var gallery = NewDir("gallery");
        Write(Path.Combine(gallery, "Directory.Build.props"),
            "<Project><Import Project=\"standalone.props\" Condition=\"'$(IsInWinUIRepo)' != 'true'\" /></Project>");
        Write(Path.Combine(gallery, "standalone.props"),
            "<Project><PropertyGroup><WasdkVer>2.5.4-experimental</WasdkVer>" +
            "<WindowsAppSdkPackageVersion>$(WasdkVer)</WindowsAppSdkPackageVersion></PropertyGroup></Project>");
        var galleryProj = Path.Combine(gallery, "WinUIGallery");
        Write(Path.Combine(galleryProj, "Directory.Build.props"),
            "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />" +
            "<PropertyGroup Condition=\"'$(WindowsAppSdkPackageVersion)' == ''\"><WindowsAppSdkPackageVersion>1.0.0</WindowsAppSdkPackageVersion></PropertyGroup></Project>");
        Csproj(galleryProj, "WinUIGallery", PkgRef("$(WindowsAppSdkPackageVersion)"));
        r = WasdkVersionDiscovery.Discover(Page(galleryProj));
        Check("$(Property) expanded via props chain (conditional default doesn't override)",
            r.Version == "2.5.4-experimental" && r.Source == WasdkVersionSource.CsprojPackageReference, $"{r.Source} {r.Version}");

        // CPM version as a property defined in the csproj.
        var cpmProp = NewDir("cpm-prop");
        Write(Path.Combine(cpmProp, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Include=\"Microsoft.WindowsAppSDK\" Version=\"$(WasdkVersion)\" /></ItemGroup></Project>");
        Csproj(cpmProp, "App", "<PropertyGroup><WasdkVersion>2.4.0</WasdkVersion></PropertyGroup>");
        Eq("Directory.Packages.props $(Property) expanded", "2.4.0", WasdkVersionDiscovery.Discover(Page(cpmProp)).Version);

        // An expression we can't evaluate is Unresolved — never returned as the version.
        var unresolved = NewDir("unresolved");
        Csproj(unresolved, "App", PkgRef("$(SetByTheCommandLine)"));
        r = WasdkVersionDiscovery.Discover(Page(unresolved));
        Check("unexpandable $(Property) -> Unresolved, no version", !r.Found && r.Source == WasdkVersionSource.Unresolved, $"{r.Source} {r.Version}");
        var range = NewDir("range");
        Csproj(range, "App", PkgRef("[1.6.0,)"));
        Check("version range -> Unresolved", WasdkVersionDiscovery.Discover(Page(range)).Source == WasdkVersionSource.Unresolved);

        // BB PJ6: a csproj VersionOverride beats the central PackageVersion (attribute and child-element forms).
        var vo = NewDir("cpm-override");
        Write(Path.Combine(vo, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Include=\"Microsoft.WindowsAppSDK\" Version=\"2.2.5\" /></ItemGroup></Project>");
        Csproj(vo, "App", "<ItemGroup><PackageReference Include=\"Microsoft.WindowsAppSDK\" VersionOverride=\"1.6.250108002\" /></ItemGroup>");
        r = WasdkVersionDiscovery.Discover(Page(vo));
        Check("VersionOverride beats Directory.Packages.props", r.Version == "1.6.250108002" && r.Source == WasdkVersionSource.CsprojPackageReference, $"{r.Source} {r.Version}");
        Csproj(vo, "App", "<ItemGroup><PackageReference Include=\"Microsoft.WindowsAppSDK\"><VersionOverride>1.7.1</VersionOverride></PackageReference></ItemGroup>");
        Eq("VersionOverride child element", "1.7.1", WasdkVersionDiscovery.Discover(Page(vo)).Version);

        // BB PJ7: a page whose nearest project is a .vcxproj never borrows an ancestor C# project.
        var cppRoot = NewDir("cpp-under-cs");
        Csproj(cppRoot, "Outer", PkgRef("1.6.0"));
        var cppDir = Path.Combine(cppRoot, "Native");
        Write(Path.Combine(cppDir, "Native.vcxproj"), "<Project><ItemGroup><PackageReference Include=\"Microsoft.WindowsAppSDK\" /></ItemGroup></Project>");
        WriteBytes(Path.Combine(cppRoot, "bin", "Debug", "Outer.dll"), Pe(HostArch.Machine));
        var cppPage = Page(cppDir);
        Eq("vcxproj page: no owning csproj", (string?)null, ProjectDllLocator.FindOwningCsproj(cppPage));
        Eq("vcxproj page: no ancestor user DLL", (string?)null, ProjectDllLocator.FindUserDll(cppPage));
        Eq("vcxproj page: nearest non-C# project reported", Path.Combine(cppDir, "Native.vcxproj"), ProjectDllLocator.NearestNonCsharpProject(cppPage));
        Check("vcxproj page: no ancestor WASDK version", !WasdkVersionDiscovery.Discover(cppPage).Found);

        // BB PJ10: a project path (solution prebuild) resolves to itself, not a sibling that wins PickCsproj.
        var sib = NewDir("sibling-csproj");
        Csproj(sib, "Aaa.Lib", PkgRef("1.6.0"));
        Csproj(sib, "Zzz.App", PkgRef("1.7.0"));
        Write(Path.Combine(sib, "obj", "Aaa.Lib.csproj.nuget.g.props"), "<Project />");
        var zzz = Path.Combine(sib, "Zzz.App.csproj");
        Eq("csproj path owns itself", zzz, ProjectDllLocator.FindOwningCsproj(zzz));
        Eq("csproj path discovers its own version", "1.7.0", WasdkVersionDiscovery.Discover(zzz).Version);
    }

    // ---------------------------------------------------------------- ProjectDllLocator

    private static void ProjectDllLocatorTests()
    {
        Eq("FindUserDll: null -> null", (string?)null, ProjectDllLocator.FindUserDll(null));

        var noBin = NewDir("nobin");
        Csproj(noBin, "MyApp");
        Eq("FindUserDll: no bin -> null", (string?)null, ProjectDllLocator.FindUserDll(Page(noBin)));

        var empty = NewDir("emptybin");
        Csproj(empty, "MyApp");
        Directory.CreateDirectory(Path.Combine(empty, "bin", "Debug"));
        WriteBytes(Path.Combine(empty, "bin", "Debug", "Other.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: only other assemblies -> null", (string?)null, ProjectDllLocator.FindUserDll(Page(empty)));

        // Name comes from the csproj file name; newest wins.
        var p = NewDir("newest");
        Csproj(p, "MyApp");
        var older = WriteBytes(Path.Combine(p, "bin", "x64", "Debug", "net8.0-windows10.0.19041.0", "MyApp.dll"), Pe(HostArch.Machine));
        var newer = WriteBytes(Path.Combine(p, "bin", "x64", "Release", "net8.0-windows10.0.19041.0", "MyApp.dll"), Pe(HostArch.Machine));
        SetTime(older, 30);
        SetTime(newer, 5);
        var page = Page(p);
        Eq("FindUserDll: newest build", newer, ProjectDllLocator.FindUserDll(page));
        Check("NeedsPackagedIdentity: unpackaged builds -> false", !ProjectDllLocator.NeedsPackagedIdentity(Path.Combine(p, "MyApp.csproj")));

        // Prefers the build the host can load even if a foreign-arch build is newer.
        var a = NewDir("arch-pref");
        Csproj(a, "MyApp");
        var native = WriteBytes(Path.Combine(a, "bin", "native", "MyApp.dll"), Pe(HostArch.Machine));
        var foreign = WriteBytes(Path.Combine(a, "bin", "foreign", "MyApp.dll"), Pe(ForeignMachine));
        SetTime(native, 30);
        SetTime(foreign, 1);
        Eq("FindUserDll: prefers host-loadable arch over newer foreign arch", native, ProjectDllLocator.FindUserDll(Page(a)));

        var onlyForeign = NewDir("arch-only-foreign");
        Csproj(onlyForeign, "MyApp");
        var f1 = WriteBytes(Path.Combine(onlyForeign, "bin", "f", "MyApp.dll"), Pe(ForeignMachine));
        Eq("FindUserDll: only foreign arch -> still returns newest", f1, ProjectDllLocator.FindUserDll(Page(onlyForeign)));

        // Prefers an unpackaged build over a slightly newer packaged (AppxManifest.xml) one...
        var pk = NewDir("packaged-pref");
        Csproj(pk, "MyApp");
        var unpackaged = WriteBytes(Path.Combine(pk, "bin", "unpkg", "MyApp.dll"), Pe(HostArch.Machine));
        var packaged = WriteBytes(Path.Combine(pk, "bin", "pkg", "MyApp.dll"), Pe(HostArch.Machine));
        Write(Path.Combine(pk, "bin", "pkg", "AppxManifest.xml"), "<Package/>");
        SetTime(unpackaged, 4);
        SetTime(packaged, 1);
        Eq("FindUserDll: prefers unpackaged over newer packaged", unpackaged, ProjectDllLocator.FindUserDll(Page(pk)));
        Check("IsPackagedBuild: AppxManifest.xml next to dll", ProjectDllLocator.IsPackagedBuild(packaged));
        Check("IsPackagedBuild: no manifest", !ProjectDllLocator.IsPackagedBuild(unpackaged));
        Check("NeedsPackagedIdentity: mixed -> false", !ProjectDllLocator.NeedsPackagedIdentity(Path.Combine(pk, "MyApp.csproj")));

        // ...but BB PJ8: never a stale one over a fresh packaged build.
        SetTime(unpackaged, 30 * 24 * 60);
        Eq("FindUserDll: stale unpackaged loses to fresh packaged", packaged, ProjectDllLocator.FindUserDll(Page(pk)));
        Check("NeedsPackagedIdentity: fresh packaged chosen -> true", ProjectDllLocator.NeedsPackagedIdentity(Path.Combine(pk, "MyApp.csproj")));

        var onlyPk = NewDir("packaged-only");
        Csproj(onlyPk, "MyApp");
        var pkOnly = WriteBytes(Path.Combine(onlyPk, "bin", "pkg", "MyApp.dll"), Pe(HostArch.Machine));
        Write(Path.Combine(onlyPk, "bin", "pkg", "AppxManifest.xml"), "<Package/>");
        Eq("FindUserDll: only packaged -> returns it", pkOnly, ProjectDllLocator.FindUserDll(Page(onlyPk)));
        Check("NeedsPackagedIdentity: all packaged -> true", ProjectDllLocator.NeedsPackagedIdentity(Path.Combine(onlyPk, "MyApp.csproj")));
        Check("NeedsPackagedIdentity: no bin -> false", !ProjectDllLocator.NeedsPackagedIdentity(Path.Combine(noBin, "MyApp.csproj")));

        // App.xaml lookup.
        var app = NewDir("appxaml");
        Csproj(app, "MyApp");
        var nested = Page(Path.Combine(app, "Views"));
        Eq("FindAppXaml: none -> null", (string?)null, ProjectDllLocator.FindAppXaml(nested));
        var appXaml = Write(Path.Combine(app, "App.xaml"), "<Application/>");
        Eq("FindAppXaml: next to csproj", appXaml, ProjectDllLocator.FindAppXaml(nested));
        Eq("FindAppXaml: null -> null", (string?)null, ProjectDllLocator.FindAppXaml(null));

        // BB-008: custom AssemblyName (literal, or via Directory.Build.props), artifacts output, moved App.xaml.
        var asm = NewDir("asmname");
        Csproj(asm, "OddAsmName", "<PropertyGroup><AssemblyName>Renamed.Assembly</AssemblyName></PropertyGroup>");
        var renamed = WriteBytes(Path.Combine(asm, "bin", "x64", "Debug", "Renamed.Assembly.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: custom AssemblyName", renamed, ProjectDllLocator.FindUserDll(Page(asm)));

        var asmProps = NewDir("asmname-props");
        Write(Path.Combine(asmProps, "Directory.Build.props"), "<Project><PropertyGroup><AssemblyName>Contoso.$(MSBuildProjectName)</AssemblyName></PropertyGroup></Project>");
        var asmProj = Path.Combine(asmProps, "src", "App");
        Csproj(asmProj, "App");
        var propsDll = WriteBytes(Path.Combine(asmProj, "bin", "Debug", "Contoso.App.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: AssemblyName from Directory.Build.props", propsDll, ProjectDllLocator.FindUserDll(Page(asmProj)));

        // BB PJ3: commented-out AssemblyName is ignored; conditions are honored (last applying definition wins).
        var asmCsproj = Path.Combine(NewDir("asmname-xml"), "Real.csproj");
        Write(asmCsproj, "<Project><!-- <PropertyGroup><AssemblyName>Commented</AssemblyName></PropertyGroup> --></Project>");
        Eq("AssemblyNameFor: commented-out AssemblyName ignored", "Real", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><PropertyGroup Condition=\"'$(Configuration)' == 'Release'\"><AssemblyName>RelName</AssemblyName></PropertyGroup>" +
            "<PropertyGroup><AssemblyName>Plain</AssemblyName></PropertyGroup></Project>");
        Eq("AssemblyNameFor: non-applying conditioned (earlier) ignored", "Plain", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><PropertyGroup><AssemblyName>Plain</AssemblyName></PropertyGroup>" +
            "<PropertyGroup><AssemblyName Condition=\"'$(Configuration)' != 'Debug'\">RelName</AssemblyName>" +
            "<AssemblyName Condition=\"'$(Platform)' == 'x64'\">Unknowable</AssemblyName></PropertyGroup></Project>");
        Eq("AssemblyNameFor: non-applying / unevaluable later conditions don't override", "Plain", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><PropertyGroup><AssemblyName>Plain</AssemblyName></PropertyGroup>" +
            "<PropertyGroup Condition=\"'$(Configuration)'=='Debug'\"><AssemblyName>DebugName</AssemblyName></PropertyGroup></Project>");
        Eq("AssemblyNameFor: applying Debug condition overrides", "DebugName", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><PropertyGroup><AssemblyName Condition=\"'$(AssemblyName)' == ''\">Defaulted</AssemblyName></PropertyGroup></Project>");
        Eq("AssemblyNameFor: '$(AssemblyName)' == '' default applies", "Defaulted", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><PropertyGroup><AssemblyName Condition=\"Exists('x')\">OnlyConditioned</AssemblyName></PropertyGroup></Project>");
        Eq("AssemblyNameFor: lone unevaluable condition is a fallback", "OnlyConditioned", ProjectDllLocator.AssemblyNameFor(asmCsproj));

        var art = NewDir("artifacts");
        Write(Path.Combine(art, "Directory.Build.props"), "<Project><PropertyGroup><UseArtifactsOutput>true</UseArtifactsOutput></PropertyGroup></Project>");
        var artProj = Path.Combine(art, "src", "OddArtifacts");
        Csproj(artProj, "OddArtifacts");
        var artDll = WriteBytes(Path.Combine(art, "artifacts", "bin", "OddArtifacts", "debug_win-x64", "OddArtifacts.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: artifacts output", artDll, ProjectDllLocator.FindUserDll(Page(artProj)));
        Check("OutputDirs: artifacts dir listed before it exists",
            ProjectDllLocator.OutputDirs(Path.Combine(artProj, "OddArtifacts.csproj")).Contains(Path.Combine(art, "artifacts", "bin", "OddArtifacts")));

        // BB PJ2: BaseOutputPath from Directory.Build.props, relative to the props file and relative to the project.
        var outProps = NewDir("outpath-props");
        Write(Path.Combine(outProps, "Directory.Build.props"),
            "<Project><PropertyGroup><BaseOutputPath>$(MSBuildThisFileDirectory)out\\$(MSBuildProjectName)\\</BaseOutputPath></PropertyGroup></Project>");
        var outProj = Path.Combine(outProps, "src", "Widgets");
        Csproj(outProj, "Widgets");
        var outDll = WriteBytes(Path.Combine(outProps, "out", "Widgets", "Debug", "Widgets.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: BaseOutputPath via $(MSBuildThisFileDirectory) in Directory.Build.props", outDll, ProjectDllLocator.FindUserDll(Page(outProj)));
        var relProps = NewDir("outpath-props-rel");
        Write(Path.Combine(relProps, "Directory.Build.props"), "<Project><PropertyGroup><OutputPath>..\\..\\build\\</OutputPath></PropertyGroup></Project>");
        var relProj = Path.Combine(relProps, "src", "Gadgets");
        Csproj(relProj, "Gadgets");
        var relDll = WriteBytes(Path.Combine(relProps, "build", "Gadgets.dll"), Pe(HostArch.Machine));
        Eq("FindUserDll: relative OutputPath in Directory.Build.props resolves from the project", relDll, ProjectDllLocator.FindUserDll(Page(relProj)));

        // PJ2 regression: the project's own OutputPath wins over the props one (the csproj is evaluated later), so a
        // newer but stale DLL in the props folder isn't picked; the $(MSBuildThisFileDirectory) match is case-insensitive.
        var ownOut = NewDir("outpath-own");
        Write(Path.Combine(ownOut, "Directory.Build.props"), "<Project><PropertyGroup><OutputPath>$(msbuildthisfiledirectory)shared\\</OutputPath></PropertyGroup></Project>");
        var ownProj = Path.Combine(ownOut, "src", "Mine");
        Csproj(ownProj, "Mine", "<PropertyGroup><OutputPath>mine\\</OutputPath></PropertyGroup>");
        var ownDll = WriteBytes(Path.Combine(ownProj, "mine", "Mine.dll"), Pe(HostArch.Machine));
        var staleShared = WriteBytes(Path.Combine(ownOut, "shared", "Mine.dll"), Pe(HostArch.Machine));
        SetTime(ownDll, 60);
        Eq("FindUserDll: project OutputPath beats a newer DLL in the props OutputPath", ownDll, ProjectDllLocator.FindUserDll(Page(ownProj)));
        Check("OutputDirs: overridden props OutputPath isn't searched",
            !HasDir(ProjectDllLocator.OutputDirs(Path.Combine(ownProj, "Mine.csproj")), Path.GetDirectoryName(staleShared)!));
        Csproj(ownProj, "Mine");
        Eq("FindUserDll: lower-case $(msbuildthisfiledirectory) in props resolves", staleShared, ProjectDllLocator.FindUserDll(Page(ownProj)));

        // PJ2: a plain <Import> and the GetPathOfFileAbove parent idiom are followed; an unimported ancestor props isn't.
        var imp = NewDir("outpath-import");
        Write(Path.Combine(imp, "Directory.Build.props"), "<Project><PropertyGroup><BaseOutputPath>$(MSBuildThisFileDirectory)root-out\\</BaseOutputPath></PropertyGroup></Project>");
        var impSub = Path.Combine(imp, "sub");
        Write(Path.Combine(impSub, "Directory.Build.props"),
            "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />" +
            "<Import Project=\"build\\common.props\" /></Project>");
        Write(Path.Combine(impSub, "build", "common.props"), "<Project><PropertyGroup><OutputPath>$(MSBuildThisFileDirectory)out\\</OutputPath></PropertyGroup></Project>");
        var impProj = Path.Combine(impSub, "App");
        Csproj(impProj, "App");
        var impDirs = ProjectDllLocator.OutputDirs(Path.Combine(impProj, "App.csproj"));
        Check("OutputDirs: OutputPath from a relative <Import> of a .props", HasDir(impDirs, Path.Combine(impSub, "build", "out")));
        Check("OutputDirs: BaseOutputPath from the parent props via GetPathOfFileAbove", HasDir(impDirs, Path.Combine(imp, "root-out")));
        Write(Path.Combine(impSub, "Directory.Build.props"), "<Project />");
        Check("OutputDirs: unimported ancestor Directory.Build.props doesn't apply",
            !HasDir(ProjectDllLocator.OutputDirs(Path.Combine(impProj, "App.csproj")), Path.Combine(imp, "root-out")));

        // PJ3 regression: AssemblyName inside <Choose>: the first applying When, else Otherwise; never null.
        Write(asmCsproj, "<Project><Choose><When Condition=\"'$(Configuration)' == 'Release'\"><PropertyGroup><AssemblyName>RelChoice</AssemblyName></PropertyGroup></When>" +
            "<When Condition=\"'$(Configuration)' == 'Debug'\"><PropertyGroup><AssemblyName>DebugChoice</AssemblyName></PropertyGroup></When>" +
            "<Otherwise><PropertyGroup><AssemblyName>OtherChoice</AssemblyName></PropertyGroup></Otherwise></Choose></Project>");
        Eq("AssemblyNameFor: Choose/When picks the applying When", "DebugChoice", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><Choose><When Condition=\"'$(Configuration)' == 'Release'\"><PropertyGroup><AssemblyName>RelChoice</AssemblyName></PropertyGroup></When>" +
            "<Otherwise><PropertyGroup><AssemblyName>OtherChoice</AssemblyName></PropertyGroup></Otherwise></Choose></Project>");
        Eq("AssemblyNameFor: Choose falls to Otherwise", "OtherChoice", ProjectDllLocator.AssemblyNameFor(asmCsproj));
        Write(asmCsproj, "<Project><Choose><When Condition=\"'$(Configuration)' == 'Release'\"><PropertyGroup><AssemblyName>RelChoice</AssemblyName></PropertyGroup></When></Choose></Project>");
        Eq("AssemblyNameFor: no applying branch -> project name", "Real", ProjectDllLocator.AssemblyNameFor(asmCsproj));

        var moved = NewDir("appxaml-moved");
        Csproj(moved, "MyApp", "<ItemGroup><ApplicationDefinition Include=\"Application\\App.xaml\" /></ItemGroup>");
        var movedApp = Write(Path.Combine(moved, "Application", "App.xaml"), "<Application/>");
        Eq("FindAppXaml: ApplicationDefinition in a subfolder", movedApp, ProjectDllLocator.FindAppXaml(Page(moved)));

        var scanned = NewDir("appxaml-scan");
        Csproj(scanned, "MyApp");
        Write(Path.Combine(scanned, "Themes", "Generic.xaml"), "<ResourceDictionary/>");
        var scannedApp = Write(Path.Combine(scanned, "Shell", "MyApp.xaml"), "<Application xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>");
        Eq("FindAppXaml: Application root found by scan", scannedApp, ProjectDllLocator.FindAppXaml(Page(scanned)));
    }

    // ---------------------------------------------------------------- IsWinUiXaml / IsWinUiProject

    private static void IsWinUiXamlTests()
    {
        Check("null path -> true (never suppress)", ProjectDllLocator.IsWinUiXaml(null));

        (string label, string body, bool expected)[] csprojCases =
        {
            ("WindowsAppSDK PackageReference", PkgRef("2.2.0"), true),
            ("UseWinUI true (spaced/cased)", "<PropertyGroup><UseWinUI> TRUE </UseWinUI></PropertyGroup>", true),
            ("Microsoft.WinUI reference", "<ItemGroup><PackageReference Include=\"Microsoft.WinUI\" Version=\"3.0.0\" /></ItemGroup>", true),
            ("UseWPF true", "<PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>", false),
            ("PresentationFramework reference", "<ItemGroup><Reference Include=\"PresentationFramework\" /></ItemGroup>", false),
            ("UWP uap10.0 TFM", "<PropertyGroup><TargetFramework>uap10.0.19041</TargetFramework></PropertyGroup>", false),
            ("UWP UniversalWindowsPlatform", "<ItemGroup><PackageReference Include=\"Microsoft.NETCore.UniversalWindowsPlatform\" /></ItemGroup>", false),
            ("UWP TargetPlatformIdentifier", "<PropertyGroup><TargetPlatformIdentifier>UAP</TargetPlatformIdentifier></PropertyGroup>", false),
            (".NET UWP UseUwp", "<PropertyGroup><TargetFramework>net9.0-windows10.0.26100.0</TargetFramework><UseUwp>true</UseUwp></PropertyGroup>", false),
            (".NET UWP UseUwp wins over WindowsAppSDK reference", "<PropertyGroup><UseUwp>true</UseUwp></PropertyGroup>" + PkgRef("2.2.0"), false),
            ("UseWinUI false is not WinUI (and falls to markup -> true)", "<PropertyGroup><UseWinUI>false</UseWinUI></PropertyGroup>", true),
            ("UseWPF wins over a WindowsAppSDK reference (BB VS3)", PkgRef("2.2.0") + "<PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>", false),
            ("UseWinUI wins over UseWPF", "<PropertyGroup><UseWinUI>true</UseWinUI><UseWPF>true</UseWPF></PropertyGroup>", true),
            ("UseMaui wins over a WindowsAppSDK reference (BB VS4)", "<PropertyGroup><UseMaui>true</UseMaui></PropertyGroup>" + PkgRef("2.2.0"), false),
            ("UseMauiEssentials is not MAUI", PkgRef("2.2.0") + "<PropertyGroup><UseMauiEssentials>true</UseMauiEssentials></PropertyGroup>", true),
        };
        foreach (var (label, body, expected) in csprojCases)
        {
            var d = NewDir("kind");
            Csproj(d, "App", body);
            Eq("IsWinUiXaml csproj: " + label, expected, ProjectDllLocator.IsWinUiXaml(Page(d)));
        }

        // Inconclusive csproj, markers in a parent Directory.Build.props.
        var parent = NewDir("props-winui");
        Write(Path.Combine(parent, "Directory.Build.props"), "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
        var child = Path.Combine(parent, "src", "App");
        Csproj(child, "App");
        // Markup that would otherwise look WPF: the props verdict must win first.
        Check("Directory.Build.props UseWinUI -> true",
            ProjectDllLocator.IsWinUiXaml(Page(child, markup: "<Page xmlns:l=\"clr-namespace:Foo\" />")));
        Check("IsWinUiProject via Directory.Build.props", ProjectDllLocator.IsWinUiProject(Path.Combine(child, "App.csproj")));

        var wpfParent = NewDir("props-wpf");
        Write(Path.Combine(wpfParent, "Directory.Build.props"), "<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>");
        Csproj(Path.Combine(wpfParent, "App"), "App");
        Check("Directory.Build.props UseWPF -> false", !ProjectDllLocator.IsWinUiXaml(Page(Path.Combine(wpfParent, "App"))));
        Check("IsWinUiProject: WPF props -> false", !ProjectDllLocator.IsWinUiProject(Path.Combine(wpfParent, "App", "App.csproj")));

        var cpm = NewDir("props-cpm");
        Write(Path.Combine(cpm, "Directory.Packages.props"),
            "<Project><ItemGroup><PackageVersion Include=\"Microsoft.WindowsAppSDK\" Version=\"2.2.0\" /></ItemGroup></Project>");
        Csproj(Path.Combine(cpm, "App"), "App");
        Check("Directory.Packages.props WindowsAppSDK -> WinUI", ProjectDllLocator.IsWinUiXaml(Page(Path.Combine(cpm, "App"), markup: "<Page xmlns:l=\"clr-namespace:X\"/>")));

        // C++ projects (.vcxproj): UWP is suppressed, WinUI 3 (which also sets AppContainerApplication) is not.
        var cxUwp = NewDir("vcx-uwp");
        Write(Path.Combine(cxUwp, "App.vcxproj"), "<Project><PropertyGroup><AppContainerApplication>true</AppContainerApplication><ApplicationType>Windows Store</ApplicationType></PropertyGroup></Project>");
        Check("C++ UWP vcxproj -> false", !ProjectDllLocator.IsWinUiXaml(Page(cxUwp)));
        Eq("NonWinUiFramework: C++ UWP -> UWP", "UWP", ProjectDllLocator.NonWinUiFramework(Page(cxUwp)));
        var cxWinUi = NewDir("vcx-winui");
        Write(Path.Combine(cxWinUi, "App.vcxproj"), "<Project><PropertyGroup><AppContainerApplication>true</AppContainerApplication></PropertyGroup><Import Project=\"packages\\Microsoft.WindowsAppSDK.2.2.0\\build\\native\\Microsoft.WindowsAppSDK.props\" /></Project>");
        Check("C++ WinUI 3 vcxproj -> true", ProjectDllLocator.IsWinUiXaml(Page(cxWinUi)));
        Eq("NonWinUiFramework: WinUI -> null", null, ProjectDllLocator.NonWinUiFramework(Page(cxWinUi)));

        // No project verdict -> markup heuristic.
        var none = NewDir("markup-only");
        Check("no csproj + clr-namespace markup -> false (WPF)", !ProjectDllLocator.IsWinUiXaml(Page(none, "Wpf.xaml", "<Window xmlns:l=\"clr-namespace:Foo;assembly=Bar\" />")));
        Check("no csproj + using: markup -> true", ProjectDllLocator.IsWinUiXaml(Page(none, "WinUi.xaml", "<Page xmlns:l=\"using:Foo\" />")));
        Check("missing file -> true", ProjectDllLocator.IsWinUiXaml(Path.Combine(none, "missing.xaml")));
        Eq("MAUI xmlns -> MAUI (BB VS4)", "MAUI", ProjectDllLocator.NonWinUiFramework(Page(none, "Maui.xaml", "<ContentPage xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\" />")));

        var plain = NewDir("plain");
        Csproj(plain, "Lib");
        Check("IsWinUiProject: plain csproj -> false", !ProjectDllLocator.IsWinUiProject(Path.Combine(plain, "Lib.csproj")));
        Check("IsWinUiProject: missing csproj -> false", !ProjectDllLocator.IsWinUiProject(Path.Combine(plain, "Missing.csproj")));
    }

    // ---------------------------------------------------------------- SurfaceResolver

    private static string BinDir => Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
    private static readonly string[] s_binStaging = { "Surface", "Surface-arm64", "HostSDK" };

    private static void CleanBinStaging()
    {
        foreach (var d in s_binStaging)
        {
            TryDelete(Path.Combine(BinDir, d));
        }
    }

    private static void SurfaceResolverTests()
    {
        CleanBinStaging();
        var saved = Environment.GetEnvironmentVariable("WINUI_SURFACE_EXE");
        try
        {
            var d = NewDir("resolver");
            var preferred = Write(Path.Combine(d, "pref", "Surface.exe"), "x");
            var fromEnv = Write(Path.Combine(d, "env", "Surface.exe"), "x");
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", fromEnv);

            Eq("preferred path wins", preferred, SurfaceResolver.Resolve(preferred, null));
            Eq("missing preferred -> env var", fromEnv, SurfaceResolver.Resolve(Path.Combine(d, "nope.exe"), null));

            // Bundled (next to the assembly) beats the upward search but loses to env.
            var bundled = Write(Path.Combine(BinDir, HostArch.SurfaceDirName, "Surface.exe"), "x");
            Eq("env var beats bundled", fromEnv, SurfaceResolver.Resolve(null, null));
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", Path.Combine(d, "gone.exe"));
            Eq("missing env -> bundled next to assembly", bundled, SurfaceResolver.Resolve(null, null));
            CleanBinStaging();

            // Upward search from the document: surface\Surface\bin\**\Surface.exe, newest wins.
            var repo = NewDir("repo");
            var oldExe = Write(Path.Combine(repo, "surface", "Surface", "bin", "x64", "Debug", "Surface.exe"), "x");
            var newExe = Write(Path.Combine(repo, "surface", "Surface", "bin", "x64", "Release", "Surface.exe"), "x");
            SetTime(oldExe, 30);
            SetTime(newExe, 2);
            var doc = Page(Path.Combine(repo, "samples", "App"));
            if (SurfaceResolver.SearchesNearDocument)
            {
                Eq("upward search from document, newest wins", newExe, SurfaceResolver.Resolve(null, doc));
                Eq("upward search from a directory path", newExe, SurfaceResolver.Resolve(null, Path.Combine(repo, "samples")));
            }
            else
            {
                Eq("BB PR4: release never runs a Surface.exe found near the document", null, SurfaceResolver.Resolve(null, doc));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", saved);
            CleanBinStaging();
        }
    }

    // ---------------------------------------------------------------- MatchedHostResolver

    private static void StageBundled(string version)
    {
        var dir = Path.Combine(BinDir, HostArch.SurfaceDirName);
        Write(Path.Combine(dir, "Surface.exe"), "x");
        Write(Path.Combine(dir, "Surface.wasdk.version"), version + "\r\n");
    }

    private static void StageHostSdk(bool complete)
    {
        var sdk = Path.Combine(BinDir, "HostSDK");
        Write(Path.Combine(sdk, "SurfaceProvisioner", "SurfaceProvisioner.dll"), "x");
        Write(Path.Combine(sdk, "surface", "Surface", "Surface.csproj"), "<Project/>");
        if (complete)
        {
            Write(Path.Combine(sdk, "PreviewHost", "PreviewHost.csproj"), "<Project/>");
        }
    }

    private static void MatchedHostResolverTests()
    {
        var saved = Environment.GetEnvironmentVariable("WINUI_SURFACE_EXE");
        Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", null);
        CleanBinStaging();
        try
        {
            StageBundled("2.2.0");
            Eq("BundledVersion read + trimmed", "2.2.0", MatchedHostResolver.BundledVersion);
            Check("IsBundledCompatible: case-insensitive", MatchedHostResolver.IsBundledCompatible("2.2.0") && !MatchedHostResolver.IsBundledCompatible("2.2.5"));
            Check("IsBundledCompatible: prerelease tag case-insensitive", Stage("2.3.0-Preview1", () => MatchedHostResolver.IsBundledCompatible("2.3.0-preview1")));
            StageBundled("2.2.0");
            var bundledExe = Path.Combine(BinDir, HostArch.SurfaceDirName, "Surface.exe");

            // Same version: baseline, nothing to do.
            var same = NewDir("mh-same");
            Csproj(same, "App", PkgRef("2.2.0"));
            var s = MatchedHostResolver.Resolve(Page(same));
            Check("same version: bundled exe, no upgrade, no note",
                s.ExePath == bundledExe && !s.NeedsUpgrade && s.Upgrade == HostUpgradeKind.None && s.Note is null && s.Fidelity == HostFidelity.Baseline,
                Describe(s));
            Eq("same version: label", "2.2.0", s.VersionLabel);
            Eq("same version: target project", Path.Combine(same, "App.csproj"), s.TargetProject);

            // No WASDK version: label falls back to the bundled version, no note.
            var unknown = NewDir("mh-unknown");
            Csproj(unknown, "App");
            s = MatchedHostResolver.Resolve(Page(unknown));
            Check("unknown version: label = bundled, no upgrade, no note",
                s.VersionLabel == "2.2.0" && s.TargetVersion is null && !s.NeedsUpgrade && s.Note is null, Describe(s));

            // Different version, build inputs missing: note, no upgrade.
            var diff = NewDir("mh-diff");
            Csproj(diff, "App", PkgRef("2.2.5"));
            s = MatchedHostResolver.Resolve(Page(diff));
            Check("mismatch + no HostSDK: note set, no upgrade",
                !s.NeedsUpgrade && s.Upgrade == HostUpgradeKind.None && s.Note is not null && s.Note.Contains("2.2.5") && s.VersionLabel == "2.2.5",
                Describe(s));

            StageHostSdk(complete: false);
            s = MatchedHostResolver.Resolve(Page(diff));
            Check("mismatch + incomplete HostSDK: still no upgrade", !s.NeedsUpgrade && s.Note is not null, Describe(s));

            StageHostSdk(complete: true);
            var probe = HostBuildEnvironment.Probe();
            if (probe.DotnetPath is null)
            {
                Check("mismatch + HostSDK + no dotnet: no upgrade", !MatchedHostResolver.Resolve(Page(diff)).NeedsUpgrade);
            }
            else
            {
                Check("Probe: complete HostSDK + dotnet -> CanBuild", probe.CanBuild, probe.Reason);
                s = MatchedHostResolver.Resolve(Page(diff));
                Check("mismatch + buildable: NeedsUpgrade=Build, no note",
                    s.NeedsUpgrade && s.Upgrade == HostUpgradeKind.Build && s.Note is null && s.TargetVersion == "2.2.5" &&
                    s.TargetProject == Path.Combine(diff, "App.csproj") && s.ExePath == bundledExe,
                    Describe(s));

                // Same version never builds even when it could.
                Check("same version + buildable: no upgrade", !MatchedHostResolver.Resolve(Page(same)).NeedsUpgrade);

                // Same version, PRI-bearing packages: build only for packages beyond the baked template baseline.
                Write(Path.Combine(BinDir, "HostSDK", "template-baseline.txt"), "CommunityToolkit.WinUI.Controls.Segmented/8.2.250402\nCommunityToolkit.WinUI.Triggers/8.2.250402");
                var tpl = NewDir("mh-templates");
                Csproj(tpl, "App", PkgRef("2.2.0"));
                Assets(tpl, ("Microsoft.WindowsAppSDK/2.2.0", true), ("CommunityToolkit.WinUI.Controls.Segmented/8.2.250402", true),
                    ("CommunityToolkit.WinUI.Triggers/8.2.250402", true), ("CommunityToolkit.Mvvm/8.4.0", false));
                Check("same version + baseline-only PRI packages: no upgrade", !MatchedHostResolver.Resolve(Page(tpl)).NeedsUpgrade);
                Assets(tpl, ("Microsoft.WindowsAppSDK/2.2.0", true), ("CommunityToolkit.WinUI.Controls.Segmented/8.2.251219", true));
                s = MatchedHostResolver.Resolve(Page(tpl));
                Check("same version + newer toolkit: NeedsUpgrade=Build at the bundled version, no note",
                    s.NeedsUpgrade && s.Upgrade == HostUpgradeKind.Build && s.TargetVersion == "2.2.0" && s.Note is null, Describe(s));
                Assets(tpl, ("Microsoft.WindowsAppSDK/2.2.0", true), ("Contoso.Controls/1.0.0", true));
                Check("same version + third-party PRI package: upgrade", MatchedHostResolver.Resolve(Page(tpl)).NeedsUpgrade);
                File.Delete(Path.Combine(BinDir, "HostSDK", "template-baseline.txt"));
                Assets(tpl, ("Microsoft.WindowsAppSDK/2.2.0", true), ("CommunityToolkit.WinUI.Controls.Segmented/8.2.250402", true));
                Check("missing baseline file: any PRI package upgrades", MatchedHostResolver.Resolve(Page(tpl)).NeedsUpgrade);
                Assets(tpl, ("Microsoft.WindowsAppSDK/2.2.0", true), ("CommunityToolkit.Mvvm/8.4.0", false));
                Check("no PRI packages: no upgrade", !MatchedHostResolver.Resolve(Page(tpl)).NeedsUpgrade);
            }

            // No project: a version can't be discovered, so nothing to match.
            var orphan = NewDir("mh-orphan");
            s = MatchedHostResolver.Resolve(Page(orphan));
            Check("no project: no upgrade, no note, null target", !s.NeedsUpgrade && s.Note is null && s.TargetProject is null, Describe(s));

            // Probe reasons.
            CleanBinStaging();
            var p = HostBuildEnvironment.Probe();
            Check("Probe: empty HostSDK -> cannot build", !p.CanBuild && !string.IsNullOrEmpty(p.Reason), p.Reason);

            // BB PJ1: the provisioner needs an x64 .NET 8 runtime; a .NET-10-only root doesn't count.
            var rt = NewDir("pj1-dotnet");
            Directory.CreateDirectory(Path.Combine(rt, "shared", "Microsoft.NETCore.App", "10.0.14"));
            Check("HasRuntime: 10.x only -> no .NET 8", !HostBuildEnvironment.HasRuntime(rt, 8));
            Directory.CreateDirectory(Path.Combine(rt, "shared", "Microsoft.NETCore.App", "8.0.34"));
            Check("HasRuntime: 8.0.34 -> .NET 8", HostBuildEnvironment.HasRuntime(rt, 8));
            Check("HasRuntime: missing root -> false", !HostBuildEnvironment.HasRuntime(Path.Combine(rt, "nope"), 8));

            // PJ1: the apphost uses exactly one root; DOTNET_ROOT(_X64) pointing at a .NET-10-only folder must not pass
            // because some other root has .NET 8. On ARM64, DOTNET_ROOT serves x64 only when it's an x64 install.
            Func<string, string?> Env(string? rootX64, string? root) => n => n == "DOTNET_ROOT_X64" ? rootX64 : n == "DOTNET_ROOT" ? root : null;
            bool? X64(string r) => r == "x64root" ? true : r == "armroot" ? false : (bool?)null;
            Eq("X64 root: DOTNET_ROOT_X64 wins", "net10only", HostBuildEnvironment.ResolveX64DotnetRoot(Env("net10only\\", "x64root"), false, "reg", "def", X64));
            Eq("X64 root: DOTNET_ROOT on x64 OS", "net10only", HostBuildEnvironment.ResolveX64DotnetRoot(Env(null, "net10only"), false, "reg", "def", X64));
            Eq("X64 root: ARM64 OS honors an x64 DOTNET_ROOT", "x64root", HostBuildEnvironment.ResolveX64DotnetRoot(Env(null, "x64root"), true, "reg", "def", X64));
            Eq("X64 root: ARM64 OS skips an arm64 DOTNET_ROOT -> registered", "reg", HostBuildEnvironment.ResolveX64DotnetRoot(Env(null, "armroot"), true, "reg", "def", X64));
            Eq("X64 root: ARM64 OS skips unknown-arch DOTNET_ROOT", "def", HostBuildEnvironment.ResolveX64DotnetRoot(Env(null, "unknown"), true, null, "def", X64));
            Eq("X64 root: nothing set -> registered", "reg", HostBuildEnvironment.ResolveX64DotnetRoot(Env(null, null), false, "reg", "def", X64));
            Eq("Override: pins the registered root past an arm64 DOTNET_ROOT", "reg", HostBuildEnvironment.ProvisionerDotnetRootOverride("reg", Env(null, "armroot")));
            Eq("Override: none when DOTNET_ROOT is the chosen root", (string?)null, HostBuildEnvironment.ProvisionerDotnetRootOverride("x64root", Env(null, "x64root\\")));
            Eq("Override: none when DOTNET_ROOT_X64 is set", (string?)null, HostBuildEnvironment.ProvisionerDotnetRootOverride("a", Env("a", "b")));
            var x64Install = NewDir("pj1-x64");
            WriteBytes(Path.Combine(x64Install, "dotnet.exe"), Pe(HostArch.MachineAmd64));
            var armInstall = NewDir("pj1-arm");
            WriteBytes(Path.Combine(armInstall, "host", "fxr", "8.0.0", "hostfxr.dll"), Pe(HostArch.MachineArm64));
            Check("IsX64Install: x64 dotnet.exe", HostBuildEnvironment.IsX64Install(x64Install) == true);
            Check("IsX64Install: arm64 hostfxr", HostBuildEnvironment.IsX64Install(armInstall) == false);
            Check("IsX64Install: empty folder unknown", HostBuildEnvironment.IsX64Install(rt) == null);

            // BB PJ11: the where.exe lookup runs once per session, not on every preview open.
            var firstDotnet = HostBuildEnvironment.FindDotnet();
            var dotnetSw = System.Diagnostics.Stopwatch.StartNew();
            var secondDotnet = HostBuildEnvironment.FindDotnet();
            Check("FindDotnet: cached (same answer, no where.exe)", firstDotnet == secondDotnet && dotnetSw.ElapsedMilliseconds < 30,
                $"{firstDotnet} / {secondDotnet} in {dotnetSw.ElapsedMilliseconds} ms");

            // No bundled host at all: degrade (null exe/version), never throw.
            Check("no bundled host: BundledVersion is null", MatchedHostResolver.BundledVersion is null);
            Check("no bundled host: IsBundledCompatible false", !MatchedHostResolver.IsBundledCompatible("2.2.0"));
            HostSelection? missing = null;
            var threw = Throws<Exception>(() => missing = MatchedHostResolver.Resolve(Page(diff)));
            Check("no bundled host + known version: Resolve does not throw", !threw);
            Check("no bundled host: null exe, no upgrade, version label kept",
                missing is not null && missing.ExePath is null && !missing.NeedsUpgrade && missing.VersionLabel == "2.2.5",
                missing is null ? "null" : Describe(missing));
            threw = Throws<Exception>(() => missing = MatchedHostResolver.Resolve(Page(unknown)));
            Check("no bundled host + unknown version: no throw, null label", !threw && missing!.VersionLabel is null);

            // engine.stamp: 64 chars accepted (trimmed), anything else rejected.
            var stamp = new string('a', 64);
            Write(Path.Combine(BinDir, "HostSDK", "engine.stamp"), "  " + stamp + "\r\n");
            Eq("ShippedEngineStamp: 64-char stamp (trimmed)", stamp, MatchedHostResolver.ShippedEngineStamp);
            Write(Path.Combine(BinDir, "HostSDK", "engine.stamp"), "abc");
            Check("ShippedEngineStamp: short stamp throws InvalidDataException", Throws<InvalidDataException>(() => _ = MatchedHostResolver.ShippedEngineStamp));
            File.Delete(Path.Combine(BinDir, "HostSDK", "engine.stamp"));
            Check("ShippedEngineStamp: missing stamp throws", Throws<Exception>(() => _ = MatchedHostResolver.ShippedEngineStamp));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", saved);
            CleanBinStaging();
        }
    }

    private static bool Stage(string version, Func<bool> body)
    {
        StageBundled(version);
        return body();
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try
        {
            a();
            return false;
        }
        catch (T)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Describe(HostSelection s) =>
        $"exe={s.ExePath}, label={s.VersionLabel}, target={s.TargetVersion}, project={s.TargetProject}, " +
        $"needsUpgrade={s.NeedsUpgrade}, upgrade={s.Upgrade}, note={s.Note}";
}
