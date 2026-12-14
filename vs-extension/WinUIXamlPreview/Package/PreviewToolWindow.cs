#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WinUIXamlPreview.Editor;
using WinUIXamlPreview.Logging;
using WinUIXamlPreview.UI;

namespace WinUIXamlPreview
{
    /// <summary>
    /// The dockable tool window that hosts the live XAML preview. Registered via
    /// <c>[ProvideToolWindow]</c> on the package, so it appears under
    /// <b>View → Other Windows → WinUI XAML Preview</b> with no command/menu (.vsct) plumbing.
    /// While it is open the in-editor margins step aside (<see cref="PreviewPackageState.PoppedOut"/>).
    /// </summary>
    [Guid(PackageGuids.ToolWindowGuidString)]
    public sealed class PreviewToolWindow : ToolWindowPane, IVsWindowFrameNotify3
    {
        private PreviewControl _preview = null!;

        public PreviewToolWindow()
            : base(null)
        {
            Caption = "WinUI XAML Preview";
            Content = BuildContent();
        }

        // Shared preview toolbar + Layout dropdown so users can return to any in-editor split in one click.
        private object BuildContent()
        {
            _preview = new PreviewControl();
            var root = new DockPanel { LastChildFill = true };
            root.SetResourceReference(Panel.BackgroundProperty, Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowBackgroundBrushKey);
            var toolbar = new PreviewToolbar(_preview, tb =>
            {
                var layoutButton = tb.MakeMenuButton(
                    KnownMonikers.NewWindow,
                    "Window",
                    "Layout: Tool Window",
                    "PreviewLayoutButton",
                    MakeLayoutMenu());
                return new List<PreviewToolbar.ToolbarItem>
                {
                    new PreviewToolbar.ToolbarItem(
                        layoutButton,
                        2, () => tb.MakeOverflowSubmenu(KnownMonikers.NewWindow, "Layout", MakeLayoutMenu(), "PreviewOverflowLayout")),
                };
            }).Element;
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);
            root.Children.Add(_preview);
            return root;
        }

        private static ContextMenu MakeLayoutMenu()
        {
            var menu = PreviewToolbar.ThemeMenu(new ContextMenu());
            menu.Items.Add(XamlPreviewMargin.MakeLayoutOption(KnownMonikers.SplitScreenVertically, "Split Right", "PreviewLayoutRight",
                isChecked: false, (s, e) => XamlPreviewMargin.DockInEditor(PreviewLocation.Right)));
            menu.Items.Add(XamlPreviewMargin.MakeLayoutOption(KnownMonikers.SplitScreenVertically, "Split Left", "PreviewLayoutLeft",
                isChecked: false, (s, e) => XamlPreviewMargin.DockInEditor(PreviewLocation.Left)));
            menu.Items.Add(XamlPreviewMargin.MakeLayoutOption(KnownMonikers.SplitScreenHorizontally, "Split Bottom", "PreviewLayoutBottom",
                isChecked: false, (s, e) => XamlPreviewMargin.DockInEditor(PreviewLocation.Bottom)));
            menu.Items.Add(XamlPreviewMargin.MakeLayoutOption(KnownMonikers.SplitScreenHorizontally, "Split Top", "PreviewLayoutTop",
                isChecked: false, (s, e) => XamlPreviewMargin.DockInEditor(PreviewLocation.Top)));
            menu.Items.Add(new Separator());
            menu.Items.Add(XamlPreviewMargin.MakeLayoutOption(KnownMonikers.NewWindow, "Pop Out to Window", "PreviewWindowButton",
                isChecked: true, (s, e) => { }));
            return menu;
        }

        public override void OnToolWindowCreated()
        {
            base.OnToolWindowCreated();
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Frame is IVsWindowFrame frame)
                {
                    frame.SetProperty((int)__VSFPROPID.VSFPROPID_ViewHelper, this);
                    PreviewPackageState.SetPoppedOut(frame.IsVisible() == VSConstants.S_OK);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Preview tool window: frame notify hookup failed: " + ex.Message);
            }
        }

        protected override void OnClose()
        {
            // Park the window's surface before the margins resume, so the active tab's margin adopts it.
            _preview.Dispose();
            PreviewPackageState.SetPoppedOut(false);

            // The shell keeps this pane and reshows it on the next "Window" click; give it a live control
            // (the disposed one can never render again).
            Content = BuildContent();
            base.OnClose();
        }

        // ---- IVsWindowFrameNotify3 -------------------------------------------

        public int OnShow(int fShow)
        {
            switch ((__FRAMESHOW)fShow)
            {
                case __FRAMESHOW.FRAMESHOW_WinShown:
                case __FRAMESHOW.FRAMESHOW_WinRestored:
                    PreviewPackageState.SetPoppedOut(true);
                    break;
                // BB-020: a tab switch or an auto-hide slide-in only hides the window; it is still open, so the
                // margins stay out of the way instead of each starting (then stopping) its own surface.
                // A real close reports through OnClose below.
                case __FRAMESHOW.FRAMESHOW_WinClosed:
                    PreviewPackageState.SetPoppedOut(false);
                    break;
            }

            return VSConstants.S_OK;
        }

        public int OnMove(int x, int y, int w, int h) => VSConstants.S_OK;

        public int OnSize(int x, int y, int w, int h) => VSConstants.S_OK;

        public int OnDockableChange(int fDockable, int x, int y, int w, int h) => VSConstants.S_OK;

        public int OnClose(ref uint pgrfSaveOptions)
        {
            // The user closed the window (X / Close): the margins take the preview back.
            PreviewPackageState.SetPoppedOut(false);
            return VSConstants.S_OK;
        }
    }
}
