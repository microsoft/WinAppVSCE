#nullable enable

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using WinUIXamlPreview.Editor;

namespace WinUIXamlPreview
{
    /// <summary>
    /// Tools → Options → WinUI XAML Preview → General. Provides the A/B switch and escape hatch for
    /// preview host resolution (Thin / Legacy / BundledOnly) without cluttering the editor toolbar.
    /// </summary>
    [Guid(PackageGuids.OptionsPageGuidString)]
    internal sealed class PreviewOptionsPage : DialogPage
    {
        private HostResolutionMode _hostMode = HostResolutionMode.Thin;

        [Category("Preview Host")]
        [DisplayName("Host resolution mode")]
        [Description(
            "Thin (default): automatically assemble a project-matched WinUI preview host from restored NuGet packages (no build). " +
            "Legacy: launch the bundled host first, then build a matched host in the background via SurfaceProvisioner. " +
            "BundledOnly: always stay on the bundled preview host (escape hatch). " +
            "Can also be overridden with the WINUI_PREVIEW_HOST_MODE environment variable (thin | legacy | bundled).")]
        [DefaultValue(HostResolutionMode.Thin)]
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
