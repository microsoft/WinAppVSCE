#nullable enable

using WinUIXamlPreview.Editor;

namespace WinUIXamlPreview.UnitTests;

// LiveEditGate / CaretSyncGuard: the in-editor margin's typing debounce and two-way selection echo suppression.
internal static partial class Program
{
    private static void EditorSyncTests()
    {
        // ---- live edit while collapsed ----
        {
            var g = new LiveEditGate();
            Check("edit: expanded → debounce", g.OnTextChanged(collapsed: false));
            Check("edit: debounce fires → render", g.OnDebounceElapsed(collapsed: false, disposed: false));
            Check("edit: expand with nothing pending → no render", !g.OnExpanded());
            Check("edit: collapsed → no debounce", !g.OnTextChanged(collapsed: true));
            Check("edit: collapsed again → still none", !g.OnTextChanged(collapsed: true));
            Check("edit: expand → render once", g.OnExpanded());
            Check("edit: expand again → no render", !g.OnExpanded());
            Check("edit: collapsed before the debounce fired → skip", !g.OnDebounceElapsed(collapsed: true, disposed: false));
            Check("edit: disposed → skip", !g.OnDebounceElapsed(collapsed: false, disposed: true));
        }

        // ---- caret → previewer ----
        {
            var c = new CaretSyncGuard();
            Eq("caret: interact mode → nothing", null, c.OnCaretMoved("0/1", designMode: false));
            Eq("caret: outside any element → nothing", null, c.OnCaretMoved(null, true));
            Eq("caret: new element → select", "0/1", c.OnCaretMoved("0/1", true));
            Eq("caret: same element → nothing", null, c.OnCaretMoved("0/1", true));
            Eq("caret: another element → select", "0/2", c.OnCaretMoved("0/2", true));
        }

        // ---- previewer → caret ----
        {
            var c = new CaretSyncGuard();
            Check("previewer: empty path ignored", !c.AcceptsPreviewerSelection(""));
            Check("previewer: null path ignored", !c.AcceptsPreviewerSelection(null));
            Check("previewer: accepted", c.AcceptsPreviewerSelection("0/3"));
            Check("previewer: caret at start is an echo", c.IsEchoOfCaret("0/3", caret: 10, start: 10, end: 20));
            Eq("previewer: echo records the path", "0/3", c.LastPath);
            Eq("previewer: so the caret doesn't re-select it", null, c.OnCaretMoved("0/3", true));
            Check("previewer: caret at end is an echo (inclusive)", c.IsEchoOfCaret("0/3", 20, 10, 20));
            Check("previewer: caret past end is not", !c.IsEchoOfCaret("0/4", 21, 10, 20));
            Check("previewer: caret before start is not", !c.IsEchoOfCaret("0/4", 9, 10, 20));
            Eq("previewer: non-echo leaves the path alone", "0/3", c.LastPath);
            Check("previewer: caret in a child of the selection is not an echo (BB-014)",
                !c.IsEchoOfCaret("0/3", 15, 10, 20, pathAtCaret: "0/3/1"));
            Check("previewer: caret innermost in the selection is an echo", c.IsEchoOfCaret("0/3", 15, 10, 20, pathAtCaret: "0/3"));

            using (c.BeginCaretMove())
            {
                Check("moving: previewer selections ignored", !c.AcceptsPreviewerSelection("0/5"));
                Check("moving: caret not tracked", !c.TracksCaret(true));
                Eq("moving: caret event swallowed", null, c.OnCaretMoved("0/4", true));
                c.CaretMovedTo("0/4");
            }

            Check("after move: tracked again", c.TracksCaret(true) && c.AcceptsPreviewerSelection("0/5"));
            Eq("after move: caret in the moved-to element → nothing", null, c.OnCaretMoved("0/4", true));

            var scope = c.BeginCaretMove();
            scope.Dispose();
            scope.Dispose();
            Check("scope: double dispose is harmless", c.TracksCaret(true));
        }

        // ---- clamp a lagging source map ----
        Eq("clamp: in range", (5, 9), CaretSyncGuard.Clamp(5, 9, 100));
        Eq("clamp: end past length", (5, 10), CaretSyncGuard.Clamp(5, 50, 10));
        Eq("clamp: both past length", (10, 10), CaretSyncGuard.Clamp(40, 50, 10));
        Eq("clamp: inverted", (7, 7), CaretSyncGuard.Clamp(7, 3, 10));

        // ---- top reveal margin when scrolling editor to a selected element ----
        Eq("top margin: 2 lines of context", 36.0, CaretSyncGuard.TopRevealMargin(18.0, 600.0, lineNumber: 10));
        Eq("top margin: line 0 stays flush at top", 0.0, CaretSyncGuard.TopRevealMargin(18.0, 600.0, lineNumber: 0));
        Eq("top margin: line 1 capped to 1 line", 18.0, CaretSyncGuard.TopRevealMargin(18.0, 600.0, lineNumber: 1));
        Eq("top margin: short viewport capped to 25%", 25.0, CaretSyncGuard.TopRevealMargin(18.0, 100.0, lineNumber: 10));
        Eq("top margin: invalid line height -> 0", 0.0, CaretSyncGuard.TopRevealMargin(0.0, 600.0, lineNumber: 10));

        // ---- error banner line/column clamping (1-based -> 0-based) ----
        int[] lengths = { 20, 10, 5 };
        Eq("line/col: in range", (1, 4), CaretSyncGuard.ClampLineColumn(3, 2, 5, i => lengths[i]));
        Eq("line/col: line past EOF clamps to last line", (2, 5), CaretSyncGuard.ClampLineColumn(3, 99, 50, i => lengths[i]));
        Eq("line/col: zero/negative clamps to (0,0)", (0, 0), CaretSyncGuard.ClampLineColumn(3, 0, -2, i => lengths[i]));
        Eq("line/col: empty doc -> (0,0)", (0, 0), CaretSyncGuard.ClampLineColumn(0, 5, 5, _ => 0));
    }
}
