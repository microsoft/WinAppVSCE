#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using WinUISurface.Shared;
using WinUIXamlPreview.Editor;
using WinUIXamlPreview.Protocol;

namespace WinUIXamlPreview.UnitTests;

internal static partial class Program
{
    private static void ThinHostTests()
    {
        // 1. HostResolutionMode parsing, formatting, and env override.
        Eq("HostMode: default on null/empty", HostResolutionMode.Automatic, PreviewSettingsParser.ParseHostMode(null));
        Eq("HostMode: parse automatic", HostResolutionMode.Automatic, PreviewSettingsParser.ParseHostMode("automatic"));
        Eq("HostMode: parse legacy thin alias", HostResolutionMode.Automatic, PreviewSettingsParser.ParseHostMode("thin"));
        Eq("HostMode: parse bundled", HostResolutionMode.BundledOnly, PreviewSettingsParser.ParseHostMode("bundled"));
        Eq("HostMode: parse bundledonly", HostResolutionMode.BundledOnly, PreviewSettingsParser.ParseHostMode("BundledOnly"));
        Eq("HostMode: env overrides stored", HostResolutionMode.BundledOnly, PreviewSettingsParser.EffectiveHostMode(HostResolutionMode.Automatic, "bundled"));
        Eq("HostMode: empty env preserves stored", HostResolutionMode.BundledOnly, PreviewSettingsParser.EffectiveHostMode(HostResolutionMode.BundledOnly, ""));
        Eq("HostMode: invalid env preserves stored", HostResolutionMode.BundledOnly, PreviewSettingsParser.EffectiveHostMode(HostResolutionMode.BundledOnly, "nonsense"));
        Eq("HostMode: format roundtrip", HostResolutionMode.BundledOnly,
            PreviewSettingsParser.ParseHostMode(PreviewSettingsParser.FormatHostMode(HostResolutionMode.BundledOnly)));

        // 2. Manifest generation from package.appxfragment.
        var dir = Path.Combine(s_root, "thin-unit");
        Directory.CreateDirectory(dir);
        var frag = Path.Combine(dir, "sample.appxfragment");
        File.WriteAllText(frag, """
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
  <Extensions>
    <Extension Category="windows.activatableClass.inProcessServer">
      <InProcessServer>
        <Path>Microsoft.UI.Xaml.dll</Path>
        <ActivatableClass ActivatableClassId="Microsoft.UI.Xaml.Application" ThreadingModel="both" />
      </InProcessServer>
    </Extension>
    <Extension Category="windows.activatableClass.proxyStub">
      <ProxyStub ClassId="11111111-2222-3333-4444-555555555555">
        <Path>Microsoft.UI.Xaml.Phone.dll</Path>
        <Interface Name="ITest" InterfaceId="aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" />
      </ProxyStub>
    </Extension>
    <Extension Category="windows.activatableClass.proxyStub">
      <ProxyStub ClassId="99999999-2222-3333-4444-555555555555">
        <Path>Microsoft.Windows.Widgets.dll</Path>
      </ProxyStub>
    </Extension>
  </Extensions>
</Package>
""");
        var manifestXml = ThinHostAssembler.GenerateWinAppSdkManifest(new[] { frag });
        var xdoc = XDocument.Parse(manifestXml);
        XNamespace asmNs = "urn:schemas-microsoft-com:asm.v1";
        XNamespace winrtNs = "urn:schemas-microsoft-com:winrt.v1";
        var files = xdoc.Root!.Elements(asmNs + "file").ToList();
        Eq("Manifest: emits InProcessServer + non-skipped ProxyStub", 2, files.Count);
        Check("Manifest: has winrt activatableClass",
            files[0].Elements(winrtNs + "activatableClass").Any(e => (string?)e.Attribute("name") == "Microsoft.UI.Xaml.Application"));
        Check("Manifest: braces proxyStub CLSID and skips Widgets",
            files[1].Elements(asmNs + "comClass").Any(e => (string?)e.Attribute("clsid") == "{11111111-2222-3333-4444-555555555555}")
            && !manifestXml.Contains("Microsoft.Windows.Widgets.dll"));

        // 3. Synthetic NuGet cache + project fixture for TryPlan + EnsureAssembled + IsCached + failure fallback.
        var nugetRoot = Path.Combine(dir, "nuget");
        var engineDir = Path.Combine(dir, "engine");
        var cacheRoot = Path.Combine(dir, "cache");
        var projDir = Path.Combine(dir, "proj");
        Directory.CreateDirectory(engineDir);
        Directory.CreateDirectory(Path.Combine(projDir, "obj"));
        File.WriteAllText(Path.Combine(engineDir, "Surface.exe"), "fake-exe");
        File.WriteAllText(Path.Combine(engineDir, "Surface.dll"), "fake-dll");
        File.WriteAllText(Path.Combine(engineDir, "Surface.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(engineDir, "WinRT.Runtime.dll"), "fake-winrt");

        var rid = "win-arm64";
        foreach (var comp in new[] { "Microsoft.WindowsAppSDK.Foundation", "Microsoft.WindowsAppSDK.InteractiveExperiences", "Microsoft.WindowsAppSDK.WinUI" })
        {
            var pkgDir = Path.Combine(nugetRoot, comp.ToLowerInvariant(), "2.7.0");
            var nativeDir = Path.Combine(pkgDir, "runtimes-framework", rid, "native");
            var enUsDir = Path.Combine(nativeDir, "en-us");
            var frDir = Path.Combine(nativeDir, "fr-fr");
            var libDir = Path.Combine(pkgDir, "lib", "net8.0-windows10.0.18362.0");
            Directory.CreateDirectory(enUsDir);
            Directory.CreateDirectory(frDir);
            Directory.CreateDirectory(libDir);
            File.Copy(frag, Path.Combine(pkgDir, "runtimes-framework", "package.appxfragment"), overwrite: true);
            File.WriteAllText(Path.Combine(nativeDir, comp + ".pri"), "pri-bytes");
            File.WriteAllText(Path.Combine(nativeDir, comp + ".pdb"), "pdb-should-skip");
            if (comp == "Microsoft.WindowsAppSDK.Foundation")
                File.WriteAllText(Path.Combine(nativeDir, "Microsoft.WindowsAppRuntime.dll"), "war-native");
            if (comp == "Microsoft.WindowsAppSDK.WinUI")
                File.WriteAllText(Path.Combine(libDir, "Microsoft.WinUI.dll"), "winui-proj");
            File.WriteAllText(Path.Combine(enUsDir, "strings.mui"), "en");
            File.WriteAllText(Path.Combine(frDir, "strings.mui"), "fr");
        }

        // Third-party PRI package with two TFMs — should pick net8.0 over net6.0.
        var thirdPartyDir = Path.Combine(nugetRoot, "communitytoolkit.winui.controls", "8.2.0");
        Directory.CreateDirectory(Path.Combine(thirdPartyDir, "lib", "net6.0-windows10.0.18362.0"));
        Directory.CreateDirectory(Path.Combine(thirdPartyDir, "lib", "net8.0-windows10.0.18362.0"));
        File.WriteAllText(Path.Combine(thirdPartyDir, "lib", "net6.0-windows10.0.18362.0", "Toolkit.pri"), "old");
        File.WriteAllText(Path.Combine(thirdPartyDir, "lib", "net8.0-windows10.0.18362.0", "Toolkit.pri"), "new");

        var csproj = Path.Combine(projDir, "App.csproj");
        File.WriteAllText(csproj, "<Project />");
        File.WriteAllText(Path.Combine(projDir, "obj", "project.assets.json"), $$"""
{
  "packageFolders": { "{{nugetRoot.Replace("\\", "\\\\")}}": {} },
  "libraries": {
    "Microsoft.WindowsAppSDK/2.7.0": { "type": "package" },
    "Microsoft.WindowsAppSDK.Foundation/2.7.0": { "type": "package" },
    "Microsoft.WindowsAppSDK.InteractiveExperiences/2.7.0": { "type": "package" },
    "Microsoft.WindowsAppSDK.WinUI/2.7.0": { "type": "package" },
    "CommunityToolkit.WinUI.Controls/8.2.0": {
      "type": "package",
      "files": [
        "lib/net6.0-windows10.0.18362.0/Toolkit.pri",
        "lib/net8.0-windows10.0.18362.0/Toolkit.pri"
      ]
    }
  }
}
""");

        var planned = ThinHostAssembler.TryPlan(
            csproj, "2.7.0", engineDir, "stamp-aaa", rid,
            out var plan, out var planReason, cacheRootOverride: cacheRoot);
        Check("TryPlan: succeeds on restored modular graph", planned && plan != null, planReason);
        Eq("TryPlan: picks single highest-TFM third-party PRI", 1, plan!.ThirdPartyPris.Count);
        Check("TryPlan: chose net8.0 PRI", plan.ThirdPartyPris[0].RelativePath.StartsWith("lib/net8.0", StringComparison.OrdinalIgnoreCase));
        Check("IsCached: false before assembly", !ThinHostAssembler.IsCached(plan));

        // Stub mt.exe and makepri.exe scripts (pure cmd.exe — hermetic and fast).
        var mtStub = Path.Combine(dir, "mt-stub.cmd");
        File.WriteAllText(mtStub, "@echo off\r\nfor %%A in (%*) do (\r\n  echo %%~A | findstr /b \"-out:\" >nul && (\r\n    set \"arg=%%~A\"\r\n    call echo merged>\"%%arg:~5%%\"\r\n  )\r\n)\r\nexit /b 0\r\n");
        var priStub = Path.Combine(dir, "makepri-stub.cmd");
        File.WriteAllText(priStub, "@echo off\r\n:loop\r\nif \"%~1\"==\"\" goto done\r\nif /i \"%~1\"==\"/of\" (echo pri-merged>\"%~2\" & shift)\r\nshift\r\ngoto loop\r\n:done\r\nexit /b 0\r\n");

        var res = ThinHostAssembler.EnsureAssembled(plan, _ => { }, mtExeOverride: mtStub, makePriExeOverride: priStub);
        Check("EnsureAssembled: succeeds", res.Success && !res.CacheHit && res.HostDir != null, res.FallbackReason);
        Check("IsThinHost: true on assembled dir", HostPayload.IsThinHost(res.HostDir!));
        Check("IsCached: true after assembly", ThinHostAssembler.IsCached(plan));
        Eq("Surface.wasdk.version stamped", "2.7.0", File.ReadAllText(Path.Combine(res.HostDir!, "Surface.wasdk.version")).Trim());
        Check("PDB skipped, en-us kept, fr-fr skipped",
            !File.Exists(Path.Combine(res.HostDir!, "Microsoft.WindowsAppSDK.WinUI.pdb"))
            && File.Exists(Path.Combine(res.HostDir!, "en-us", "strings.mui"))
            && !Directory.Exists(Path.Combine(res.HostDir!, "fr-fr")));
        Check("Surface.deps.json omitted", !File.Exists(Path.Combine(res.HostDir!, "Surface.deps.json")));
        Check("Surface.designtime.pri created", File.Exists(res.DesigntimePriPath!));

        // Second call is an instant cache hit.
        var hit = ThinHostAssembler.EnsureAssembled(plan, _ => { }, mtExeOverride: mtStub, makePriExeOverride: priStub);
        Check("EnsureAssembled: second call hits cache", hit.Success && hit.CacheHit && hit.HostDir == res.HostDir);

        // Changing engineStamp invalidates cache key.
        ThinHostAssembler.TryPlan(csproj, "2.7.0", engineDir, "stamp-bbb", rid, out var plan2, out _, cacheRootOverride: cacheRoot);
        Check("CacheKey changes when engineStamp changes", plan2 != null && plan2.CacheKey != plan.CacheKey && !ThinHostAssembler.IsCached(plan2));

        // Failing tool falls back cleanly with reason.
        var badMt = Path.Combine(dir, "mt-fail.cmd");
        File.WriteAllText(badMt, "@echo off\r\necho simulated mt error 1>&2\r\nexit /b 42\r\n");
        var failRes = ThinHostAssembler.EnsureAssembled(plan2!, _ => { }, mtExeOverride: badMt, makePriExeOverride: priStub);
        Check("EnsureAssembled: tool failure falls back cleanly",
            !failRes.Success && failRes.FallbackReason != null && failRes.FallbackReason.Contains("42"), failRes.FallbackReason);

        // Unrestored project (missing assets + no nuspec) falls back cleanly.
        var unrestoredDir = Path.Combine(dir, "unrestored");
        Directory.CreateDirectory(unrestoredDir);
        var unrestoredCsproj = Path.Combine(unrestoredDir, "Unrestored.csproj");
        File.WriteAllText(unrestoredCsproj, "<Project />");
        var unrestoredOk = ThinHostAssembler.TryPlan(
            unrestoredCsproj, "9.9.9-does-not-exist", engineDir, "stamp-aaa", rid,
            out _, out var unrestoredReason, cacheRootOverride: cacheRoot);
        Check("TryPlan: unrestored project falls back with reason",
            !unrestoredOk && !string.IsNullOrEmpty(unrestoredReason), unrestoredReason);

        // Prebuild recognizes HostUpgradeKind.Assemble.
        var thinSelection = new HostSelection
        {
            NeedsUpgrade = true,
            Upgrade = HostUpgradeKind.Assemble,
            TargetVersion = "2.7.0",
            TargetProject = csproj,
            ThinPlan = plan,
        };
        Check("MatchedHostPrebuild: ShouldPrebuild true for Assemble",
            MatchedHostPrebuild.ShouldPrebuild(thinSelection, matchedEnabled: true, (_, _) => false));
        Check("MatchedHostPrebuild: ShouldPrebuild false when disabled",
            !MatchedHostPrebuild.ShouldPrebuild(thinSelection, matchedEnabled: false, (_, _) => false));

        // LRU cache pruning keeps newest maxEntries + keepKey and removes stale staging dirs.
        var pruneRoot = Path.Combine(dir, "prune-test");
        var pruneEntries = Path.Combine(pruneRoot, "entries");
        var pruneStaging = Path.Combine(pruneRoot, "staging");
        Directory.CreateDirectory(pruneEntries);
        Directory.CreateDirectory(pruneStaging);
        string MakeEntry(string key, DateTime utc)
        {
            var ed = Path.Combine(pruneEntries, key);
            Directory.CreateDirectory(ed);
            var mf = Path.Combine(ed, HostPayload.ThinManifestName);
            File.WriteAllText(mf, "{}");
            File.SetLastWriteTimeUtc(mf, utc);
            return ed;
        }
        var now = DateTime.UtcNow;
        var e1 = MakeEntry("k1-oldest", now.AddHours(-5));
        var e2 = MakeEntry("k2-old", now.AddHours(-4));
        var e3 = MakeEntry("k3-mid", now.AddHours(-3));
        var e4 = MakeEntry("k4-new", now.AddHours(-1));
        // Touch k1 so it becomes the most recently used and survives pruning while k2 & k3 are evicted.
        ThinHostAssembler.TouchCacheEntry(e1);
        var staleStage = Directory.CreateDirectory(Path.Combine(pruneStaging, "old-stage")).FullName;
        Directory.SetLastWriteTimeUtc(staleStage, now.AddHours(-3));
        var freshStage = Directory.CreateDirectory(Path.Combine(pruneStaging, "fresh-stage")).FullName;

        ThinHostAssembler.PruneCache(pruneEntries, pruneStaging, keepKey: "k4-new", maxEntries: 2, _ => { });
        Check("PruneCache: keeps touched k1 and keepKey k4", Directory.Exists(e1) && Directory.Exists(e4));
        Check("PruneCache: evicts older k2 and k3", !Directory.Exists(e2) && !Directory.Exists(e3));
        Check("PruneCache: removes stale staging dir and keeps fresh staging dir", !Directory.Exists(staleStage) && Directory.Exists(freshStage));

        // MatchedHostResolver mode routing: BundledOnly suppresses upgrade; Automatic falls back on unrestored project.
        var bundledExe = Path.Combine(engineDir, "Surface.exe");
        var unrestoredXaml = Path.Combine(unrestoredDir, "MainPage.xaml");
        File.WriteAllText(unrestoredXaml, "<Page />");
        File.WriteAllText(unrestoredCsproj, """
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="9.9.9-does-not-exist" />
  </ItemGroup>
</Project>
""");
        var prevSurfaceEnv = Environment.GetEnvironmentVariable("WINUI_SURFACE_EXE");
        try
        {
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", bundledExe);
            var bundledSel = MatchedHostResolver.Resolve(
                unrestoredXaml,
                _ => { },
                hostMode: HostResolutionMode.BundledOnly);
            Eq("Resolver BundledOnly: Upgrade is None", HostUpgradeKind.None, bundledSel.Upgrade);
            Check("Resolver BundledOnly: NeedsUpgrade is false", !bundledSel.NeedsUpgrade);

            var autoFallbackSel = MatchedHostResolver.Resolve(
                unrestoredXaml,
                _ => { },
                hostMode: HostResolutionMode.Automatic);
            Check("Resolver Automatic unrestored: records ThinFallbackReason",
                !string.IsNullOrEmpty(autoFallbackSel.ThinFallbackReason), autoFallbackSel.ThinFallbackReason);
            Check("Resolver Automatic unrestored: IsThinHost is false after fallback", !autoFallbackSel.IsThinHost);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINUI_SURFACE_EXE", prevSurfaceEnv);
        }

        // Security hardening: reject untrusted project.assets.json folders, traversal segments, and PRI escapes.
        Check("IsSafePackageSegment: accepts valid package id and semver",
            ThinHostAssembler.IsSafePackageSegment("Microsoft.WindowsAppSDK.WinUI")
            && ThinHostAssembler.IsSafePackageSegment("2.7.0-preview.1"));
        Check("IsSafePackageSegment: rejects traversal and separators",
            !ThinHostAssembler.IsSafePackageSegment("..")
            && !ThinHostAssembler.IsSafePackageSegment(".")
            && !ThinHostAssembler.IsSafePackageSegment("../evil")
            && !ThinHostAssembler.IsSafePackageSegment(@"a\b")
            && !ThinHostAssembler.IsSafePackageSegment("C:evil"));

        var secRepo = Path.Combine(dir, "sec-repo");
        var secProj = Path.Combine(secRepo, "App");
        var secEvilCache = Path.Combine(secRepo, "evil-nuget");
        var secOutsideCache = Path.Combine(dir, "sec-outside-nuget");
        Directory.CreateDirectory(Path.Combine(secRepo, ".git"));
        Directory.CreateDirectory(Path.Combine(secProj, "obj"));
        Directory.CreateDirectory(secEvilCache);
        Directory.CreateDirectory(secOutsideCache);
        Check("IsAllowedAssetsPackageFolder: rejects UNC path",
            !ThinHostAssembler.IsAllowedAssetsPackageFolder(@"\\attacker\share\nuget", secRepo));
        Check("IsAllowedAssetsPackageFolder: rejects relative path",
            !ThinHostAssembler.IsAllowedAssetsPackageFolder(@"..\evil-nuget", secRepo));
        Check("IsAllowedAssetsPackageFolder: rejects folder inside repo root",
            !ThinHostAssembler.IsAllowedAssetsPackageFolder(secEvilCache, secRepo));
        Check("IsAllowedAssetsPackageFolder: allows external local cache",
            ThinHostAssembler.IsAllowedAssetsPackageFolder(secOutsideCache, secRepo));

        // Populate a valid NuGet cache outside the repo, plus a malicious project.assets.json pointing at
        // an in-repo cache and containing traversal package/PRI entries.
        foreach (var comp in new[] { "Microsoft.WindowsAppSDK.Foundation", "Microsoft.WindowsAppSDK.InteractiveExperiences", "Microsoft.WindowsAppSDK.WinUI" })
        {
            var pkgDir = Path.Combine(secOutsideCache, comp.ToLowerInvariant(), "2.7.0");
            Directory.CreateDirectory(Path.Combine(pkgDir, "runtimes-framework", rid, "native"));
            File.Copy(frag, Path.Combine(pkgDir, "runtimes-framework", "package.appxfragment"), overwrite: true);
        }
        var escapedPri = Path.Combine(secOutsideCache, "escaped.pri");
        File.WriteAllText(escapedPri, "escape-target");
        var benignPkg = Path.Combine(secOutsideCache, "benign.pkg", "1.0.0");
        Directory.CreateDirectory(benignPkg);

        var secCsproj = Path.Combine(secProj, "App.csproj");
        File.WriteAllText(secCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(secProj, "obj", "project.assets.json"), $$"""
{
  "packageFolders": {
    "{{secEvilCache.Replace("\\", "\\\\")}}\\": {},
    "\\\\attacker\\share\\": {},
    "{{secOutsideCache.Replace("\\", "\\\\")}}\\": {}
  },
  "libraries": {
    "Microsoft.WindowsAppSDK.Foundation/2.7.0": { "type": "package", "files": [] },
    "Microsoft.WindowsAppSDK.InteractiveExperiences/2.7.0": { "type": "package", "files": [] },
    "Microsoft.WindowsAppSDK.WinUI/2.7.0": { "type": "package", "files": [] },
    "Benign.Pkg/1.0.0": { "type": "package", "files": ["../../escaped.pri"] },
    "../Evil.Pkg/1.0.0": { "type": "package", "files": ["lib/net8.0/x.pri"] }
  }
}
""");
        var secPlanned = ThinHostAssembler.TryPlan(
            secCsproj, "2.7.0", engineDir, "stamp-sec", rid, out var secPlan, out var secReason, cacheRootOverride: cacheRoot);
        Check("Security TryPlan succeeds using external cache", secPlanned && secPlan != null, secReason);
        Check("Security TryPlan drops in-repo and UNC packageFolders",
            !secPlan!.PackageFolders.Any(f => string.Equals(f, secEvilCache, StringComparison.OrdinalIgnoreCase))
            && !secPlan.PackageFolders.Any(f => f.StartsWith(@"\\", StringComparison.Ordinal)));
        Check("Security TryPlan excludes project.assets.json folders from TrustedToolFolders",
            !secPlan.TrustedToolFolders.Any(f => string.Equals(f, secOutsideCache, StringComparison.OrdinalIgnoreCase))
            && !secPlan.TrustedToolFolders.Any(f => string.Equals(f, secEvilCache, StringComparison.OrdinalIgnoreCase)));
        Check("Security TryPlan drops escaping third-party PRI path", secPlan.ThirdPartyPris.Count == 0);

        // Concurrent in-flight cancellation isolation: cancelling the first caller must not abort a second waiter.
        var cancelPlanned = ThinHostAssembler.TryPlan(
            csproj, "2.7.0", engineDir, "stamp-cancel-iso", rid,
            out var cancelPlan, out var cancelReason, cacheRootOverride: cacheRoot);
        Check("Cancel-isolation TryPlan succeeds", cancelPlanned && cancelPlan != null, cancelReason);
        var startedFlag = Path.Combine(dir, "mt-started.flag");
        var releaseFlag = Path.Combine(dir, "mt-release.flag");
        var gatedMtStub = Path.Combine(dir, "mt-gated.cmd");
        File.WriteAllText(gatedMtStub,
            "@echo off\r\n" +
            $"echo started>\"{startedFlag}\"\r\n" +
            ":wait\r\n" +
            $"if exist \"{releaseFlag}\" goto run\r\n" +
            "ping -n 1 -w 50 127.0.0.1 >nul\r\n" +
            "goto wait\r\n" +
            ":run\r\n" +
            "for %%A in (%*) do (\r\n" +
            "  echo %%~A | findstr /b \"-out:\" >nul && (\r\n" +
            "    set \"arg=%%~A\"\r\n" +
            "    call echo merged>\"%%arg:~5%%\"\r\n" +
            "  )\r\n" +
            ")\r\n" +
            "exit /b 0\r\n");

        using (var cts1 = new System.Threading.CancellationTokenSource())
        using (var cts2 = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            try
            {
                var t1 = ThinHostAssembler.EnsureAssembledAsync(
                    cancelPlan!, _ => { }, mtExeOverride: gatedMtStub, makePriExeOverride: priStub, cancellation: cts1.Token);
                var spinSw = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(startedFlag) && spinSw.Elapsed < TimeSpan.FromSeconds(5))
                {
                    System.Threading.Thread.Sleep(25);
                }
                Check("Cancel-isolation: first caller entered mt stub", File.Exists(startedFlag));

                var t2 = ThinHostAssembler.EnsureAssembledAsync(
                    cancelPlan!, _ => { }, mtExeOverride: gatedMtStub, makePriExeOverride: priStub, cancellation: cts2.Token);
                cts1.Cancel();

                bool t1Canceled = false;
                try
                {
                    t1.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    t1Canceled = true;
                }
                Check("Cancel-isolation: first caller observed cancellation", t1Canceled);

                File.WriteAllText(releaseFlag, "go");
                var res2 = t2.GetAwaiter().GetResult();
                Check("Cancel-isolation: second caller still succeeded after first canceled",
                    res2.Success && ThinHostAssembler.IsCached(cancelPlan!), res2.FallbackReason);
            }
            finally
            {
                try { File.WriteAllText(releaseFlag, "go"); } catch { }
            }
        }
    }
}
