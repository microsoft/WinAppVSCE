#nullable enable

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using WinUIXamlPreview.Editor;

namespace WinUIXamlPreview
{
    /// <summary>
    /// Tools → Options → WinUI XAML Preview → General. Provides the escape hatch between Automatic
    /// project-matched host resolution and BundledOnly without cluttering the editor toolbar.
    /// </summary>
    [Guid(PackageGuids.OptionsPageGuidString)]
    internal sealed class PreviewOptionsPage : DialogPage
    {
        private HostResolutionMode _hostMode = HostResolutionMode.Automatic;

        [Category("Preview Host")]
        [DisplayName("Host mode")]
        [Description(
            "Automatic (default): automatically match the project's WinAppSDK version and control templates from restored NuGet packages, falling back to the bundled host when unrestored or unsupported. " +
            "BundledOnly: always stay on the bundled preview host (escape hatch). " +
            "Can also be overridden with the WINUI_PREVIEW_HOST_MODE environment variable (auto | bundled).")]
        [DefaultValue(HostResolutionMode.Automatic)]
        public HostResolutionMode HostMode
        {
            get => _hostMode;
            set => _hostMode = value;
        }

        public override void LoadSettingsFromStorage()
        {
            _hostMode = PreviewOptions.StoredHostMode;
        }

        public override void SaveSettingsToStorage()
        {
            PreviewOptions.StoredHostMode = _hostMode;
        }
    }
}
