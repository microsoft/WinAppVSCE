#nullable enable

using System;

namespace WinUIXamlPreview.Editor
{
    /// <summary>
    /// Echo suppression for two-way selection sync between the editor caret and the previewer. Two loops exist:
    /// moving the caret for a previewer selection fires the caret-changed handler synchronously (broken by
    /// <see cref="BeginCaretMove"/>), and a caret-driven selection comes back from the surface as a previewer
    /// selection (broken because the caret is already inside that element). Remembering the last path also
    /// stops caret moves within one element from re-selecting it.
    /// </summary>
    internal sealed class CaretSyncGuard
    {
        private bool _movingCaret;

        public string? LastPath { get; private set; }

        /// <summary>Previewer → editor: whether to act on a previewer selection at all.</summary>
        public bool AcceptsPreviewerSelection(string? path) => !_movingCaret && !string.IsNullOrEmpty(path);

        /// <summary>
        /// Previewer → editor: true when the selection is the echo of a caret move — the caret already sits
        /// inside the selected element's span (inclusive end) AND, when known, the innermost element at the caret
        /// IS that element. A caret inside a child of the selection is not an echo (BB-014: clicking a parent,
        /// or walking up on re-click, must move the caret to the parent).
        /// </summary>
        public bool IsEchoOfCaret(string path, int caret, int start, int end, string? pathAtCaret = null)
        {
            if (caret < start || caret > end)
            {
                return false;
            }

            if (pathAtCaret != null && pathAtCaret != path)
            {
                return false;
            }

            LastPath = path;
            return true;
        }

        /// <summary>Previewer → editor: bracket the programmatic caret move. Dispose when done.</summary>
        public IDisposable BeginCaretMove()
        {
            _movingCaret = true;
            return new Scope(this);
        }

        /// <summary>Previewer → editor: the caret now sits in <paramref name="path"/>'s element.</summary>
        public void CaretMovedTo(string path) => LastPath = path;

        /// <summary>Editor → previewer: cheap early-out before any source-map work for a caret move.</summary>
        public bool TracksCaret(bool designMode) => !_movingCaret && designMode;

        /// <summary>Editor → previewer: the path to select for a caret move, or null to do nothing.</summary>
        public string? OnCaretMoved(string? pathAtCaret, bool designMode)
        {
            if (!TracksCaret(designMode) || pathAtCaret == null || pathAtCaret == LastPath)
            {
                return null;
            }

            LastPath = pathAtCaret;
            return pathAtCaret;
        }

        /// <summary>Clamp a source-map span to the current snapshot length (the map can lag an edit).</summary>
        public static (int Start, int End) Clamp(int start, int end, int length)
        {
            if (start > length) start = length;
            if (end > length) end = length;
            if (end < start) end = start;
            return (start, end);
        }

        /// <summary>
        /// Pixel offset from the top of the editor viewport when revealing a selected element: keeps up to
        /// <paramref name="contextLines"/> lines of context above it, capped at the line's 0-based index (so line 0
        /// stays flush at the top without blank overscroll) and at 25% of the viewport height.
        /// </summary>
        public static double TopRevealMargin(double lineHeight, double viewportHeight, int lineNumber, int contextLines = 2)
        {
            if (lineNumber <= 0 || contextLines <= 0 || double.IsNaN(lineHeight) || double.IsInfinity(lineHeight) || lineHeight <= 0)
            {
                return 0.0;
            }

            double margin = lineHeight * Math.Min(contextLines, lineNumber);
            if (!double.IsNaN(viewportHeight) && !double.IsInfinity(viewportHeight) && viewportHeight > 0)
            {
                margin = Math.Min(margin, viewportHeight * 0.25);
            }

            return Math.Max(0.0, margin);
        }

        /// <summary>
        /// Clamp a 1-based XAML parser line/column to valid 0-based editor coordinates.
        /// </summary>
        public static (int LineIndex, int ColumnIndex) ClampLineColumn(int lineCount, int line1Based, int col1Based, Func<int, int> lineLengthAt)
        {
            if (lineCount <= 0)
            {
                return (0, 0);
            }

            int lineIndex = Math.Max(0, Math.Min(lineCount - 1, line1Based - 1));
            int lineLen = Math.Max(0, lineLengthAt(lineIndex));
            int colIndex = Math.Max(0, Math.Min(lineLen, Math.Max(0, col1Based - 1)));
            return (lineIndex, colIndex);
        }

        private sealed class Scope : IDisposable
        {
            private CaretSyncGuard? _owner;

            public Scope(CaretSyncGuard owner) => _owner = owner;

            public void Dispose()
            {
                if (_owner != null)
                {
                    _owner._movingCaret = false;
                    _owner = null;
                }
            }
        }
    }
}
