#nullable enable

using System;
using System.Collections.Generic;
using System.IO;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// Normalized Error List entry for a previewed XAML document. Lines and columns are 0-based
    /// (matching <c>Microsoft.VisualStudio.Shell.Task.Line</c> / <c>Column</c>).
    /// </summary>
    internal readonly struct PreviewErrorEntry : IEquatable<PreviewErrorEntry>
    {
        public PreviewErrorEntry(string documentPath, string text, int zeroBasedLine, int zeroBasedColumn)
        {
            DocumentPath = documentPath;
            Text = text;
            ZeroBasedLine = zeroBasedLine;
            ZeroBasedColumn = zeroBasedColumn;
        }

        public string DocumentPath { get; }
        public string Text { get; }
        public int ZeroBasedLine { get; }
        public int ZeroBasedColumn { get; }

        public bool Equals(PreviewErrorEntry other) =>
            string.Equals(DocumentPath, other.DocumentPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Text, other.Text, StringComparison.Ordinal)
            && ZeroBasedLine == other.ZeroBasedLine
            && ZeroBasedColumn == other.ZeroBasedColumn;

        public override bool Equals(object? obj) => obj is PreviewErrorEntry other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(DocumentPath ?? "");
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Text ?? "");
                hash = (hash * 397) ^ ZeroBasedLine;
                hash = (hash * 397) ^ ZeroBasedColumn;
                return hash;
            }
        }
    }

    /// <summary>
    /// Pure, VS-shell-free per-document state tracker backing the Error List sync. Deduplicates
    /// identical reports (avoiding Error List flicker on repeat renders), converts 1-based XAML
    /// parser coordinates to 0-based VS task coordinates, and formats warnings with <see cref="ErrorCode"/>.
    /// </summary>
    internal sealed class PreviewErrorTracker
    {
        public const string ErrorCode = "WXP001";

        private readonly Dictionary<string, PreviewErrorEntry> _entries =
            new Dictionary<string, PreviewErrorEntry>(StringComparer.OrdinalIgnoreCase);

        public int Count => _entries.Count;

        public static string NormalizePath(string? documentPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath))
            {
                return "";
            }

            try { return Path.GetFullPath(documentPath!.Trim()); }
            catch { return documentPath!.Trim(); }
        }

        public static PreviewErrorEntry Format(string normalizedPath, string? message, int? line, int? column)
        {
            // Reuse PreviewErrorText to strip WinUI's placeholder text and duplicate "[Line: n Position: m]",
            // passing null for line/column so the message doesn't repeat the Error List's Line/Column columns.
            var clean = PreviewErrorText.FormatXamlError(message, line: null, column: null);
            var text = $"{ErrorCode}: {clean}";
            var zeroLine = line.HasValue ? Math.Max(0, line.Value - 1) : 0;
            var zeroCol = column.HasValue ? Math.Max(0, column.Value - 1) : 0;
            return new PreviewErrorEntry(normalizedPath, text, zeroLine, zeroCol);
        }

        /// <summary>
        /// Record or update the active preview warning for <paramref name="documentPath"/>.
        /// Returns <c>true</c> if the tracked state changed, <c>false</c> if the path is empty or unchanged.
        /// </summary>
        public bool Report(string? documentPath, string? message, int? line, int? column, out PreviewErrorEntry entry)
        {
            var key = NormalizePath(documentPath);
            if (key.Length == 0)
            {
                entry = default;
                return false;
            }

            entry = Format(key, message, line, column);
            if (_entries.TryGetValue(key, out var existing) && existing.Equals(entry))
            {
                return false;
            }

            _entries[key] = entry;
            return true;
        }

        /// <summary>Clear any warning tracked for <paramref name="documentPath"/>. Returns <c>true</c> if removed.</summary>
        public bool Clear(string? documentPath)
        {
            var key = NormalizePath(documentPath);
            return key.Length > 0 && _entries.Remove(key);
        }

        /// <summary>Move an active warning when a tracked document is renamed. Returns <c>true</c> if moved.</summary>
        public bool Rename(string? oldPath, string? newPath, out PreviewErrorEntry updated)
        {
            var oldKey = NormalizePath(oldPath);
            var newKey = NormalizePath(newPath);
            if (oldKey.Length == 0 || newKey.Length == 0
                || string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase)
                || !_entries.TryGetValue(oldKey, out var existing))
            {
                updated = default;
                return false;
            }

            _entries.Remove(oldKey);
            updated = new PreviewErrorEntry(newKey, existing.Text, existing.ZeroBasedLine, existing.ZeroBasedColumn);
            _entries[newKey] = updated;
            return true;
        }

        public bool ClearAll()
        {
            if (_entries.Count == 0)
            {
                return false;
            }

            _entries.Clear();
            return true;
        }

        public IReadOnlyList<PreviewErrorEntry> Snapshot() => new List<PreviewErrorEntry>(_entries.Values);
    }
}
