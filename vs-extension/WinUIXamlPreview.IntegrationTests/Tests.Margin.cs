using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;

namespace WinUIXamlPreview.IntegrationTests
{
    internal static partial class Program
    {
        private static JsonObject OpenRendered(string path, int timeoutMs = 120_000)
        {
            Call("open", new { path });
            WaitFor("margin attached: " + path, x => Margin(x, path) != null, 30_000);
            return WaitFor("margin rendered: " + path, x => Rendered(Preview(x, path)), timeoutMs);
        }

        private static double Num(JsonNode? n) => n?.GetValue<double>() ?? double.NaN;

        /// <summary>The margin size the product shows: the persisted size, capped so the editor keeps
        /// <paramref name="minEditor"/> of code visible (mirrors XamlPreviewMargin.FitToEditor).</summary>
        private static double Fitted(double persisted, double host, double minEditor) =>
            host > 0 ? Math.Min(persisted, Math.Max(26, host - minEditor)) : persisted;

        private static bool ToolWindowVisible() => Call("toolWindowVisible", new { guid = ToolWindowGuid })!.GetValue<bool>();

        internal static void ShowWindow()
        {
            Call("raise", new { guid = CommandSetGuid, id = ShowPreviewCommandId });
            WaitFor("tool window visible", _ => ToolWindowVisible(), 15_000);
        }

        internal static void CloseWindow()
        {
            Call("closeToolWindow", new { guid = ToolWindowGuid });
            WaitFor("tool window closed", _ => !ToolWindowVisible(), 10_000);
        }

        /// <summary>While the preview window is open every editor margin is a strip (no surface of its own).</summary>
        internal static bool IsStrip(JsonObject? margin) =>
            margin != null && margin["contentVisible"]?.GetValue<bool>() == false && margin["collapsedBarVisible"]?.GetValue<bool>() == true
            && margin["preview"]?["clientPid"] == null;

        /// <summary>Opens <paramref name="path"/> with the preview window open: its margin is a strip and the window renders it.</summary>
        private static JsonObject OpenInWindow(string path, int timeoutMs = 120_000)
        {
            Call("open", new { path });
            WaitFor("margin is a strip: " + path, x => IsStrip(Margin(x, path)), 30_000);
            return WaitFor("window rendered: " + path, x => ToolSession(x) is JsonObject t
                                                          && SamePath((string?)t["currentPath"], path) && Rendered(t), timeoutMs);
        }

        /// <summary>No open documents, preview window closed, default options (optionally pre-collapsed).</summary>
        internal static void Fresh(bool collapsed = false)
        {
            Call("closeAll");
            if (ToolWindowVisible())
            {
                CloseWindow();
            }
            Call("resetOptions");
            if (collapsed)
            {
                Call("setOption", new { name = "Collapsed", value = true });
            }
        }

