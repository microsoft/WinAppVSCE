#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Matched-host builds (WinAppSDK version + owning project) that already failed this VS session. Previews
    /// don't retry them (no retry loop), and a failed background prebuild counts too. Keyed per project
    /// (BB PJ12): one project's broken build must not block another project on the same WinAppSDK version.
    /// Thread-safe.
    /// </summary>
    internal static class FailedHostVersions
    {
        private static readonly HashSet<string> Failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Retrying = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string? Key(string? version, string? project)
        {
            if (string.IsNullOrEmpty(version))
            {
                return null;
            }

            string path;
            try { path = string.IsNullOrEmpty(project) ? "" : Path.GetFullPath(project); }
            catch { path = project ?? ""; }
            return version + "|" + path;
        }

        public static bool Contains(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return false;
            }

            lock (Failed)
            {
                return Failed.Contains(key);
            }
        }

        public static void Add(string version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return;
            }

            lock (Failed)
            {
                Failed.Add(key);
                Retrying.Remove(key);
            }
        }

        /// <summary>BB-025: forget a failure so the next preview (or an explicit Retry) builds again. BB PJ4: that
        /// next build skips the host cache, so a corrupt cache entry can't fail the same way forever.</summary>
        public static void Remove(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return;
            }

            lock (Failed)
            {
                if (Failed.Remove(key))
                {
                    Retrying.Add(key);
                }
            }
        }

        /// <summary>True once after <see cref="Remove"/> forgot a failure: the build being started is a retry.</summary>
        public static bool TakeRetry(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return false;
            }

            lock (Failed)
            {
                return Retrying.Remove(key);
            }
        }

        internal static void ResetForTests()
        {
            lock (Failed)
            {
                Failed.Clear();
                Retrying.Clear();
            }
        }
    }

    /// <summary>
    /// Builds the version-matched preview host for a solution's WinUI projects in the background when the
    /// solution opens, so the first preview of a page that needs Full fidelity finds it cached instead of
    /// waiting on a first-run build. Uses the same shared build as the previews: a preview opened meanwhile
    /// joins it. The prebuild holds no interest in that build, so a preview's Cancel still cancels it.
    /// </summary>
    internal static class MatchedHostPrebuild
    {
        // A solution with dozens of WinUI projects shouldn't queue dozens of builds; previews build the rest.
        internal const int MaxProjects = 8;

        /// <summary>Whether <paramref name="plan"/> calls for building or assembling a matched host ahead of time.</summary>
        public static bool ShouldPrebuild(HostSelection? plan, bool fullFidelityOn, Func<string, string, bool> failed) =>
            fullFidelityOn &&
            plan is { NeedsUpgrade: true } &&
            (plan.Upgrade == HostUpgradeKind.Build || plan.Upgrade == HostUpgradeKind.Thin) &&
            !string.IsNullOrEmpty(plan.TargetVersion) &&
            !string.IsNullOrEmpty(plan.TargetProject) &&
            !failed(plan.TargetVersion!, plan.TargetProject!);

        /// <summary>
        /// Prebuild (or assemble in Thin mode) the matched host for each of <paramref name="projects"/> in turn.
        /// Stops early when <paramref name="fullFidelityOn"/> turns false, the toolchain is missing, or
        /// <paramref name="ct"/> is cancelled. Background thread; never throws except <see cref="OperationCanceledException"/>.
        /// </summary>
        public static async Task RunAsync(
            IEnumerable<string> projects,
            Func<bool> fullFidelityOn,
            Action<string> log,
            CancellationToken ct,
            Func<string, HostSelection>? resolve = null,
            Func<string, string, MatchedHostBuild?>? acquire = null,
            Editor.HostResolutionMode hostMode = Editor.HostResolutionMode.Thin)
        {
            resolve ??= csproj => MatchedHostResolver.Resolve(csproj, _ => { }, hostMode);
            acquire ??= (version, project) => HostProvisionerRunner.Acquire(version, project, log);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var started = 0;

            foreach (var csproj in projects)
            {
                ct.ThrowIfCancellationRequested();
                if (started >= MaxProjects || !fullFidelityOn())
                {
                    return;
                }

                HostSelection plan;
                try
                {
                    plan = resolve(csproj);
                }
                catch (Exception ex)
                {
                    log($"Prebuild: couldn't inspect {Path.GetFileName(csproj)}: {ex.Message}");
                    continue;
                }

                if (!ShouldPrebuild(plan, fullFidelityOn(), FailedHostVersions.Contains) ||
                    !seen.Add(plan.TargetVersion + "|" + plan.TargetProject))
                {
                    continue;
                }

                var version = plan.TargetVersion!;
                if (plan.Upgrade == HostUpgradeKind.Thin && plan.ThinPlan != null)
                {
                    started++;
                    log($"Prebuild: assembling thin WinAppSDK {version} preview host for {Path.GetFileName(plan.TargetProject)}.");
                    var thin = await ThinHostAssembler.EnsureAssembledAsync(plan.ThinPlan, log, cancellation: ct).ConfigureAwait(false);
                    if (thin.Success)
                    {
                        log($"Prebuild: thin WinAppSDK {version} preview host ready ({(thin.CacheHit ? "cached" : "assembled")}, {thin.ElapsedMs} ms).");
                    }
                    else
                    {
                        log($"Prebuild: thin WinAppSDK {version} host fell back ({thin.FallbackReason}); preview will handle fallback on open.");
                    }
                    continue;
                }

                var build = acquire(version, plan.TargetProject!);
                if (build == null)
                {
                    log("Prebuild: no .NET SDK, so matched preview hosts are built on demand (or not at all).");
                    return;
                }

                started++;
                // Observe only: a preview that joins owns the interest, so its Cancel can stop the build.
                build.Release(cancelIfLast: false);
                log($"Prebuild: preparing the WinAppSDK {version} preview host for {Path.GetFileName(plan.TargetProject)}.");

                HostBuildOutcome outcome;
                try
                {
                    outcome = await build.Completion.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    outcome = new HostBuildOutcome { Success = false, Error = ex.Message };
                }

                if (outcome.Success)
                {
                    log($"Prebuild: WinAppSDK {version} preview host ready ({outcome.Status}, {outcome.DurationSeconds:n1}s).");
                }
                else if (outcome.Error == "cancelled")
                {
                    log($"Prebuild: WinAppSDK {version} preview host build was cancelled.");
                }
                else
                {
                    FailedHostVersions.Add(version, plan.TargetProject);
                    log($"Prebuild: WinAppSDK {version} preview host build failed ({outcome.Error}); previews stay on the bundled host.");
                }
            }
        }
    }
}
