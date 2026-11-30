#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinUISurface.Shared;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Probes for the on-machine ability to BUILD a version-matched host: a resolvable <c>dotnet</c> (the
    /// build-on-demand path shells <c>dotnet build</c>) plus the build inputs shipped inside the VSIX under
    /// <c>HostSDK\</c> (the certified Surface source, the PreviewHost merged-pri source, and the pre-built
    /// framework-dependent net8 provisioner). When any piece is missing the preview stays on the bundled
    /// 2.2.0 host — never attempt an invocation that can't succeed.
    /// </summary>
    internal sealed class HostBuildEnvironment
    {
        public bool CanBuild { get; private set; }
        public string? DotnetPath { get; private set; }
        public string HostSdkDir { get; private set; } = string.Empty;
        public string? ProvisionerExe { get; private set; }
        public string? ProvisionerDll { get; private set; }
        public string? SurfaceProject { get; private set; }
        public string? PreviewHostProject { get; private set; }
        public string? Reason { get; private set; }

        /// <summary>What the user should install, when that's the missing piece (null: the .NET SDK).</summary>
        public string? UserHint { get; private set; }

        internal const int ProvisionerRuntimeMajor = 8;

        /// <summary>
        /// BB PJ1: the dotnet root the x64 provisioner apphost actually starts on — the host takes ONE root and never
        /// falls back: <c>DOTNET_ROOT_X64</c>, else <c>DOTNET_ROOT</c> (used for x64 only when it holds an x64
        /// install — an ARM64 install can't host an x64 process; see <see cref="ProvisionerDotnetRootOverride"/>),
        /// else the registered x64 install location, else the default x64 folder. Null when none is known.
        /// </summary>
        internal static string? X64DotnetRoot() => ResolveX64DotnetRoot(
            Environment.GetEnvironmentVariable, HostArch.IsArm64, RegisteredX64Location(), DefaultX64Location(HostArch.IsArm64), IsX64Install);

        internal static string? ResolveX64DotnetRoot(Func<string, string?> getEnv, bool arm64Os, string? registered, string? defaultRoot,
            Func<string, bool?> isX64Install)
        {
            static string? Clean(string? r) => string.IsNullOrWhiteSpace(r) ? null : r!.Trim().TrimEnd('\\');

            var rootX64 = Clean(getEnv("DOTNET_ROOT_X64"));
            if (rootX64 != null)
            {
                return rootX64;
            }

            var root = Clean(getEnv("DOTNET_ROOT"));
            if (root != null)
            {
                // On x64 Windows the host takes DOTNET_ROOT as-is; on ARM64 only an x64 install can serve.
                var x64 = isX64Install(root);
                if (x64 == true || (!arm64Os && x64 == null))
                {
                    return root;
                }
            }

            return Clean(registered) ?? Clean(defaultRoot);
        }

        /// <summary>
        /// The root to pin via <c>DOTNET_ROOT_X64</c> for the provisioner when the host would otherwise pick another
        /// one (DOTNET_ROOT set to a non-x64 install on ARM64); null when the host's own choice already matches.
        /// </summary>
        internal static string? ProvisionerDotnetRootOverride(string? chosen, Func<string, string?> getEnv)
        {
            if (chosen == null || !string.IsNullOrWhiteSpace(getEnv("DOTNET_ROOT_X64")))
            {
                return null;
            }

            var root = getEnv("DOTNET_ROOT");
            return string.IsNullOrWhiteSpace(root) || string.Equals(root!.Trim().TrimEnd('\\'), chosen, StringComparison.OrdinalIgnoreCase)
                ? null
                : chosen;
        }

        /// <summary>True/false when the install's <c>dotnet.exe</c> (else a <c>hostfxr.dll</c>) is/isn't x64; null if unknown.</summary>
        internal static bool? IsX64Install(string root)
        {
            try
            {
                var probe = Path.Combine(root, "dotnet.exe");
                if (!File.Exists(probe))
                {
                    var fxr = Path.Combine(root, "host", "fxr");
                    probe = Directory.Exists(fxr)
                        ? Directory.EnumerateFiles(fxr, "hostfxr.dll", SearchOption.AllDirectories).FirstOrDefault() ?? ""
                        : "";
                }

                var machine = probe.Length == 0 ? null : HostArch.ReadMachine(probe);
                return machine == null ? (bool?)null : machine == HostArch.MachineAmd64;
            }
            catch
            {
                return null;
            }
        }

        private static string? RegisteredX64Location()
        {
            try
            {
                using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32)
                    .OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
                return key?.GetValue("InstallLocation") as string;
            }
            catch
            {
                return null;
            }
        }

        private static string? DefaultX64Location(bool arm64Os)
        {
            var programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetEnvironmentVariable("ProgramFiles");
            return string.IsNullOrEmpty(programFiles) ? null : Path.Combine(programFiles!, "dotnet", arm64Os ? "x64" : string.Empty);
        }

        /// <summary>Set by <see cref="Probe"/>: the root pinned for the provisioner (see <see cref="ProvisionerDotnetRootOverride"/>).</summary>
        public string? ProvisionerDotnetRoot { get; private set; }

        internal static bool HasRuntime(string dotnetRoot, int major)
        {
            try
            {
                var dir = Path.Combine(dotnetRoot, "shared", "Microsoft.NETCore.App");
                return Directory.Exists(dir) &&
                    Directory.EnumerateDirectories(dir).Any(d => Path.GetFileName(d).StartsWith(major + ".", StringComparison.Ordinal));
            }
            catch
            {
                return false;
            }
        }

        public static HostBuildEnvironment Probe(Action<string>? log = null)
        {
            log ??= _ => { };
            var env = new HostBuildEnvironment();

            try
            {
                var asmDir = Path.GetDirectoryName(typeof(HostBuildEnvironment).Assembly.Location);
                if (string.IsNullOrEmpty(asmDir))
                {
                    env.Reason = "extension directory not resolvable";
                    return env;
                }

                env.HostSdkDir = Path.Combine(asmDir!, "HostSDK");
                env.SurfaceProject = Path.Combine(env.HostSdkDir, "surface", "Surface", "Surface.csproj");
                env.PreviewHostProject = Path.Combine(env.HostSdkDir, "PreviewHost", "PreviewHost.csproj");
                env.ProvisionerExe = Path.Combine(env.HostSdkDir, "SurfaceProvisioner", "SurfaceProvisioner.exe");
                env.ProvisionerDll = Path.Combine(env.HostSdkDir, "SurfaceProvisioner", "SurfaceProvisioner.dll");
                env.DotnetPath = FindDotnet();

                var haveProvisioner = File.Exists(env.ProvisionerExe) || File.Exists(env.ProvisionerDll);
                var haveInputs = File.Exists(env.SurfaceProject) && File.Exists(env.PreviewHostProject);

                if (env.DotnetPath == null)
                {
                    env.Reason = "no dotnet on PATH";
                }
                else if (!haveProvisioner)
                {
                    env.Reason = "provisioner not present in HostSDK";
                }
                else if (!haveInputs)
                {
                    env.Reason = "HostSDK build inputs missing";
                }
                else if (File.Exists(env.ProvisionerExe) && X64DotnetRoot() is var x64Root && !HasRuntime(x64Root ?? "", ProvisionerRuntimeMajor))
                {
                    // BB PJ1: the provisioner is a framework-dependent x64 net8 app; the apphost uses exactly one dotnet
                    // root (no fallback), so that root must carry the runtime or it can't start.
                    env.Reason = $"x64 .NET {ProvisionerRuntimeMajor} runtime not found in {x64Root ?? "(no x64 dotnet root)"}";
                    env.UserHint = $"Install the .NET {ProvisionerRuntimeMajor} x64 runtime";
                }
                else if (!File.Exists(env.ProvisionerExe) && !HasRuntime(Path.GetDirectoryName(env.DotnetPath) ?? "", ProvisionerRuntimeMajor))
                {
                    // `dotnet SurfaceProvisioner.dll` runs on the muxer's own install.
                    env.Reason = $".NET {ProvisionerRuntimeMajor} runtime not found next to {env.DotnetPath}";
                    env.UserHint = $"Install the .NET {ProvisionerRuntimeMajor} runtime";
                }
                else
                {
                    env.CanBuild = true;
                    if (File.Exists(env.ProvisionerExe))
                    {
                        env.ProvisionerDotnetRoot = ProvisionerDotnetRootOverride(X64DotnetRoot(), Environment.GetEnvironmentVariable);
                    }
                }

                if (!env.CanBuild)
                {
                    log($"Build environment unavailable: {env.Reason}.");
                }

                return env;
            }
            catch (Exception ex)
            {
                env.Reason = ex.Message;
                return env;
            }
        }

        // BB PJ11: where.exe costs ~200 ms per call; remember the answer (a miss only briefly, so installing
        // the SDK mid-session is still noticed).
        private static readonly object s_dotnetGate = new object();
        private static string? s_dotnetPath;
        private static DateTime s_dotnetMissUntil;
        internal static readonly TimeSpan DotnetMissTtl = TimeSpan.FromMinutes(2);

        internal static string? FindDotnet()
        {
            lock (s_dotnetGate)
            {
                if (s_dotnetPath != null && File.Exists(s_dotnetPath))
                {
                    return s_dotnetPath;
                }

                if (s_dotnetPath == null && DateTime.UtcNow < s_dotnetMissUntil)
                {
                    return null;
                }

                s_dotnetPath = FindDotnetUncached();
                if (s_dotnetPath == null)
                {
                    s_dotnetMissUntil = DateTime.UtcNow + DotnetMissTtl;
                }

                return s_dotnetPath;
            }
        }

        private static string? FindDotnetUncached()
        {
            // 1. PATH (where.exe).
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "where.exe",
                    Arguments = "dotnet.exe",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    var outp = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode == 0)
                    {
                        foreach (var line in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var candidate = line.Trim();
                            if (File.Exists(candidate))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
            catch
            {
                // fall through
            }

            // 2. Well-known install locations.
            foreach (var root in new[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
            })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    var candidate = Path.Combine(root!, "dotnet", "dotnet.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }
    }

    /// <summary>The result of a background matched-host build attempt.</summary>
    internal sealed class HostBuildOutcome
    {
        public bool Success { get; init; }
        public string? Error { get; init; }
        public string? HostDir { get; init; }
        public string? Status { get; init; }
        public double DurationSeconds { get; init; }
    }

    /// <summary>
    /// A single in-flight matched-host request for a target project/version. Different project graphs
    /// are not joined merely because they use the same WASDK. Interest is
    /// ref-counted: a preview <see cref="Release"/>s when its document moves on or the user cancels, and the
    /// underlying build is only cancelled when the LAST interested preview releases — so one tab's cancel
    /// never kills a build another tab is still waiting on.
    /// </summary>
    internal sealed class MatchedHostBuild
    {
        private readonly object _gate = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private int _interest;

        public string Version { get; }
        public Task<HostBuildOutcome> Completion { get; private set; } = Task.FromResult(new HostBuildOutcome { Success = false });

        /// <summary>True once the provisioner missed its cache and started compiling (the slow first-run path).</summary>
        public bool IsCompiling { get; private set; }

        /// <summary>Raised once, on a background thread, when <see cref="IsCompiling"/> becomes true.</summary>
        public event Action? Compiling;

        internal MatchedHostBuild(string version) => Version = version;

        internal void MarkCompiling()
        {
            Action? handler;
            lock (_gate)
            {
                if (IsCompiling)
                {
                    return;
                }
                IsCompiling = true;
                handler = Compiling;
            }
            try { handler?.Invoke(); } catch { }
        }

        internal void Start(Func<CancellationToken, Task<HostBuildOutcome>> run)
        {
            _interest = 1;
            Completion = run(_cts.Token);
        }

        internal void AddInterest()
        {
            lock (_gate) { _interest++; }
        }

        /// <summary>
        /// Drop this caller's interest. When <paramref name="cancelIfLast"/> and no interested previews
        /// remain, cancel the shared build (kills the ~170s spike). A build another tab still wants keeps
        /// running.
        /// </summary>
        public void Release(bool cancelIfLast)
        {
            lock (_gate)
            {
                if (_interest > 0)
                {
                    _interest--;
                }

                if (cancelIfLast && _interest == 0)
                {
                    try { _cts.Cancel(); } catch { }
                }
            }
        }
    }

    /// <summary>
    /// Runs the pre-built framework-dependent net8 provisioner (<c>HostSDK\SurfaceProvisioner</c>) to BUILD +
    /// cache a version-matched self-contained host for a target project's WASDK version, on a background
    /// thread. Success is judged by the provisioner's exit code AND a re-validation of the cache
    /// via the shared manifest validator — degraded output is not a matched host.
    /// The provisioner owns the cross-process input-identity lock.
    /// </summary>
    internal static class HostProvisionerRunner
    {
        private static readonly object BuildsGate = new object();
        private static readonly Dictionary<string, MatchedHostBuild> Builds =
            new Dictionary<string, MatchedHostBuild>(StringComparer.OrdinalIgnoreCase);

        /// <summary>BB PJ12: a hung provisioner (stuck restore, wedged build server) must not leave the preview
        /// "building" forever. First-run builds take a few minutes; this is far beyond any healthy one.</summary>
        internal static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(20);

        /// <summary>
        /// Acquire (starting or joining) the shared build for <paramref name="version"/>. Returns null when
        /// the build toolchain isn't available. The caller MUST <see cref="MatchedHostBuild.Release"/> its
        /// interest exactly once (on promote, cancel, doc-switch, or dispose). <paramref name="forceRebuild"/>
        /// (an explicit retry, BB PJ4) skips the host cache so a corrupt entry is replaced, not re-validated.
        /// </summary>
        public static MatchedHostBuild? Acquire(string version, string targetProject, Action<string> log, bool forceRebuild = false) =>
            Acquire(version, targetProject, log, out _, forceRebuild);

        /// <summary><inheritdoc cref="Acquire(string, string, Action{string}, bool)"/> On null,
        /// <paramref name="unavailableHint"/> names what the user should install, if known.</summary>
        public static MatchedHostBuild? Acquire(string version, string targetProject, Action<string> log, out string? unavailableHint, bool forceRebuild = false)
        {
            unavailableHint = null;
            // Do not join different target graphs solely because they share a WASDK version.
            var buildKey = version + "|" + Path.GetFullPath(targetProject);
            lock (BuildsGate)
            {
                if (Builds.TryGetValue(buildKey, out var existing))
                {
                    existing.AddInterest();
                    log($"Matched-host build for {version} already in flight — joining.");
                    return existing;
                }

                var env = HostBuildEnvironment.Probe(log);
                if (!env.CanBuild)
                {
                    unavailableHint = env.UserHint;
                    return null;
                }

                var build = new MatchedHostBuild(version);
                build.Start(ct => Task.Run(() => RunBuildAsync(env, version, targetProject, log, ct, build.MarkCompiling, forceRebuild)));
                Builds[buildKey] = build;

                // Drop the dictionary entry once the build settles so a later re-open re-evaluates the cache.
                _ = build.Completion.ContinueWith(_ =>
                {
                    lock (BuildsGate)
                    {
                        if (Builds.TryGetValue(buildKey, out var cur) && ReferenceEquals(cur, build))
                        {
                            Builds.Remove(buildKey);
                        }
                    }
                }, TaskScheduler.Default);

                return build;
            }
        }

        private static async Task<HostBuildOutcome> RunBuildAsync(HostBuildEnvironment env, string version, string targetProject, Action<string> log, CancellationToken ct, Action? onCompiling = null, bool forceRebuild = false)
        {
            var sw = Stopwatch.StartNew();
            Process? proc = null;
            try
            {
                var cache = MatchedHostResolver.CacheRoot;
                Directory.CreateDirectory(cache);

                var bundledHostDir = BundledHostDir();
                var stamp = MatchedHostResolver.ShippedEngineStamp;

                // Provisioner --build: discover version from --project, build certified Surface + PreviewHost
                // self-contained at that version, verify managed/native, resolve the complete input-keyed cache.
                var args = new StringBuilder();
                args.Append("--build --cancel-on-stdin");
                args.Append(" --project ").Append(Quote(targetProject));
                args.Append(" --surface-project ").Append(Quote(env.SurfaceProject!));
                args.Append(" --previewhostpri-project ").Append(Quote(env.PreviewHostProject!));
                args.Append(" --cache ").Append(Quote(cache));
                args.Append(" --engine-stamp ").Append(Quote(stamp));
                args.Append(" --platform ").Append(HostArch.Platform).Append(" --rid ").Append(HostArch.Rid);
                if (bundledHostDir != null)
                {
                    args.Append(" --bundled-host ").Append(Quote(bundledHostDir));
                }
                if (forceRebuild)
                {
                    args.Append(" --force-rebuild");
                    log($"Provisioner build for {version}: retry, so the host cache is bypassed.");
                }

                ProcessStartInfo psi;
                if (File.Exists(env.ProvisionerExe))
                {
                    psi = new ProcessStartInfo { FileName = env.ProvisionerExe!, Arguments = args.ToString() };
                }
                else
                {
                    // Fallback: run the managed dll through the SDK runtime.
                    psi = new ProcessStartInfo
                    {
                        FileName = env.DotnetPath!,
                        Arguments = Quote(env.ProvisionerDll!) + " " + args,
                    };
                }

                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardInput = true;
                psi.WorkingDirectory = env.HostSdkDir;
                if (env.ProvisionerDotnetRoot != null && File.Exists(env.ProvisionerExe))
                {
                    // BB PJ1: make the apphost use the root the probe verified (DOTNET_ROOT is a non-x64 install).
                    psi.Environment["DOTNET_ROOT_X64"] = env.ProvisionerDotnetRoot;
                }

                log($"Provisioner build starting for {version}…");
                proc = Process.Start(psi);
                if (proc == null)
                {
                    return new HostBuildOutcome { Success = false, Error = "failed to start provisioner" };
                }

                ChildProcessJob.TryAdd(proc, log);

                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = ReadDiagnosticsAsync(proc.StandardError, onCompiling);

                // Await exit asynchronously so the pooled build thread isn't parked in a blocking 250ms poll,
                // and honor cancellation promptly: closing stdin asks the provisioner (--cancel-on-stdin) to
                // abort cleanly, then we allow a grace period before killing the whole tree.
                if (!await WaitForProcessExitAsync(proc, (int)BuildTimeout.TotalMilliseconds, ct).ConfigureAwait(false))
                {
                    var timedOut = !ct.IsCancellationRequested;
                    proc.StandardInput.Close();
                    if (!await WaitForProcessExitAsync(proc, 15000, CancellationToken.None).ConfigureAwait(false))
                    {
                        KillTree(proc);
                    }
                    if (timedOut)
                    {
                        log($"Provisioner build for {version} timed out after {BuildTimeout.TotalMinutes:n0} minutes.");
                        return new HostBuildOutcome { Success = false, Error = $"timed out after {BuildTimeout.TotalMinutes:n0} minutes", DurationSeconds = sw.Elapsed.TotalSeconds };
                    }
                    log($"Provisioner build for {version} cancelled.");
                    return new HostBuildOutcome { Success = false, Error = "cancelled", DurationSeconds = sw.Elapsed.TotalSeconds };
                }

                var exit = proc.ExitCode;
                var output = await stdout.ConfigureAwait(false);
                var diagnostics = await stderr.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(diagnostics)) Log(log, diagnostics);
                sw.Stop();
                JsonDocument parsed;
                try { parsed = JsonDocument.Parse(output); }
                catch (JsonException ex)
                {
                    throw new InvalidDataException($"Provisioner exit {exit}; missing/invalid result JSON.\n{diagnostics}\n{output}", ex);
                }
                using var document = parsed;
                var result = document.RootElement;
                var status = result.GetProperty("status").GetString();
                var error = result.TryGetProperty("error", out var failure) ? failure.GetString() : null;
                if (exit != 0 || result.GetProperty("contractVersion").GetInt32() != 1 ||
                    !result.GetProperty("success").GetBoolean() || (status != "built" && status != "cached"))
                    return new HostBuildOutcome { Success = false, Status = status,
                        Error = error ?? $"provisioner exit {exit}: {diagnostics}", DurationSeconds = sw.Elapsed.TotalSeconds };
                var host = result.GetProperty("hostDir").GetString()!;
                var manifest = HostPayload.Validate(host, result.GetProperty("cacheKey").GetString());
                if (manifest.Version != version || manifest.EngineStamp != stamp)
                    throw new InvalidDataException("Provisioner returned an unexpected version/engine.");

                log($"Provisioner build for {version} succeeded in {sw.Elapsed.TotalSeconds:n1}s.");
                return new HostBuildOutcome { Success = true, HostDir = host, Status = status, DurationSeconds = sw.Elapsed.TotalSeconds };
            }
            catch (Exception ex)
            {
                try { if (proc != null && !proc.HasExited) KillTree(proc); } catch { }
                return new HostBuildOutcome { Success = false, Error = ex.Message, DurationSeconds = sw.Elapsed.TotalSeconds };
            }
            finally { proc?.Dispose(); }
        }

        /// <summary>Reads the provisioner's stderr to the end (the log text), firing <paramref name="onCompiling"/> as soon as the cache-miss marker line arrives.</summary>
        private static async Task<string> ReadDiagnosticsAsync(StreamReader reader, Action? onCompiling)
        {
            var text = new StringBuilder();
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                text.AppendLine(line);
                if (onCompiling != null && line.Trim() == HostPayload.CompilingMarker)
                {
                    onCompiling();
                }
            }
            return text.ToString();
        }

        /// <summary>
        /// net472 has no <c>Process.WaitForExitAsync</c>: await exit via the <see cref="Process.Exited"/> event
        /// (no thread parked on a blocking wait). Returns true when the process exited; false when the wait was
        /// cut short by <paramref name="timeoutMs"/> elapsing or <paramref name="ct"/> cancelling. Pass
        /// <see cref="Timeout.Infinite"/> to wait until exit-or-cancellation.
        /// </summary>
        private static async Task<bool> WaitForProcessExitAsync(Process proc, int timeoutMs, CancellationToken ct)
        {
            if (proc.HasExited)
            {
                return true;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnExited(object? sender, EventArgs e) => tcs.TrySetResult(true);

            proc.EnableRaisingEvents = true;
            proc.Exited += OnExited;
            try
            {
                // Guard the race where the process exits between the HasExited check and the subscription.
                if (proc.HasExited)
                {
                    return true;
                }

                using (var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var delay = Task.Delay(timeoutMs, delayCts.Token);
                    var done = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
                    if (done == tcs.Task)
                    {
                        delayCts.Cancel(); // retire the pending delay
                        return true;
                    }

                    // The delay won: either the timeout elapsed or the token cancelled.
                    return false;
                }
            }
            finally
            {
                proc.Exited -= OnExited;
            }
        }

        private static string? BundledHostDir()
        {
            try
            {
                var asmDir = Path.GetDirectoryName(typeof(HostProvisionerRunner).Assembly.Location);
                if (string.IsNullOrEmpty(asmDir)) return null;
                return HostArch.BundledSurfaceDir(asmDir!);
            }
            catch
            {
                return null;
            }
        }

        private static void KillTree(Process proc)
        {
            // Kill the provisioner AND its child dotnet build (the actual CPU spike). taskkill /T walks the
            // tree by PID; Process.Kill() is the fallback for just the parent.
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "taskkill.exe",
                    Arguments = $"/T /F /PID {proc.Id}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var k = Process.Start(psi);
                k?.WaitForExit(3000);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
            }
        }

        private static void Log(Action<string> log, string line)
        {
            try { log("  [provisioner] " + line); } catch { }
        }

        private static string Quote(string s) => CommandLine.Quote(s);
    }
}