        /// <summary>WinUI-only gating, collapse/expand, persistence across tabs, Right/Bottom dock toggle.</summary>
        private static void Group_Margin()
        {
            Run("Margin: WPF XAML gets no margin", () =>
            {
                Fresh();
                Call("open", new { path = _fx.WpfWindow });
                Holds("no margin on WPF window", x => Margin(x, _fx.WpfWindow) == null, 4_000);
            });

            Run("Margin: a loose .xaml outside any project gets a margin and renders", () =>
            {
                Fresh();
                Assert(Rendered(Preview(OpenRendered(_fx.LoosePage), _fx.LoosePage)), "loose page rendered");
            });

            Run("Margin: a plain .xml file gets no margin", () =>
            {
                Fresh();
                Call("open", new { path = _fx.LooseXml });
                Holds("no margin on .xml", x => Margin(x, _fx.LooseXml) == null, 4_000);
            });

            Run("Margin: each WinUI tab gets its own margin and surface", () =>
            {
                Fresh();
                var a = Preview(OpenRendered(_fx.MainPage), _fx.MainPage)!;
                var s = OpenRendered(_fx.SecondPage);
                var b = Preview(s, _fx.SecondPage)!;
                Assert(Margin(s, _fx.MainPage) != null, "MainPage margin survived opening a second tab");
                var pa = (int?)a["clientPid"];
                var pb = (int?)b["clientPid"];
                // Warm cross-tab reuse may hand MainPage's parked process to SecondPage once MainPage unloads,
                // so check both tabs rendered and are not simultaneously holding the same live surface process.
                var paNow = (int?)Preview(s, _fx.MainPage)?["clientPid"];
                Assert(pa != null && pb != null && paNow != pb,
                    $"active tabs must not share a live surface simultaneously (mainInitial={pa}, mainNow={paNow}, second={pb})");
                Eq(_fx.MainPage, (string?)a["pinnedPath"], "MainPage pinned path");
                Eq(_fx.SecondPage, (string?)b["pinnedPath"], "SecondPage pinned path");
            });

            Run("Margin: switching tabs keeps keyboard focus in the editor", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                // VS 2022 opens unrestored .xaml files in its split XAML Designer with initial focus in
                // WPFDesignerPane ("Some assembly references are missing.") instead of WpfTextView; place
                // keyboard focus in each tab's XAML editor first, then verify tab switches keep it there.
                Assert(Call("focusEditor", new { path = _fx.MainPage })!.GetValue<bool>(),
                    "failed to focus MainPage editor before tab switch");
                OpenRendered(_fx.SecondPage);
                Assert(Call("focusEditor", new { path = _fx.SecondPage })!.GetValue<bool>(),
                    "failed to focus SecondPage editor before tab switch");
                foreach (var path in new[] { _fx.MainPage, _fx.SecondPage, _fx.MainPage })
                {
                    Call("activate", new { path });
                    WaitFor("rendered after switch: " + path, x => Rendered(Preview(x, path)), 60_000);
                    // The surface window attaches asynchronously after activation; give it time to try to take focus.
                    Thread.Sleep(1500);
                    var f = Call("focus", new { path })!.AsObject();
                    Assert(f["editorFocused"]!.GetValue<bool>() && Num(f["focusPid"]) == Num(f["vsPid"]),
                        $"editor lost focus after switching to {System.IO.Path.GetFileName(path)}: {f.ToJsonString()}");
                }
            });

            Run("Margin: hide collapses only that file to a strip and leaves other pages open", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                OpenRendered(_fx.SecondPage);
                Call("activate", new { path = _fx.MainPage });
                Call("click", new { path = _fx.MainPage, automationId = "PreviewHideButton" });
                var s = WaitFor("MainPage collapsed", x => Margin(x, _fx.MainPage)!["collapsedBarVisible"]!.GetValue<bool>()
                                                        && Num(Margin(x, _fx.MainPage)!["width"]) < 40);
                var m = Margin(s, _fx.MainPage)!;
                Eq(false, m["contentVisible"]!.GetValue<bool>(), "MainPage content visible while collapsed");
                Eq(false, s["options"]!["collapsed"]!.GetValue<bool>(), "global collapsed stays false");
                var hidden = s["options"]!["hiddenFiles"]!.AsArray();
                Assert(hidden.Any(n => string.Equals((string?)n, _fx.MainPage, StringComparison.OrdinalIgnoreCase)),
                    $"MainPage recorded in hiddenFiles: {hidden.ToJsonString()}");
                Eq(true, Margin(s, _fx.SecondPage)!["contentVisible"]!.GetValue<bool>(), "SecondPage stays expanded");
                Eq(false, Margin(s, _fx.SecondPage)!["collapsedBarVisible"]!.GetValue<bool>(), "SecondPage not collapsed");
            });

