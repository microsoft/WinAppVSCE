#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace WinUIXamlPreview.Editor
{
    /// <summary>Where the in-editor preview margin docks relative to the XAML text.</summary>
    internal enum PreviewLocation
    {
        Right,
        Bottom,
        Left,
        Top,
    }

    /// <summary>
    /// How project-matched preview hosts are resolved. Exposed in Tools -&gt; Options and via the
    /// <c>WINUI_PREVIEW_HOST_MODE</c> environment variable.
    /// </summary>
    internal enum HostResolutionMode
    {
        /// <summary>Automatically assemble a project-matched host from the project's restored NuGet packages (hardlinks + mt + makepri); fall back to the bundled host when unrestored or unsupported.</summary>
        Automatic,
        /// <summary>Escape hatch: always use the bundled preview host without project matching.</summary>
        BundledOnly,
    }

    /// <summary>
    /// Pure parse/normalize/format rules for the persisted preview settings. Kept free of any VS dependency so
    /// the rules can be unit-tested; <see cref="PreviewOptions"/> owns the settings store and caching. Every
    /// parser tolerates null, garbage, and out-of-range input by falling back to a safe value.
    /// </summary>
    internal static class PreviewSettingsParser
    {
        public const double MinWidth = 240;
        public const double MaxWidth = 1400;
        public const double MinHeight = 160;
        public const double MaxHeight = 1000;
        public const double DefaultWidth = 480;
        public const double DefaultHeight = 340;
        public const double MaxCanvas = 8192;
        public const int MaxHiddenFiles = 64;

        /// <summary>Clamps to [lo, hi]; NaN maps to <paramref name="lo"/> so it can never reach layout.</summary>
        public static double Clamp(double v, double lo, double hi) =>
            double.IsNaN(v) ? lo : (v < lo ? lo : (v > hi ? hi : v));

        /// <summary>Parses a persisted pane size; unparseable or NaN yields <paramref name="dflt"/>, otherwise clamped.</summary>
        public static double ParseSize(string? s, double dflt, double lo, double hi) =>
            TryParseDouble(s, out var v) ? Clamp(v, lo, hi) : dflt;

        /// <summary>Canvas override in DIP: 0 = auto; anything not positive (or NaN) is auto; capped at <see cref="MaxCanvas"/>.</summary>
        public static double NormalizeCanvas(double v) => v > 0 ? Math.Min(v, MaxCanvas) : 0;

        public static double ParseCanvas(string? s) => TryParseDouble(s, out var v) ? NormalizeCanvas(v) : 0;

        /// <summary>True for side-by-side splits (<see cref="PreviewLocation.Right"/> or <see cref="PreviewLocation.Left"/>).</summary>
        public static bool IsSideDock(PreviewLocation l) => l == PreviewLocation.Right || l == PreviewLocation.Left;

        /// <summary>Flips the preview to the opposite side along the current split axis (Right↔Left, Bottom↔Top).</summary>
        public static PreviewLocation SwapLocation(PreviewLocation l) => l switch
        {
            PreviewLocation.Right => PreviewLocation.Left,
            PreviewLocation.Left => PreviewLocation.Right,
            PreviewLocation.Bottom => PreviewLocation.Top,
            PreviewLocation.Top => PreviewLocation.Bottom,
            _ => PreviewLocation.Left,
        };

        /// <summary>Toggles between side-by-side and stacked splits while preserving pane polarity (Right↔Bottom, Left↔Top).</summary>
        public static PreviewLocation ToggleOrientation(PreviewLocation l) => l switch
        {
            PreviewLocation.Right => PreviewLocation.Bottom,
            PreviewLocation.Bottom => PreviewLocation.Right,
            PreviewLocation.Left => PreviewLocation.Top,
            PreviewLocation.Top => PreviewLocation.Left,
            _ => PreviewLocation.Bottom,
        };

        public static PreviewLocation ParseLocation(string? s)
        {
            if (string.Equals(s, "Bottom", StringComparison.OrdinalIgnoreCase)) return PreviewLocation.Bottom;
            if (string.Equals(s, "Left", StringComparison.OrdinalIgnoreCase)) return PreviewLocation.Left;
            if (string.Equals(s, "Top", StringComparison.OrdinalIgnoreCase)) return PreviewLocation.Top;
            return PreviewLocation.Right;
        }

        public static string FormatLocation(PreviewLocation l) => l switch
        {
            PreviewLocation.Bottom => "Bottom",
            PreviewLocation.Left => "Left",
            PreviewLocation.Top => "Top",
            _ => "Right",
        };

        /// <summary>Normalizes a file path for case-insensitive per-file lookups.</summary>
        public static string NormalizeFilePathKey(string? path)
        {
            var trimmed = path?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return string.Empty;
            }
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed!;
            }
        }

        /// <summary>Parses a newline-delimited list of hidden XAML paths (deduplicated case-insensitively, capped at <see cref="MaxHiddenFiles"/>).</summary>
        public static List<string> ParseHiddenFiles(string? s)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(s))
            {
                return result;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in s!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var key = NormalizeFilePathKey(raw);
                if (key.Length == 0 || !seen.Add(key))
                {
                    continue;
                }
                result.Add(key);
            }
            if (result.Count > MaxHiddenFiles)
            {
                result.RemoveRange(0, result.Count - MaxHiddenFiles);
            }
            return result;
        }

        public static string FormatHiddenFiles(IEnumerable<string> paths)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths)
            {
                var key = NormalizeFilePathKey(p);
                if (key.Length == 0 || !seen.Add(key))
                {
                    continue;
                }
                list.Add(key);
            }
            if (list.Count > MaxHiddenFiles)
            {
                list.RemoveRange(0, list.Count - MaxHiddenFiles);
            }
            return string.Join("\n", list);
        }

        /// <summary>Light (default, historical) | Dark | Default (follow host). Case-sensitive, as persisted.</summary>
        public static string NormalizeTheme(string? s) => s == "Dark" || s == "Default" ? s : "Light";

        /// <summary>Default-off flag: only an explicit "1" is on.</summary>
        public static bool ParseFlag(string? s) => string.Equals(s, "1", StringComparison.Ordinal);

        /// <summary>Default-on flag: anything but an explicit "0" is on.</summary>
        public static bool ParseFlagDefaultOn(string? s) => !string.Equals(s, "0", StringComparison.Ordinal);

        public static string FormatFlag(bool b) => b ? "1" : "0";

        public static string FormatDouble(double v) => v.ToString(CultureInfo.InvariantCulture);

        public const string HostModeEnvVar = "WINUI_PREVIEW_HOST_MODE";

        public static bool TryParseHostMode(string? s, out HostResolutionMode mode)
        {
            var trimmed = s?.Trim();
            if (string.Equals(trimmed, "Automatic", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "Thin", StringComparison.OrdinalIgnoreCase))
            {
                mode = HostResolutionMode.Automatic;
                return true;
            }
            if (string.Equals(trimmed, "BundledOnly", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "Bundled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "Off", StringComparison.OrdinalIgnoreCase))
            {
                mode = HostResolutionMode.BundledOnly;
                return true;
            }
            mode = HostResolutionMode.Automatic;
            return false;
        }

        public static HostResolutionMode ParseHostMode(string? s) =>
            TryParseHostMode(s, out var mode) ? mode : HostResolutionMode.Automatic;

        public static string FormatHostMode(HostResolutionMode mode) => mode switch
        {
            HostResolutionMode.BundledOnly => "BundledOnly",
            _ => "Automatic",
        };

        /// <summary>Resolves the effective host mode: <c>WINUI_PREVIEW_HOST_MODE</c> env var overrides persisted setting when set to a recognized value.</summary>
        public static HostResolutionMode EffectiveHostMode(HostResolutionMode persisted, string? envOverride = null)
        {
            var raw = envOverride ?? Environment.GetEnvironmentVariable(HostModeEnvVar);
            return !string.IsNullOrWhiteSpace(raw) && TryParseHostMode(raw, out var parsed)
                ? parsed
                : persisted;
        }

        private static bool TryParseDouble(string? s, out double v) =>
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v);
    }
}
