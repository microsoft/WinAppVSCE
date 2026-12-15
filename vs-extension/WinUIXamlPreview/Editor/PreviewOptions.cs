#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.Settings;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Settings;

namespace WinUIXamlPreview.Editor
{
    /// <summary>
    /// Tiny persisted settings for the in-editor preview margin — the dock location plus the last
    /// user-dragged size for each orientation — stored in the VS user settings store. Every access is
    /// defensive: any store failure falls back to the in-memory cache/defaults, so a settings hiccup can
    /// never throw into the editor. Values are cached after the first read.
    /// </summary>
    internal static class PreviewOptions
    {
        /// <summary>Raised after a preview setting shared by every preview (theme, size, sample data, select/interact) changes.</summary>
        public static event Action? PreviewSettingsChanged;

        private const string Collection = "WinUIXamlPreview";
        private const string LocationKey = "PreviewLocation";
        private const string RightWidthKey = "RightWidth";
        private const string BottomHeightKey = "BottomHeight";
        // "DesignTimeData" held the old default-on value, and Save() wrote it whenever any option changed, so it
        // can't tell a user's choice from the old default. The new key restarts everyone on the default-off setting.
        private const string DesignTimeDataKey = "SampleData";
        private const string DesignModeKey = "DesignMode";
        private const string ShowBoundsKey = "ShowBounds";
        private const string CollapsedKey = "Collapsed";
        private const string HiddenFilesKey = "HiddenFiles";
        private const string ThemeKey = "PreviewTheme";
        private const string CanvasWidthKey = "CanvasWidth";
        private const string CanvasHeightKey = "CanvasHeight";
        private const string HostModeKey = "HostResolutionMode";

        public const double MinWidth = PreviewSettingsParser.MinWidth;
        public const double MaxWidth = PreviewSettingsParser.MaxWidth;
        public const double MinHeight = PreviewSettingsParser.MinHeight;
        public const double MaxHeight = PreviewSettingsParser.MaxHeight;
        public const double DefaultWidth = PreviewSettingsParser.DefaultWidth;
        public const double DefaultHeight = PreviewSettingsParser.DefaultHeight;

        private static readonly object Gate = new object();

        // In-memory cache — also the fallback when the settings store is unavailable.
        private static PreviewLocation _location = PreviewLocation.Right;
        private static double _rightWidth = DefaultWidth;
        private static double _bottomHeight = DefaultHeight;
        private static bool _designTimeData; // default OFF — placeholder sample data for {x:Bind} pages (WS2-F6) is opt-in
        private static bool _designMode = true; // default ON — the previewer selects, it doesn't interact (plan §41)
        private static bool _showBounds; // default OFF — layout container boundary hairlines ("Show Object Boundaries")
        private static bool _collapsed; // legacy global collapse flag (kept for compatibility; Hide is now per-file)
        private static readonly List<string> _hiddenFiles = new List<string>();
        private static string _theme = "Light"; // preview theme: Light (default, historical) | Dark | Default
        private static double _canvasWidth;  // 0 = auto (page's own size / default canvas)
        private static double _canvasHeight; // 0 = auto
        private static HostResolutionMode _hostMode = HostResolutionMode.Automatic; // default Automatic — project-matched host from restored NuGet packages with bundled fallback
        private static bool _loaded;

        public static PreviewLocation Location
        {
            get { EnsureLoaded(); return _location; }
            set
            {
                EnsureLoaded();
                if (_location == value)
                {
                    return;
                }

                _location = value;
                Save();
            }
        }

        public static double RightWidth
        {
            get { EnsureLoaded(); return _rightWidth; }
            set
            {
                EnsureLoaded();
                value = Clamp(value, MinWidth, MaxWidth);
                if (Math.Abs(_rightWidth - value) < 0.5)
                {
                    return;
                }

                _rightWidth = value;
                Save();
            }
        }

        public static double BottomHeight
        {
            get { EnsureLoaded(); return _bottomHeight; }
            set
            {
                EnsureLoaded();
                value = Clamp(value, MinHeight, MaxHeight);
                if (Math.Abs(_bottomHeight - value) < 0.5)
                {
                    return;
                }

                _bottomHeight = value;
                Save();
            }
        }