            Run("Margin: a newly opened different file stays expanded; reopening a hidden file honours per-file hide", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("click", new { path = _fx.MainPage, automationId = "PreviewHideButton" });
                WaitFor("MainPage collapsed", x => Margin(x, _fx.MainPage)!["collapsedBarVisible"]!.GetValue<bool>());

                // A different file opens expanded.
                var s = OpenRendered(_fx.SecondPage);
                Eq(true, Margin(s, _fx.SecondPage)!["contentVisible"]!.GetValue<bool>(), "SecondPage opens expanded");

                // Closing and reopening MainPage remembers it was hidden.
                Call("close", new { path = _fx.MainPage });
                WaitFor("MainPage closed", x => Margin(x, _fx.MainPage) == null);
                Call("open", new { path = _fx.MainPage });
                s = WaitFor("MainPage reopens collapsed", x => Margin(x, _fx.MainPage)?["collapsedBarVisible"]?.GetValue<bool>() == true);
                Eq(false, Margin(s, _fx.MainPage)!["contentVisible"]!.GetValue<bool>(), "MainPage content hidden on reopen");
            });

            Run("Margin: show expands back to the persisted width, clears per-file hide, and renders", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("click", new { path = _fx.MainPage, automationId = "PreviewHideButton" });
                WaitFor("collapsed margin", x => Margin(x, _fx.MainPage)?["collapsedBarVisible"]?.GetValue<bool>() == true, 30_000);
                Call("click", new { path = _fx.MainPage, automationId = "PreviewShowButton" });
                var s = WaitFor("expanded", x => Margin(x, _fx.MainPage)!["contentVisible"]!.GetValue<bool>()
                                                && Num(Margin(x, _fx.MainPage)!["width"]) > 100);
                var m = Margin(s, _fx.MainPage)!;
                var expected = Fitted(Num(s["options"]!["rightWidth"]), Num(m["hostWidth"]), 200);
                var width = Num(m["width"]);
                Assert(Math.Abs(width - expected) < 2, $"width {width} vs persisted {Num(s["options"]!["rightWidth"])} fitted to host {Num(m["hostWidth"])} = {expected}");
                var hidden = s["options"]!["hiddenFiles"]!.AsArray();
                Assert(!hidden.Any(n => string.Equals((string?)n, _fx.MainPage, StringComparison.OrdinalIgnoreCase)),
                    $"MainPage cleared from hiddenFiles: {hidden.ToJsonString()}");
                WaitFor("rendered after expand", x => Rendered(Preview(x, _fx.MainPage)), 120_000);
            });

            Run("Margin: a persisted width wider than the tab is capped; the surface never paints outside the editor", () =>
            {
                Fresh();
                // Widest preference + a narrow VS window: the margin used to keep its fixed width, overflow the
                // tab, and the reparented WinUI HWND (which ignores WPF clipping) painted over docked tool windows.
                Call("setOption", new { name = "RightWidth", value = 1400 });
                var before = Call("mainWindowSize", new { width = 1100, height = 800 })!.AsObject();
                try
                {
                    OpenRendered(_fx.MainPage);
                    var s = WaitFor("native surface fitted inside the editor", x =>
                        Margin(x, _fx.MainPage) is JsonObject m && m["preview"]?["hasNative"]?.GetValue<bool>() == true
                        && m["surfaceOverflowPx"] != null && Num(m["surfaceOverflowPx"]) <= 1, 60_000);
                    var mm = Margin(s, _fx.MainPage)!;
                    var host = Num(mm["hostWidth"]);
                    var width = Num(mm["width"]);
                    Assert(host < 1400, $"test setup: editor host {host} should be narrower than the persisted width");
                    Assert(width <= host - 200 + 1, $"margin {width} not capped to editor host {host} minus the code minimum");
                    Eq(1400.0, Num(s["options"]!["rightWidth"]), "persisted width untouched");
                }
                finally
                {
                    Call("mainWindowSize", new { width = (int)Num(before["width"]), height = (int)Num(before["height"]), state = (string?)before["state"] });
                }
            });

            Run("Margin: layout menu moves the preview to the bottom and back", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewLayoutBottom" });
                var s = WaitFor("bottom margin", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Bottom", 30_000);
                Eq("Bottom", (string?)s["options"]!["location"], "persisted location");
                s = WaitFor("bottom margin rendered at persisted height (fitted to the editor)", x =>
                    Rendered(Preview(x, _fx.MainPage)) && Margin(x, _fx.MainPage) is JsonObject m
                    && Math.Abs(Num(m["height"]) - Fitted(Num(x["options"]!["bottomHeight"]), Num(m["hostHeight"]), 120)) < 2);

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewLayoutRight" });
                WaitFor("right margin again", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Right"
                                                  && (string?)x["options"]!["location"] == "Right", 30_000);
                WaitFor("right margin rendered", x => Rendered(Preview(x, _fx.MainPage)));
            });

            Run("Margin: swap panes flips Right <-> Left and Bottom <-> Top without overflowing", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewSwapPanesButton" });
                var s = WaitFor("left margin rendered", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Left"
                                                          && (string?)x["options"]!["location"] == "Left"
                                                          && Rendered(Preview(x, _fx.MainPage)), 30_000);
                var lm = Margin(s, _fx.MainPage)!;
                Assert(lm["surfaceOverflowPx"] == null || Num(lm["surfaceOverflowPx"]) <= 1, $"left overflow: {lm["surfaceOverflowPx"]}");

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewLayoutTop" });
                s = WaitFor("top margin rendered", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Top"
                                                     && (string?)x["options"]!["location"] == "Top"
                                                     && Rendered(Preview(x, _fx.MainPage)), 30_000);
                var tm = Margin(s, _fx.MainPage)!;
                Assert(tm["surfaceOverflowPx"] == null || Num(tm["surfaceOverflowPx"]) <= 1, $"top overflow: {tm["surfaceOverflowPx"]}");

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewSwapPanesButton" });
                WaitFor("bottom margin rendered", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Bottom"
                                                    && (string?)x["options"]!["location"] == "Bottom"
                                                    && Rendered(Preview(x, _fx.MainPage)), 30_000);

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewLayoutRight" });
                WaitFor("right margin restored", x => (string?)Margin(x, _fx.MainPage)?["location"] == "Right"
                                                   && Rendered(Preview(x, _fx.MainPage)), 30_000);
            });

            Run("Margin: full preview fills the tab without overflowing and toggles back to split view", () =>
            {
                Fresh();
                var split = OpenRendered(_fx.MainPage);
                var splitWidth = Num(Margin(split, _fx.MainPage)!["width"]);

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewFullPreviewToggle" });
                var full = WaitFor("full preview rendered", x =>
                    Margin(x, _fx.MainPage) is JsonObject m
                    && m["fullPreview"]?.GetValue<bool>() == true
                    && Rendered(Preview(x, _fx.MainPage))
                    && Math.Abs(Num(m["width"]) - Num(m["hostWidth"])) <= 2
                    && Num(m["height"]) >= Num(m["hostHeight"]) - 80, 30_000);
                var fm = Margin(full, _fx.MainPage)!;
                Assert(fm["surfaceOverflowPx"] == null || Num(fm["surfaceOverflowPx"]) <= 1, $"full preview overflow: {fm["surfaceOverflowPx"]}");
                Assert(Num(fm["width"]) > splitWidth + 100, $"full preview width {fm["width"]} should exceed split width {splitWidth}");

                Call("menu", new { path = _fx.MainPage, button = "PreviewLayoutButton", item = "PreviewFullPreviewToggle" });
                WaitFor("split view restored", x =>
                    Margin(x, _fx.MainPage) is JsonObject m
                    && m["fullPreview"]?.GetValue<bool>() == false
                    && Rendered(Preview(x, _fx.MainPage))
                    && Math.Abs(Num(m["width"]) - splitWidth) < 2, 30_000);
            });
        }
    }
}
