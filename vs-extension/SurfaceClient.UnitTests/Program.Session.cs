#nullable enable

using System;
using WinUIXamlPreview.UI;

namespace WinUIXamlPreview.UnitTests;

// PreviewSessionState / RestartPolicy / PreviewErrorText: the preview pane's lifecycle decisions, driven through
// the orderings that are hard to hit by hand (stale spares, holds racing a spare, superseded upgrades).
internal static partial class Program
{
    private static void SessionTests()
    {
        // ---- parking lot (live surface handoff between previews) ----
        {
            var lot = new ParkingLot<string>(capacity: 2);
            Check("park: nothing displaced", lot.Park(@"C:\a.xaml", "a1").Count == 0);
            Eq("take: other path", null, lot.TryTake(@"C:\b.xaml", _ => true));
            Eq("take: rejected stays parked", null, lot.TryTake(@"C:\a.xaml", _ => false));
            Eq("take: path is case-insensitive", "a1", lot.TryTake(@"c:\A.XAML", _ => true));
            Eq("take: only once", null, lot.TryTake(@"C:\a.xaml", _ => true));

            lot.Park(@"C:\a.xaml", "a1");
            var replaced = lot.Park(@"C:\a.xaml", "a2");
            Check("park: same path replaces", replaced.Count == 1 && replaced[0] == "a1");
            lot.Park(@"C:\b.xaml", "b1");
            var evicted = lot.Park(@"C:\c.xaml", "c1");
            Check("park: over capacity drops the oldest", evicted.Count == 1 && evicted[0] == "a2", string.Join(",", evicted));
            Check("remove: present", lot.Remove("b1"));
            Check("remove: already gone", !lot.Remove("b1"));
            Eq("clear: returns the rest", 1, lot.Clear().Count);

            // Cross-tab adoption: TryTakeAny picks the newest usable entry across keys.
            lot.Park(@"C:\a.xaml", "proj1-old");
            lot.Park(@"C:\b.xaml", "proj1-new");
            Eq("takeAny: rejected stays parked", null, lot.TryTakeAny(_ => false));
            Eq("takeAny: newest matching entry wins", "proj1-new", lot.TryTakeAny(v => v.StartsWith("proj1")));
            Eq("takeAny: next matching entry", "proj1-old", lot.TryTakeAny(v => v.StartsWith("proj1")));
            Eq("takeAny: empty returns null", null, lot.TryTakeAny(_ => true));
        }

        // ---- spare warming / staleness ----
        {
            var s = new PreviewSessionState();
            Eq("warm: no launch config", null, s.TryBeginSpareWarm(hasSpare: false, hasLaunchConfig: false, disposed: false));
            Eq("warm: spare already present", null, s.TryBeginSpareWarm(true, true, false));
            Eq("warm: disposed", null, s.TryBeginSpareWarm(false, true, true));
            var gen = s.TryBeginSpareWarm(false, true, false);
            Eq("warm: starts at current gen", (int?)0, gen);
            Check("warm: warming", s.SpareWarming);
            Eq("warm: only one at a time", null, s.TryBeginSpareWarm(false, true, false));
            Eq("ready: current gen kept", SpareReadyAction.Keep, s.OnSpareReady(gen!.Value, disposed: false));
            Check("ready: warming cleared", !s.SpareWarming);
        }

        {
            var s = new PreviewSessionState();
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            s.OnTeardown(); // doc switch while warming
            Eq("ready after doc switch: discarded", SpareReadyAction.Discard, s.OnSpareReady(gen, false));
            Eq("failed after doc switch: nothing", SpareFailedAction.None, s.OnSpareStartFailed(gen));
            var gen2 = s.TryBeginSpareWarm(false, true, false)!.Value;
            Eq("stale failure doesn't clear the newer warm", SpareFailedAction.None, s.OnSpareStartFailed(gen));
            Check("newer warm still warming", s.SpareWarming);
            Eq("newer warm becomes ready", SpareReadyAction.Keep, s.OnSpareReady(gen2, false));
        }

        {
            var s = new PreviewSessionState();
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            Eq("ready after dispose: discarded", SpareReadyAction.Discard, s.OnSpareReady(gen, disposed: true));
        }

        // ---- theme swap ----
        {
            var s = new PreviewSessionState();
            Check("theme: needs a client", !s.CanThemeSwap(false, true, true));
            Check("theme: needs a path", !s.CanThemeSwap(true, false, true));
            Check("theme: needs an exe", !s.CanThemeSwap(true, true, false));
            Check("theme: allowed", s.CanThemeSwap(true, true, true));
            s.BeginUpgrade();
            Check("theme: blocked during upgrade", !s.CanThemeSwap(true, true, true));
        }

        // ---- hold render errors while a full-fidelity upgrade is in flight ----
        {
            var s = new PreviewSessionState();
            Check("held error: no upgrade → show", !s.ShouldHoldError(false, false, false));
            var gen = s.BeginUpgrade();
            Check("held error: bundled error during upgrade → hold", s.ShouldHoldError(false, false, false));
            Check("held error: not-designable → show", !s.ShouldHoldError(true, false, false));
            Check("held error: has a render → banner, not held", !s.ShouldHoldError(false, true, false));
            Check("held error: matched host's own error → show", !s.ShouldHoldError(false, false, true));
            s.AbortUpgradeStart();
            Check("held error: upgrade aborted → show", !s.ShouldHoldError(false, false, false));
            s.BeginUpgrade();
            s.CancelUpgrade(byUser: true);
            Check("held error: cancelled → show", !s.ShouldHoldError(false, false, false));
        }

        {
            var s = new PreviewSessionState();
            var oldGen = s.TryBeginSpareWarm(false, true, false)!.Value; // old-theme spare warming
            s.BeginThemeSwap();
            Check("theme: old warm invalidated", !s.SpareWarming);
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            Check("theme: pending for new gen", s.ThemeSwapPendingFor(gen));
            Check("theme: not pending for old gen", !s.ThemeSwapPendingFor(oldGen));
            Eq("theme: old-theme spare ready → discarded", SpareReadyAction.Discard, s.OnSpareReady(oldGen, false));
            Eq("theme: new spare ready → swap", SpareReadyAction.CompleteThemeSwap, s.OnSpareReady(gen, false));
        }

        {
            var s = new PreviewSessionState();
            s.BeginThemeSwap();
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            Eq("theme: spare fails → cold restart", SpareFailedAction.RestartForTheme, s.OnSpareStartFailed(gen));
        }

        {
            var s = new PreviewSessionState();
            s.BeginThemeSwap();
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            s.OnTeardown(); // doc switch mid swap
            Check("theme: doc switch cancels the swap", !s.ThemeSwapPendingFor(gen));
            Eq("theme: then spare failure is ignored", SpareFailedAction.None, s.OnSpareStartFailed(gen));
        }

        {
            var s = new PreviewSessionState();
            s.BeginThemeSwap();
            var gen = s.TryBeginSpareWarm(false, true, false)!.Value;
            HoldAfterRender(s, out _);
            Eq("theme + held edit: swap wins (it renders the latest text)", SpareReadyAction.CompleteThemeSwap, s.OnSpareReady(gen, false));
        }

        // ---- held edit ----
        {
            var s = new PreviewSessionState();
            s.OnNewActiveClient();
            Eq("hold: fresh process renders now", HoldDecision.RenderNow, s.TryHoldEdit(() => throw new Exception("must not warm"), out _));
        }

        {
            var s = new PreviewSessionState();
            s.OnRenderSucceeded();
            Eq("hold: nothing coming → render now", HoldDecision.RenderNow, s.TryHoldEdit(() => false, out _));
            Check("hold: not held", !s.EditAwaitingSpare);
        }

        {
            var s = new PreviewSessionState();
            var gen = HoldAfterRender(s, out var seq);
            Check("hold: held", s.EditAwaitingSpare);
            Eq("hold: second edit joins", HoldDecision.AlreadyHeld, s.TryHoldEdit(() => true, out _));
            Eq("hold: spare ready → drain", SpareReadyAction.DrainHeldEdit, s.OnSpareReady(gen, false));
            s.EndHold();
            Check("hold: timeout after drain is a no-op", !s.HoldTimedOut(seq, false));
        }

        {
            var s = new PreviewSessionState();
            var gen = HoldAfterRender(s, out var seq);
            Check("hold: timeout fires while waiting", s.HoldTimedOut(seq, false));
            Check("hold: timeout ignored after dispose", !s.HoldTimedOut(seq, true));
            Eq("hold: spare fails → render in place", SpareFailedAction.RenderHeldEditInPlace, s.OnSpareStartFailed(gen));
        }

        {
            var s = new PreviewSessionState();
            HoldAfterRender(s, out var seq1);
            s.EndHold();
            s.InvalidateSpare();
            HoldAfterRender(s, out var seq2);
            Check("hold: a newer hold gets a new seq", seq2 != seq1);
            Check("hold: the old hold's timeout is a no-op", !s.HoldTimedOut(seq1, false));
            Check("hold: the newer hold's timeout fires", s.HoldTimedOut(seq2, false));
        }

        {
            var s = new PreviewSessionState();
            HoldAfterRender(s, out var seq);
            s.OnTeardown(); // doc switch while held
            Check("hold: doc switch drops the hold", !s.EditAwaitingSpare);
            Check("hold: its timeout is a no-op", !s.HoldTimedOut(seq, false));
        }

        {
            var s = new PreviewSessionState();
            s.OnRenderSucceeded();
            s.OnSparePromoted();
            s.OnNewActiveClient();
            Check("promote: render pending", s.PromotedRenderPending);
            Eq("hold: promoted render in flight → hold without warming",
                HoldDecision.Held, s.TryHoldEdit(() => throw new Exception("must not warm"), out _));
            Check("error on fresh promoted spare → render held edit now", s.OnRenderError());
            Check("error: pending cleared", !s.PromotedRenderPending);
            Check("error: second error doesn't re-render", !s.OnRenderError());
        }

        {
            var s = new PreviewSessionState();
            Check("error without promotion → nothing", !s.OnRenderError());
            s.OnSparePromoted();
            Check("error after promotion, nothing held → nothing", !s.OnRenderError());
        }

        {
            var s = new PreviewSessionState();
            HoldAfterRender(s, out _);
            s.OnSparePromoted();
            Check("promote satisfies the held edit", !s.EditAwaitingSpare);
        }

        // ---- surface death / restart budget ----
        {
            var s = new PreviewSessionState();
            Check("risky: unknown doc", !s.IsRisky(@"C:\a\Page.xaml"));
            Check("risky: null path", !s.IsRisky(null));
            Eq("death before first frame: recover", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
            Check("death before first frame: not risky", !s.IsRisky(@"C:\a\Page.xaml"));
            s.OnUserReload();
            s.OnRenderSucceeded();
            Eq("death: recover", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
            Check("death: doc learned risky (case-insensitive)", s.IsRisky(@"c:\A\page.XAML"));
            Eq("death: recover 2", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
            Eq("death: recover 3", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
            Eq("death: budget spent → give up", ActiveDeathAction.GiveUp, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
            Check("death: exhausted", s.Restarts.Exhausted);
            Eq("death: give-up counts every death in a row", 4, s.Restarts.Deaths);
            Eq("disconnected detail: gave up", true,
                PreviewErrorText.DisconnectedDetail(s.Restarts.Exhausted, s.Restarts.Deaths).StartsWith("The preview stopped 4 times in a row"));
            s.OnUserReload();
            Eq("reload refunds the budget", 0, s.Restarts.Attempts);
            Eq("death: recovers again after reload", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Page.xaml", false, false));
        }

        // Cross-tab warm adoption preserves ActiveProcessRendered so a §36 crash on the adopted 2nd render learns risky.
        {
            var s = new PreviewSessionState();
            s.OnNewDocument();
            s.OnCrossTabAdopted();
            Check("cross-tab adopt: ActiveProcessRendered stays true", s.ActiveProcessRendered);
            Eq("cross-tab adopt: crash on adopted page recovers and learns risky",
                ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\AdoptedPage.xaml", false, false));
            Check("cross-tab adopt: adopted page marked risky", s.IsRisky(@"C:\a\AdoptedPage.xaml"));
        }

        {
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var s = new PreviewSessionState(clock: () => now);
            for (int i = 1; i <= RestartPolicy.DefaultMaxAttempts; i++)
            {
                s.OnRenderSucceeded();
                now += TimeSpan.FromSeconds(2);
                Eq("BB PC2: crash 2 s after each paint, recovery " + i, ActiveDeathAction.Recover, s.OnActiveDied("p", false, false));
            }

            s.OnRenderSucceeded();
            now += TimeSpan.FromSeconds(2);
            Eq("BB PC2: a page that crashes after every paint exhausts the budget", ActiveDeathAction.GiveUp, s.OnActiveDied("p", false, false));
        }

        {
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var s = new PreviewSessionState(clock: () => now);
            s.OnActiveDied("p", false, false);
            s.OnActiveDied("p", false, false);
            s.OnRenderSucceeded();
            Eq("a render alone doesn't refund the budget", 2, s.Restarts.Attempts);
            now += RestartPolicy.StableUptime - TimeSpan.FromSeconds(1);
            s.OnRenderSucceeded();
            Eq("uptime counts from the first frame, not later ones", 2, s.Restarts.Attempts);
            now += TimeSpan.FromSeconds(1);
            Eq("a surface up for StableUptime refunds the budget without another crash", 0, s.Restarts.Attempts);
            Check("refunded: not exhausted", !s.Restarts.Exhausted && s.Restarts.Deaths == 0);
            s.OnActiveDied("p", false, false);
            Eq("a death after the refund spends from a fresh budget", 1, s.Restarts.Attempts);
        }

        {
            var s = new PreviewSessionState();
            for (int i = 0; i <= RestartPolicy.DefaultMaxAttempts; i++)
            {
                s.OnActiveDied(@"C:\a\Crashy.xaml", false, false);
            }

            Check("BB PC2: one document exhausts its budget", s.Restarts.Exhausted);
            Eq("BB PC2: another document still auto-restarts", ActiveDeathAction.Recover, s.OnActiveDied(@"C:\a\Other.xaml", false, false));
            Eq("BB PC2: ...on a fresh budget", 1, s.Restarts.Attempts);
            Eq("BB PC2: same document in another case shares its budget", ActiveDeathAction.Recover, s.OnActiveDied(@"c:\A\other.XAML", false, false));
            Eq("BB PC2: ...and keeps spending it", 2, s.Restarts.Attempts);
        }

        {
            var s = new PreviewSessionState();
            s.OnTeardown();
            Eq("death we caused: ignored", ActiveDeathAction.Ignore, s.OnActiveDied("p", false, false));
            Check("ignored death doesn't mark risky", !s.IsRisky("p"));
            s.OnNewActiveClient();
            Eq("new client: deaths count again", ActiveDeathAction.Recover, s.OnActiveDied("p", false, false));
            s.OnTeardown();
            s.OnUserReload();
            Eq("reload re-allows restarts", ActiveDeathAction.Recover, s.OnActiveDied("p", false, false));
        }

        {
            var s = new PreviewSessionState();
            Eq("death after dispose: ignored", ActiveDeathAction.Ignore, s.OnActiveDied("p", true, false));
            Eq("protocol mismatch: no restart", ActiveDeathAction.ProtocolMismatch, s.OnActiveDied("p", false, true));
            Eq("protocol mismatch: budget untouched", 0, s.Restarts.Attempts);
            Check("protocol mismatch: not marked risky", !s.IsRisky("p"));
            Eq("no document: give up", ActiveDeathAction.GiveUp, s.OnActiveDied(null, false, false));
            Eq("no document: budget untouched", 0, s.Restarts.Attempts);
            Check("disconnected detail: no transport jargon", !PreviewErrorText.DisconnectedDetail(s.Restarts.Exhausted, s.Restarts.Deaths).Contains("socket"));
        }

        // ---- risky docs persist across sessions (RiskyDocStore) ----
        {
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wxp-risky-" + Guid.NewGuid().ToString("N") + ".txt");
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            try
            {
                var s1 = new PreviewSessionState(new RiskyDocStore(file, () => now));
                Check("store: unknown doc not risky", !s1.IsRisky(@"C:\a\Page.xaml"));
                s1.OnRenderSucceeded();
                s1.OnActiveDied(@"C:\a\Page.xaml", false, false);

                // A later VS session (fresh state + store instance) still knows the doc crashed.
                var s2 = new PreviewSessionState(new RiskyDocStore(file, () => now.AddDays(1)));
                Check("store: crash remembered across sessions", s2.IsRisky(@"C:\a\Page.xaml"));
                Check("store: path match is case-insensitive", s2.IsRisky(@"c:\A\page.XAML"));
                Check("store: other doc not risky", !s2.IsRisky(@"C:\a\Other.xaml"));

                var expired = new RiskyDocStore(file, () => now + RiskyDocStore.Expiry + TimeSpan.FromMinutes(1));
                Check("store: entry expires", !expired.Contains(@"C:\a\Page.xaml"));

                // A second crash refreshes the timestamp, and adding from another instance keeps existing entries.
                var later = now.AddDays(10);
                new RiskyDocStore(file, () => later).Add(@"C:\a\Page.xaml");
                new RiskyDocStore(file, () => later).Add(@"C:\a\Second.xaml");
                var check = new RiskyDocStore(file, () => now + RiskyDocStore.Expiry + TimeSpan.FromDays(1));
                Check("store: re-crash refreshes expiry", check.Contains(@"C:\a\Page.xaml"));
                Check("store: concurrent adds merge", check.Contains(@"C:\a\Second.xaml"));

                System.IO.File.AppendAllText(file, "garbage line\n\tno-ticks\n12x\tC:\\bad.xaml\n");
                Check("store: malformed lines ignored", new RiskyDocStore(file, () => later).Contains(@"C:\a\Page.xaml"));

                // PC9: an unreadable file (held with share=Delete only) is neither cached as empty nor overwritten.
                var held = new RiskyDocStore(file, () => later);
                using (new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Delete))
                {
                    Check("store: unreadable file reads as not risky", !held.Contains(@"C:\a\Page.xaml"));
                    held.Add(@"C:\a\Third.xaml");
                    Check("store: add while unreadable still tracked in memory", held.Contains(@"C:\a\Third.xaml"));
                }
                Check("store: failed read not cached; retried later", held.Contains(@"C:\a\Page.xaml"));
                Check("store: failed read did not wipe the file", new RiskyDocStore(file, () => later).Contains(@"C:\a\Second.xaml"));
                held.Add(@"C:\a\Fourth.xaml");
                var merged = new RiskyDocStore(file, () => later);
                Check("store: later write merges on-disk and in-session entries",
                    merged.Contains(@"C:\a\Page.xaml") && merged.Contains(@"C:\a\Third.xaml") && merged.Contains(@"C:\a\Fourth.xaml"));

                check.Clear();
                Check("store: clear forgets", !check.Contains(@"C:\a\Page.xaml") && !new RiskyDocStore(file, () => later).Contains(@"C:\a\Page.xaml"));

                var unwritable = new PreviewSessionState(new RiskyDocStore(null));
                unwritable.MarkRisky("p");
                Check("store: no file still tracks in memory", unwritable.IsRisky("p"));
            }
            finally
            {
                try { System.IO.File.Delete(file); } catch { }
            }
        }

        {
            var r = new RestartPolicy(maxAttempts: 1);
            Check("policy(1): first restart", r.TryBeginRestart());
            Check("policy(1): exhausted", r.Exhausted && !r.TryBeginRestart());
            Eq("policy(1): attempts don't overrun", 1, r.Attempts);
        }

        // ---- fidelity upgrade ----
        {
            var s = new PreviewSessionState();
            Check("upgrade: can start", s.CanStartUpgrade);
            var gen = s.BeginUpgrade();
            Check("upgrade: one at a time", !s.CanStartUpgrade);
            Check("upgrade: current", s.IsUpgradeCurrent(gen) && !s.UpgradeSuperseded(gen, false));
            Check("upgrade: superseded by dispose", s.UpgradeSuperseded(gen, true));
            Check("upgrade: ends", s.EndUpgrade(gen) && !s.UpgradeInProgress);
            Check("upgrade: can start again", s.CanStartUpgrade);
        }

        {
            var s = new PreviewSessionState();
            var gen = s.BeginUpgrade();
            s.OnTeardown(); // doc switch mid build
            Check("upgrade: doc switch supersedes", s.UpgradeSuperseded(gen, false) && !s.IsUpgradeCurrent(gen));
            Check("upgrade: late finish rejected", !s.EndUpgrade(gen));
            Check("upgrade: new doc may upgrade", s.CanStartUpgrade);
        }

        {
            var s = new PreviewSessionState();
            var gen = s.BeginUpgrade();
            s.CancelUpgrade(byUser: true);
            Check("upgrade: user cancel supersedes", s.UpgradeSuperseded(gen, false));
            Check("upgrade: late finish after cancel rejected", !s.EndUpgrade(gen));
            Check("upgrade: not re-armed for this doc", !s.CanStartUpgrade);
            Check("upgrade: still cancelled after teardown", s.FullFidelityCancelled);
            s.OnNewDocument();
            Check("upgrade: new document re-arms", s.CanStartUpgrade);
        }

        {
            var s = new PreviewSessionState();
            var gen = s.BeginUpgrade();
            s.AbortUpgradeStart();
            Check("upgrade: aborted start frees the slot", s.CanStartUpgrade && s.IsUpgradeCurrent(gen));
        }

        // ---- full fidelity toggle ----
        {
            var s = new PreviewSessionState();
            Eq("fidelity: no live preview → nothing (off)", FullFidelityToggleAction.None, s.OnFullFidelityToggled(false, live: false, onMatchedHost: true, upgradable: true));
            Eq("fidelity: no live preview → nothing (on)", FullFidelityToggleAction.None, s.OnFullFidelityToggled(true, false, false, true));
            Eq("fidelity: on, bundled-version project → nothing", FullFidelityToggleAction.None, s.OnFullFidelityToggled(true, true, false, upgradable: false));
            Eq("fidelity: on, already on matched host → nothing", FullFidelityToggleAction.None, s.OnFullFidelityToggled(true, true, onMatchedHost: true, upgradable: true));
            Eq("fidelity: on, upgradable → start", FullFidelityToggleAction.StartUpgrade, s.OnFullFidelityToggled(true, true, false, true));
        }

        {
            var s = new PreviewSessionState();
            var gen = s.BeginUpgrade();
            Eq("fidelity: off mid-build → stop", FullFidelityToggleAction.StopUpgrade, s.OnFullFidelityToggled(false, true, false, true));
            Check("fidelity: off supersedes the build", s.UpgradeSuperseded(gen, false) && !s.EndUpgrade(gen));
            Check("fidelity: off frees the slot (not a user cancel)", s.CanStartUpgrade && !s.FullFidelityCancelled);
        }

        {
            var s = new PreviewSessionState();
            Eq("fidelity: off on matched host → relaunch bundled", FullFidelityToggleAction.RelaunchBundled, s.OnFullFidelityToggled(false, true, onMatchedHost: true, upgradable: true));
        }

        {
            var s = new PreviewSessionState();
            s.BeginUpgrade();
            s.CancelUpgrade(byUser: true); // banner Cancel
            Check("fidelity: banner cancel blocks re-arm", !s.CanStartUpgrade);
            Eq("fidelity: explicit on → start", FullFidelityToggleAction.StartUpgrade, s.OnFullFidelityToggled(true, true, false, true));
            Check("fidelity: explicit on clears the banner cancel", s.CanStartUpgrade && !s.FullFidelityCancelled);
        }

        // ---- error presentation ----
        Eq("classify: not designable wins", ErrorDisplay.NotDesignable, PreviewErrorText.Classify(true, true));
        Eq("classify: banner over render", ErrorDisplay.BannerOverLastRender, PreviewErrorText.Classify(false, true));
        Eq("classify: status card", ErrorDisplay.StatusCard, PreviewErrorText.Classify(false, false));
        Eq("not designable: default reason", "This file has no designable page root.", PreviewErrorText.NotDesignableReason("  "));
        Eq("not designable: surface reason", "A ResourceDictionary", PreviewErrorText.NotDesignableReason("A ResourceDictionary"));
        Eq("format: line + col", "Line 3, col 5: Bad tag",
            PreviewErrorText.FormatXamlError("Bad tag", 3, 5));
        Eq("format: strips placeholder, suffix, newlines", "Line 2, col 1: Unknown type 'Foo'.",
            PreviewErrorText.FormatXamlError(
                "The text associated with this error code could not be found.\r\n\r\nUnknown type 'Foo'.\n [Line: 2 Position: 1]", 2, 1));
        Eq("format: no line", "Oops", PreviewErrorText.FormatXamlError("  Oops  ", null, null));
        Eq("format: empty → fallback", "The XAML could not be loaded.", PreviewErrorText.FormatXamlError(null, null, null));
        Eq("format: only placeholder → fallback", "Line 1, col 1: The XAML could not be loaded.",
            PreviewErrorText.FormatXamlError("The text associated with this error code could not be found.", 1, 1));

        // ---- Error List tracker (WXP001 warnings) ----
        {
            var tracker = new PreviewErrorTracker();
            Check("error tracker: empty path ignored", !tracker.Report("  ", "Bad tag", 3, 5, out _));
            Eq("error tracker: still empty", 0, tracker.Count);

            Check("error tracker: first report adds entry",
                tracker.Report(@"C:\App\MainPage.xaml", "Unknown type 'Foo'. [Line: 4 Position: 9]", 4, 9, out var e1));
            Eq("error tracker: WXP001 text without duplicate line/col", "WXP001: Unknown type 'Foo'.", e1.Text);
            Eq("error tracker: 1-based line -> 0-based", 3, e1.ZeroBasedLine);
            Eq("error tracker: 1-based col -> 0-based", 8, e1.ZeroBasedColumn);
            Eq("error tracker: count = 1", 1, tracker.Count);

            Check("error tracker: identical report deduped (case-insensitive path)",
                !tracker.Report(@"c:\app\mainpage.xaml", "Unknown type 'Foo'.", 4, 9, out _));

            Check("error tracker: updated line replaces in place",
                tracker.Report(@"C:\App\MainPage.xaml", "Unknown type 'Foo'.", 5, null, out var e2));
            Eq("error tracker: updated 0-based line", 4, e2.ZeroBasedLine);
            Eq("error tracker: null col -> 0", 0, e2.ZeroBasedColumn);
            Eq("error tracker: still 1 entry per doc", 1, tracker.Count);

            Check("error tracker: rename moves entry",
                tracker.Rename(@"C:\App\MainPage.xaml", @"C:\App\HomePage.xaml", out var moved));
            Eq("error tracker: moved path", @"C:\App\HomePage.xaml", moved.DocumentPath);
            Check("error tracker: old path cleared after rename", !tracker.Clear(@"C:\App\MainPage.xaml"));
            Check("error tracker: clear removes active entry", tracker.Clear(@"C:\App\HomePage.xaml"));
            Eq("error tracker: count back to 0", 0, tracker.Count);
        }

        // ---- BB-060/061: page code that ends the surface ----
        Eq("app fatal: layout cycle marker", WinUIXamlPreview.Protocol.AppFatalCause.LayoutCycle,
            WinUIXamlPreview.Protocol.AppFatal.FromStderr("[12:00:01] ERROR: page layout never settled (layout cycle): a control …"));
        Eq("app fatal: layout code threw marker", WinUIXamlPreview.Protocol.AppFatalCause.LayoutCodeThrew,
            WinUIXamlPreview.Protocol.AppFatal.FromStderr("ERROR: app layout code threw during measure/arrange (at Foo.MeasureOverride)"));
        Eq("app fatal: unrelated line", WinUIXamlPreview.Protocol.AppFatalCause.None,
            WinUIXamlPreview.Protocol.AppFatal.FromStderr("FATAL: unhandled exception in the preview host: x"));
        Check("app fatal detail: names the layout cycle",
            PreviewErrorText.AppFatalDetail(WinUIXamlPreview.Protocol.AppFatalCause.LayoutCycle).Contains("layout cycle"));
        Check("app fatal detail: hang says not restarted",
            PreviewErrorText.AppFatalDetail(WinUIXamlPreview.Protocol.AppFatalCause.Unresponsive).Contains("not restarted"));
        const string cycleLine = "[12:00:01] ERROR: page layout never settled (layout cycle) [control: BBTempCycle 'Spinner']: BBTempCycle 'Spinner' keeps …";
        Eq("app fatal: layout cycle with control tag", WinUIXamlPreview.Protocol.AppFatalCause.LayoutCycle,
            WinUIXamlPreview.Protocol.AppFatal.FromStderr(cycleLine));
        Eq("app fatal: control parsed from tag", "BBTempCycle 'Spinner'",
            WinUIXamlPreview.Protocol.AppFatal.ControlFromStderr(cycleLine));
        Eq("app fatal: no tag → no control", null,
            WinUIXamlPreview.Protocol.AppFatal.ControlFromStderr("ERROR: page layout never settled (layout cycle): a control …"));
        Check("app fatal detail: names the control",
            PreviewErrorText.AppFatalDetail(WinUIXamlPreview.Protocol.AppFatalCause.LayoutCycle, "BBTempCycle").Contains("BBTempCycle keeps changing"));

        // ---- BB PR8: only the host's own nonce-tagged stderr lines can carry markers ----
        Eq("own stderr: tagged line yields the message", "WXP:IDENTITY-REQUIRED",
            WinUIXamlPreview.Protocol.AppFatal.OwnStderr("[Surface:abc123] WXP:IDENTITY-REQUIRED", "abc123"));
        Eq("own stderr: untagged app text is ignored", null,
            WinUIXamlPreview.Protocol.AppFatal.OwnStderr("[Surface] WXP:IDENTITY-REQUIRED", "abc123"));
        Eq("own stderr: a guessed nonce is ignored", null,
            WinUIXamlPreview.Protocol.AppFatal.OwnStderr("[Surface:000000] " + cycleLine, "abc123"));
        Eq("own stderr: tag must lead the line", null,
            WinUIXamlPreview.Protocol.AppFatal.OwnStderr("x [Surface:abc123] WXP:IDENTITY-REQUIRED", "abc123"));

        // ---- unbuilt-project build hint ----
        var someKeys = new[] { "PillCornerRadius", "AccentBrush" };
        var someTypes = new[] { "Contoso.Controls.StatusPill", "Contoso.Controls.StatusPill", "Contoso.Controls.Gauge" };
        Check("build hint: built project → none", BuildHint.Describe(false, someKeys, someTypes) == null);
        Check("build hint: unbuilt but nothing lost → none", BuildHint.Describe(true, new string[0], null) == null);
        Eq("build hint: types + keys",
            "Parts of this page can't be previewed yet: 2 custom controls shown as placeholders (StatusPill, Gauge); " +
            "2 app styles or resources not found. Build the project for a complete preview. It refreshes automatically when the build finishes.",
            BuildHint.Describe(true, someKeys, someTypes));
        Eq("build hint: single key only",
            "Parts of this page can't be previewed yet: 1 app style or resource not found. Build the project for a complete preview. It refreshes automatically when the build finishes.",
            BuildHint.Describe(true, new[] { "K" }, null));
        Check("build hint: caps named types",
            BuildHint.Describe(true, null, new[] { "A.T1", "A.T2", "A.T3", "A.T4", "A.T5" })!
                .Contains("5 custom controls shown as placeholders (T1, T2, T3, +2 more)"));

        // ---- built-project partial-render notice (F04) ----
        Check("built notice: nothing lost → none", BuildHint.DescribeBuilt(new string[0], null, null) == null);
        Eq("built notice: names controls and resources",
            "3 controls shown as placeholders (StatusPill, Gauge, CanvasControl); 2 resources not found (PillCornerRadius, AccentBrush), so defaults are used.",
            BuildHint.DescribeBuilt(someKeys, someTypes, new[] { "Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl" }));
        Eq("built notice: caps named keys",
            "5 resources not found (K1, K2, K3, +2 more), so defaults are used.",
            BuildHint.DescribeBuilt(new[] { "K1", "K2", "K3", "K4", "K5" }, null));
        Check("unbuilt hint counts forced placeholders too",
            BuildHint.Describe(true, null, null, new[] { "A.Heavy" })!.Contains("1 custom control shown as placeholders (Heavy)"));

        // ---- BB-024 / BB-015 notes ----
        Eq("arch note",
            "The project is built for x86, but the preview runs as ARM64, so its custom controls can't load. Build it for ARM64 or AnyCPU.",
            BuildHint.ArchNote("x86", "ARM64"));
        Check("arch note: loadable → none", BuildHint.ArchNote(null, "x64") == null);
        Eq("reasons note: dedupes, caps and truncates",
            "Error: A threw InvalidOperationException: boom; B threw X: y (+1 more).",
            BuildHint.ReasonsNote(new[] { "A threw InvalidOperationException: boom", "A threw InvalidOperationException: boom", "B threw X: y", "C threw Z" }));
        Check("reasons note: long reason truncated",
            BuildHint.ReasonsNote(new[] { new string('x', 500) })!.Length < 220);
        Check("reasons note: none → null", BuildHint.ReasonsNote(null) == null && BuildHint.ReasonsNote(new[] { " " }) == null);
        Check("library note: no App.xaml + missing keys", BuildHint.LibraryNote(true, someKeys)!.Contains("no App.xaml"));
        Check("library note: no missing keys → none", BuildHint.LibraryNote(true, new string[0]) == null);
        Check("library note: has App.xaml → none", BuildHint.LibraryNote(false, someKeys) == null);

        // ---- WinUI types newer than the bundled host ----
        Check("newer types: none → no hint", NewerTypesHint.Describe(new string[0], "2.2.0", "2.2.2", false, false) == null);
        Check("newer types: null → no hint", NewerTypesHint.Describe(null, "2.2.0", "2.2.2", false, false) == null);
        Eq("newer types: off → suggests Full fidelity",
            "FlowLayout isn't in the preview's bundled WinAppSDK 2.2.0, so it's left out. Turn on Full fidelity to preview with WinAppSDK 2.2.2-experimental9.",
            NewerTypesHint.Describe(new[] { "FlowLayout" }, "2.2.0", "2.2.2-experimental9", false, false));
        Eq("newer types: on → explanation only",
            "FlowLayout, TitleBar aren't in the preview's bundled WinAppSDK 2.2.0, so they're left out.",
            NewerTypesHint.Describe(new[] { "FlowLayout", "TitleBar", "FlowLayout" }, "2.2.0", "2.3.0", true, false));
        Eq("newer types: build failed → points at the log",
            "FlowLayout isn't in the preview's bundled WinAppSDK 2.2.0, so it's left out. A WinAppSDK 2.3.0 preview host couldn't be built; details are in preview.log.",
            NewerTypesHint.Describe(new[] { "FlowLayout" }, "2.2.0", "2.3.0", true, true));
        Eq("newer types: unknown versions",
            "A, B, C, +1 more aren't in the preview's bundled WinAppSDK, so they're left out. Turn on Full fidelity to preview with your project's WinAppSDK.",
            NewerTypesHint.Describe(new[] { "A", "B", " ", "C", "D" }, null, null, false, false));
    }

    /// <summary>Puts <paramref name="s"/> in "rendered once, spare warming, edit held". Returns the warm's gen.</summary>
    private static int HoldAfterRender(PreviewSessionState s, out int seq)
    {
        s.OnRenderSucceeded();
        int gen = -1;
        var d = s.TryHoldEdit(() =>
        {
            gen = s.TryBeginSpareWarm(false, true, false) ?? s.SpareGeneration;
            return s.SpareWarming;
        }, out seq);
        Eq("hold setup: held", HoldDecision.Held, d);
        return gen;
    }
}