        /// <summary>
        /// The "Sample data" toggle (default off; it adds a one-time project type-model build and memory). When on, <c>{x:Bind}</c> text properties render a placeholder
        /// (the binding's FallbackValue/TargetNullValue, else <c>{PathName}</c>) and bound lists show a few
        /// dummy rows (WS2-F6). When off, <c>{x:Bind}</c> attributes are simply dropped. The M1
        /// (<c>d:DesignData</c>) and M2 (DesignMode signal) sample-data paths are automatic and need no flag.
        /// </summary>
        public static bool DesignTimeData
        {
            get { EnsureLoaded(); return _designTimeData; }
            set
            {
                EnsureLoaded();
                if (_designTimeData == value)
                {
                    return;
                }

                _designTimeData = value;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>
        /// When true (default), the preview is a <b>preview surface</b>: clicking an element selects it (drawing
        /// a selection adorner and populating the property panel) instead of interacting with the live app —
        /// the WPF/Blend designer behavior (plan §41). When false, the preview is fully interactive (clicks
        /// reach the running content). A runtime toggle; the surface applies it live with no re-render.
        /// </summary>
        public static bool DesignMode
        {
            get { EnsureLoaded(); return _designMode; }
            set
            {
                EnsureLoaded();
                if (_designMode == value)
                {
                    return;
                }

                _designMode = value;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>
        /// When true, the preview surface draws subtle dashed boundary hairlines around authored layout
        /// containers (Panels, Borders, ScrollViewers, ItemsRepeaters) and Grid row/column split lines.
        /// </summary>
        public static bool ShowBounds
        {
            get { EnsureLoaded(); return _showBounds; }
            set
            {
                EnsureLoaded();
                if (_showBounds == value)
                {
                    return;
                }

                _showBounds = value;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>
        /// When true, the in-editor preview margin is collapsed to a thin strip along its docked edge,
        /// reclaiming the editor space; a single click on the strip restores it. Persisted so the choice
        /// sticks across tabs and sessions. The strip stays visible so the previewer is always one click away.
        /// </summary>
        public static bool Collapsed
        {
            get { EnsureLoaded(); return _collapsed; }
            set
            {
                EnsureLoaded();
                if (_collapsed == value)
                {
                    return;
                }

                _collapsed = value;
                Save();
            }
        }

        /// <summary>
        /// True when the user explicitly hid the preview for <paramref name="path"/>. Per-file hiding is persisted
        /// as a bounded LRU list so hiding a <c>ResourceDictionary</c> or a single page never hides other pages.
        /// </summary>
        public static bool IsFileHidden(string? path)
        {
            var key = PreviewSettingsParser.NormalizeFilePathKey(path);
            if (key.Length == 0)
            {
                return false;
            }

            EnsureLoaded();
            lock (Gate)
            {
                return _hiddenFiles.Exists(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static void SetFileHidden(string? path, bool hidden)
        {
            var key = PreviewSettingsParser.NormalizeFilePathKey(path);
            if (key.Length == 0)
            {
                return;
            }

            EnsureLoaded();
            bool changed;
            lock (Gate)
            {
                var idx = _hiddenFiles.FindIndex(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
                if (hidden)
                {
                    if (idx >= 0)
                    {
                        if (idx == _hiddenFiles.Count - 1)
                        {
                            return;
                        }
                        _hiddenFiles.RemoveAt(idx);
                    }
                    _hiddenFiles.Add(key);
                    if (_hiddenFiles.Count > PreviewSettingsParser.MaxHiddenFiles)
                    {
                        _hiddenFiles.RemoveRange(0, _hiddenFiles.Count - PreviewSettingsParser.MaxHiddenFiles);
                    }
                    changed = true;
                }
                else
                {
                    if (idx < 0)
                    {
                        return;
                    }
                    _hiddenFiles.RemoveAt(idx);
                    changed = true;
                }
            }

            if (changed)
            {
                Save();
            }
        }

        public static IReadOnlyList<string> HiddenFiles
        {
            get
            {
                EnsureLoaded();
                lock (Gate)
                {
                    return _hiddenFiles.ToArray();
                }
            }
        }

        public static void ClearHiddenFiles()
        {
            EnsureLoaded();
            bool changed;
            lock (Gate)
            {
                changed = _hiddenFiles.Count > 0;
                _hiddenFiles.Clear();
            }

            if (changed)
            {
                Save();
            }
        }

        /// <summary>
        /// The theme the mounted page is previewed under: <c>Light</c> (default, the historical hard-coded
        /// theme), <c>Dark</c>, or <c>Default</c> (follow the host/OS theme). The surface applies it live to
        /// the preview canvas; only the page sheet re-themes (the neutral artboard chrome stays constant).
        /// </summary>
        public static string Theme
        {
            get { EnsureLoaded(); return _theme; }
            set
            {
                EnsureLoaded();
                var v = PreviewSettingsParser.NormalizeTheme(value);
                if (_theme == v)
                {
                    return;
                }

                _theme = v;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>Preview-canvas width override in DIP (0 = auto — the page's own size / default canvas).</summary>
        public static double CanvasWidth
        {
            get { EnsureLoaded(); return _canvasWidth; }
            set
            {
                EnsureLoaded();
                var v = PreviewSettingsParser.NormalizeCanvas(value);
                if (_canvasWidth == v)
                {
                    return;
                }

                _canvasWidth = v;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>Preview-canvas height override in DIP (0 = auto — the page's own size / default canvas).</summary>
        public static double CanvasHeight
        {
            get { EnsureLoaded(); return _canvasHeight; }
            set
            {
                EnsureLoaded();
                var v = PreviewSettingsParser.NormalizeCanvas(value);
                if (_canvasHeight == v)
                {
                    return;
                }

                _canvasHeight = v;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>
        /// True when project-matched host resolution is enabled (<see cref="HostMode"/> is not
        /// <see cref="HostResolutionMode.BundledOnly"/>). Kept as a compatibility facade over
        /// <see cref="HostMode"/> for telemetry, banners, and <c>TestHooks</c>; the legacy
        /// <c>FullFidelityAutoBuild</c> registry key is no longer read so a previously toggled-off toolbar
        /// button cannot silently trap upgraded users in <see cref="HostResolutionMode.BundledOnly"/>.
        /// </summary>
        public static bool FullFidelityAutoBuild
        {
            get => HostMode != HostResolutionMode.BundledOnly;
            set => HostMode = value ? HostResolutionMode.Automatic : HostResolutionMode.BundledOnly;
        }

        /// <summary>
        /// How a project-matched WinUI preview host is resolved: <see cref="HostResolutionMode.Automatic"/>
        /// (default: assemble directly from the project's restored NuGet packages with bundled fallback) or
        /// <see cref="HostResolutionMode.BundledOnly"/> (escape hatch: always stay on the bundled host).
        /// Overridable via <c>WINUI_PREVIEW_HOST_MODE</c> (<c>auto</c> / <c>bundled</c>).
        /// </summary>
        public static HostResolutionMode HostMode
        {
            get
            {
                EnsureLoaded();
                var env = Environment.GetEnvironmentVariable(PreviewSettingsParser.HostModeEnvVar);
                return PreviewSettingsParser.EffectiveHostMode(_hostMode, env);
            }
            set
            {
                EnsureLoaded();
                if (_hostMode == value)
                {
                    return;
                }

                _hostMode = value;
                Save();
                PreviewSettingsChanged?.Invoke();
            }
        }

        /// <summary>The persisted HostMode setting without the <c>WINUI_PREVIEW_HOST_MODE</c> env override (for Tools → Options).</summary>
        internal static HostResolutionMode StoredHostMode
        {
            get { EnsureLoaded(); return _hostMode; }
            set => HostMode = value;
        }

        internal static double Clamp(double v, double lo, double hi) => PreviewSettingsParser.Clamp(v, lo, hi);

        private static WritableSettingsStore? Store()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var manager = new ShellSettingsManager(ServiceProvider.GlobalProvider);
                return manager.GetWritableSettingsStore(SettingsScope.UserSettings);
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;
                try
                {
                    var store = Store();
                    if (store == null || !store.CollectionExists(Collection))
                    {
                        return;
                    }

                    if (store.PropertyExists(Collection, LocationKey))
                    {
                        _location = PreviewSettingsParser.ParseLocation(store.GetString(Collection, LocationKey));
                    }

                    if (store.PropertyExists(Collection, RightWidthKey))
                    {
                        _rightWidth = PreviewSettingsParser.ParseSize(store.GetString(Collection, RightWidthKey), DefaultWidth, MinWidth, MaxWidth);
                    }

                    if (store.PropertyExists(Collection, BottomHeightKey))
                    {
                        _bottomHeight = PreviewSettingsParser.ParseSize(store.GetString(Collection, BottomHeightKey), DefaultHeight, MinHeight, MaxHeight);
                    }

                    if (store.PropertyExists(Collection, DesignTimeDataKey))
                    {
                        _designTimeData = PreviewSettingsParser.ParseFlag(store.GetString(Collection, DesignTimeDataKey));
                    }

                    if (store.PropertyExists(Collection, DesignModeKey))
                    {
                        _designMode = PreviewSettingsParser.ParseFlag(store.GetString(Collection, DesignModeKey));
                    }

                    if (store.PropertyExists(Collection, ShowBoundsKey))
                    {
                        _showBounds = PreviewSettingsParser.ParseFlag(store.GetString(Collection, ShowBoundsKey));
                    }

                    if (store.PropertyExists(Collection, CollapsedKey))
                    {
                        _collapsed = PreviewSettingsParser.ParseFlag(store.GetString(Collection, CollapsedKey));
                    }

                    if (store.PropertyExists(Collection, HiddenFilesKey))
                    {
                        _hiddenFiles.Clear();
                        _hiddenFiles.AddRange(PreviewSettingsParser.ParseHiddenFiles(store.GetString(Collection, HiddenFilesKey)));
                    }

                    if (store.PropertyExists(Collection, ThemeKey))
                    {
                        _theme = PreviewSettingsParser.NormalizeTheme(store.GetString(Collection, ThemeKey));
                    }

                    if (store.PropertyExists(Collection, CanvasWidthKey))
                    {
                        _canvasWidth = PreviewSettingsParser.ParseCanvas(store.GetString(Collection, CanvasWidthKey));
                    }

                    if (store.PropertyExists(Collection, CanvasHeightKey))
                    {
                        _canvasHeight = PreviewSettingsParser.ParseCanvas(store.GetString(Collection, CanvasHeightKey));
                    }

                    if (store.PropertyExists(Collection, HostModeKey))
                    {
                        _hostMode = PreviewSettingsParser.ParseHostMode(store.GetString(Collection, HostModeKey));
                    }
                }
                catch
                {
                    // keep in-memory defaults
                }
            }
        }

        private static void Save()
        {
            try
            {
                var store = Store();
                if (store == null)
                {
                    return;
                }

                if (!store.CollectionExists(Collection))
                {
                    store.CreateCollection(Collection);
                }

                store.SetString(Collection, LocationKey, PreviewSettingsParser.FormatLocation(_location));
                store.SetString(Collection, RightWidthKey, PreviewSettingsParser.FormatDouble(_rightWidth));
                store.SetString(Collection, BottomHeightKey, PreviewSettingsParser.FormatDouble(_bottomHeight));
                store.SetString(Collection, DesignTimeDataKey, PreviewSettingsParser.FormatFlag(_designTimeData));
                store.SetString(Collection, DesignModeKey, PreviewSettingsParser.FormatFlag(_designMode));
                store.SetString(Collection, ShowBoundsKey, PreviewSettingsParser.FormatFlag(_showBounds));
                store.SetString(Collection, CollapsedKey, PreviewSettingsParser.FormatFlag(_collapsed));
                string hiddenFilesSerialized;
                lock (Gate)
                {
                    hiddenFilesSerialized = PreviewSettingsParser.FormatHiddenFiles(_hiddenFiles);
                }
                store.SetString(Collection, HiddenFilesKey, hiddenFilesSerialized);
                store.SetString(Collection, ThemeKey, _theme);
                store.SetString(Collection, CanvasWidthKey, PreviewSettingsParser.FormatDouble(_canvasWidth));
                store.SetString(Collection, CanvasHeightKey, PreviewSettingsParser.FormatDouble(_canvasHeight));
                store.SetString(Collection, HostModeKey, PreviewSettingsParser.FormatHostMode(_hostMode));
            }
            catch
            {
                // persistence is best-effort; the in-memory cache still holds for this session
            }
        }
    }
}
