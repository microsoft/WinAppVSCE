#nullable enable

using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using WinUIXamlPreview.Editor;
using WinUIXamlPreview.Logging;
using WinUIXamlPreview.Protocol;
using WinUIXamlPreview.UI;

namespace WinUIXamlPreview
{
    /// <summary>
    /// Async in-proc package for the WinUI XAML live preview. Registers a single tool window (no
    /// menu/command plumbing) and starts an <see cref="EditorTracker"/> so the preview follows the
    /// active <c>.xaml</c> document. Hosts the reused headless surface via <c>SurfaceClient</c>.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuids.PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideToolWindow(typeof(PreviewToolWindow), Style = VsDockStyle.Tabbed, Orientation = ToolWindowOrientation.Right)]
    [ProvideToolWindow(typeof(PropertiesToolWindow), Style = VsDockStyle.Tabbed, Orientation = ToolWindowOrientation.Right, Window = "{EEFA5220-E298-11D0-8F78-00A0C9110057}", Width = 300, Height = 500)]
    [ProvideOptionPage(typeof(PreviewOptionsPage), "WinUI XAML Preview", "General", 0, 0, true)]
    public sealed class PreviewPackage : AsyncPackage
    {
        /// <summary>
        /// Telemetry honors the VS Customer Experience Improvement Program setting (and WINAPP_CLI_TELEMETRY_OPTOUT).
        /// Identity registration lives in Protocol (no telemetry dependency), so it's bridged here.
        /// </summary>
        private static void InitializeTelemetry()
        {
            Telemetry.PreviewTelemetry.Trace = Log.Write;
            Telemetry.PreviewTelemetry.HostOptedOut = IsVsTelemetryOptedOut;
            SurfaceIdentity.RegistrationAttempted += (outcome, failure, ms) =>
                Telemetry.PreviewTelemetry.Log("SurfaceRegistration", new Telemetry.Events.SurfaceRegistrationEvent
                {
                    Outcome = outcome,
                    DurationMs = ms,
                    ErrorCode = Telemetry.TelemetryClassifier.HResult(failure),
                    Experimental = SurfaceIdentity.IsExperimental,
                });
        }

        // Separate method so a missing Microsoft.VisualStudio.Telemetry assembly fails here (caught by the caller,
        // treated as opted out) rather than when InitializeTelemetry is JIT-compiled.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool IsVsTelemetryOptedOut() => !Microsoft.VisualStudio.Telemetry.TelemetryService.DefaultSession.IsOptedIn;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await Log.InitializeAsync(this);
            Log.Write("WinUI XAML Preview package initializing…");
            InitializeTelemetry();

            // P3: reclaim private Surface run-copies left by earlier sessions (crash, VS kill, or a file
            // still locked at cleanup time). Delayed and off the UI thread so it never competes with startup;
            // copies still in use by any running preview are skipped by TryRetire.
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(30), DisposalToken);
                    var temp = System.IO.Path.GetTempPath();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var removed = 0;
                    foreach (var root in new[] { System.IO.Path.Combine(temp, "wsr-v2"), System.IO.Path.Combine(temp, "WinUIXamlPreview", "run") })
                        removed += WinUISurface.Shared.HostPayload.SweepRunRoot(root, TimeSpan.FromMinutes(10), Log.Write);
                    Log.Write($"PERF runcopy.sweep ms={sw.ElapsedMilliseconds} removed={removed}");
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("Run-copy sweep failed: " + ex.Message); }
            });

            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            PreviewPackageState.ErrorList = new PreviewErrorList(this);

            var rdt = await GetServiceAsync(typeof(SVsRunningDocumentTable)) as IVsRunningDocumentTable;
            var dte = await GetServiceAsync(typeof(SDTE)) as DTE;

            if (rdt != null && dte != null)
            {
                PreviewPackageState.EditorTracker = new EditorTracker(rdt, dte, JoinableTaskFactory);
                // The properties panel follows the active tab: show that file's selection, not the last one made.
                PreviewPackageState.EditorTracker.ActiveDocumentChanged += (_, path) => UI.PreviewerSelection.SetActiveDocument(path);
                Log.Write("EditorTracker started (following the active document).");
            }
            else
            {
                Log.Write("WARNING: RDT/DTE unavailable; active-document tracking disabled.");
            }

            // Register the "View -> Other Windows -> WinUI XAML Preview" command so users have a
            // discoverable, on-demand way to (re)open the pane. The .vsct places the button; this
            // wires the click to ShowToolWindow.
            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService mcs)
            {
                var id = new CommandID(PackageGuids.CommandSet, PackageGuids.ShowPreviewCommandId);
                mcs.AddCommand(new MenuCommand(OnShowPreviewCommand, id));

                var focusId = new CommandID(PackageGuids.CommandSet, PackageGuids.FocusPreviewToolbarCommandId);
                var focusCmd = new OleMenuCommand((_, __) =>
                {
                    if (!Editor.XamlPreviewMargin.FocusActiveToolbar())
                    {
                        Log.Write("Focus-toolbar command: no visible in-editor preview to focus.");
                    }
                }, focusId);
                focusCmd.BeforeQueryStatus += (_, __) => focusCmd.Enabled = Editor.XamlPreviewMargin.HasActiveMargin;
                mcs.AddCommand(focusCmd);

                var toggleId = new CommandID(PackageGuids.CommandSet, PackageGuids.TogglePreviewCommandId);
                var toggleCmd = new OleMenuCommand((_, __) =>
                {
                    if (!Editor.XamlPreviewMargin.ToggleActivePreview())
                    {
                        Log.Write("Toggle-preview command: no active WinUI XAML preview margin.");
                    }
                }, toggleId);
                toggleCmd.BeforeQueryStatus += (_, __) => toggleCmd.Enabled = Editor.XamlPreviewMargin.HasActiveXamlMargin;
                mcs.AddCommand(toggleCmd);
                Log.Write("Show-preview command registered.");
            }
            else
            {
                Log.Write("WARNING: IMenuCommandService unavailable; menu command not registered.");
            }

            // Let the in-editor margin's "Window" button reopen the separate tool window on demand.
            PreviewPackageState.RequestShowToolWindow = () => OnShowPreviewCommand(this, EventArgs.Empty);
            PreviewPackageState.RequestCloseToolWindow = CloseToolWindow;
            PreviewPackageState.RequestOpenFile = OpenDocumentFile;

            // Let a selection in the preview surface open (once) / the toolbar reopen the properties panel.
            PreviewerSelection.RequestShowPropertiesWindow = ShowPropertiesWindow;

            // No .vsct command yet, so surface the pane automatically once the shell is up. This
            // makes the preview visible without a menu entry (a proper View menu command is a
            // follow-up). Showing it here also drives the first render of the active .xaml.
            //
            // IMPORTANT: do NOT await ShowToolWindowAsync inside InitializeAsync — the tool-window
            // infrastructure waits for the package to finish loading, so awaiting it here (while we
            // are still inside the package load) deadlocks. Schedule it to run AFTER init returns.
            // SPIKE (v0.2.0): the live preview now rides INSIDE the XAML code tab as an editor margin
            // (see Editor\XamlPreviewMargin.cs), so we no longer auto-pop the separate tool window — that
            // would run a second preview for the same file. The tool window is still registered and can be
            // reopened any time via View -> Other Windows -> WinUI XAML Preview (OnShowPreviewCommand).
            // ShowPreviewPaneDeferred();

            // P8: register the packaged-preview identity in the background as soon as a solution with a
            // packaged-only WinUI build is open, so the first preview doesn't pay the 3–18 s PowerShell cost.
            Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution += (_, __) => ScheduleIdentityPrewarm(dte);
            Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnAfterOpenSolution += (_, __) => ScheduleHostPrebuild(dte);
            Microsoft.VisualStudio.Shell.Events.SolutionEvents.OnBeforeCloseSolution += (_, __) => CancelHostPrebuild();
            if (dte?.Solution?.IsOpen == true)
            {
                ScheduleIdentityPrewarm(dte);
                ScheduleHostPrebuild(dte);
            }

            Log.Write("WinUI XAML Preview package ready.");
        }

        private void ScheduleIdentityPrewarm(DTE? dte)
        {
            if (dte == null)
            {
                return;
            }

            JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    // Let the solution finish loading (and VS settle) before touching the disk.
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(3), DisposalToken);
                    await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                    var projects = new System.Collections.Generic.List<string>();
                    foreach (Project p in dte.Solution.Projects)
                    {
                        CollectCsprojPaths(p, projects, 0);
                    }

                    await TaskScheduler.Default;
                    await IdentityPrewarm.ForProjectsAsync(projects, "solution", Log.Write);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("Identity prewarm failed: " + ex.Message); }
            }).FileAndForget("winuixamlpreview/identity-prewarm");
        }

        // Full fidelity: build the version-matched preview host for the solution's WinUI projects in the
        // background, so the first preview of such a page finds it cached. Cancelled (stops waiting and queuing;
        // a build already running finishes and caches) when the solution closes or another one opens.
        private CancellationTokenSource? _prebuildCts;

        private void ScheduleHostPrebuild(DTE? dte)
        {
            if (dte == null)
            {
                return;
            }

            CancelHostPrebuild();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(DisposalToken);
            _prebuildCts = cts;
            JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await JoinableTaskFactory.SwitchToMainThreadAsync(cts.Token);
                    var mode = PreviewOptions.HostMode;
                    if (mode == HostResolutionMode.BundledOnly)
                    {
                        return;
                    }

                    // Assembling a project-matched host is ~1.5 s and light on CPU, so warm shortly after solution open.
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
                    await JoinableTaskFactory.SwitchToMainThreadAsync(cts.Token);
                    mode = PreviewOptions.HostMode;
                    if (mode == HostResolutionMode.BundledOnly)
                    {
                        return;
                    }

                    var projects = new System.Collections.Generic.List<string>();
                    foreach (Project p in dte.Solution.Projects)
                    {
                        CollectCsprojPaths(p, projects, 0);
                    }

                    await TaskScheduler.Default;
                    await MatchedHostPrebuild.RunAsync(
                        projects,
                        () => PreviewOptions.HostMode != HostResolutionMode.BundledOnly,
                        Log.Write,
                        cts.Token,
                        hostMode: mode);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("Matched-host prebuild failed: " + ex.Message); }
            }).FileAndForget("winuixamlpreview/host-prebuild");
        }

        private void CancelHostPrebuild()
        {
            var cts = _prebuildCts;
            _prebuildCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        private static void CollectCsprojPaths(Project? project, System.Collections.Generic.List<string> into, int depth)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (project == null || depth > 8)
            {
                return;
            }

            try
            {
                var file = project.FullName;
                if (!string.IsNullOrEmpty(file) && file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    into.Add(file);
                    return;
                }

                // Solution folders nest their projects as ProjectItem.SubProject.
                if (project.ProjectItems != null)
                {
                    foreach (ProjectItem item in project.ProjectItems)
                    {
                        CollectCsprojPaths(item.SubProject, into, depth + 1);
                    }
                }
            }
            catch
            {
                // Unloaded / unavailable projects throw from FullName or ProjectItems; skip them.
            }
        }

        private void OnShowPreviewCommand(object sender, EventArgs e)
        {
            // Fire-and-forget onto the UI thread; showing the tool window is safe here (we are long
            // past package load, unlike the auto-show during InitializeAsync).
            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                try
                {
                    await ShowToolWindowAsync(typeof(PreviewToolWindow), 0, create: true, DisposalToken);
                }
                catch (Exception ex)
                {
                    Log.Write("Show-preview command failed: " + ex);
                    Telemetry.PreviewTelemetry.LogException("ShowPreviewCommand", ex);
                }
            }).FileAndForget("winuixamlpreview/show-command");
        }

        private void CloseToolWindow()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (FindToolWindow(typeof(PreviewToolWindow), 0, create: false)?.Frame is IVsWindowFrame frame)
                {
                    frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Close preview tool window failed: " + ex);
                Telemetry.PreviewTelemetry.LogException("ClosePreviewToolWindow", ex);
            }

            // Belt and braces: the margins come back even if the frame never reported its close.
            PreviewPackageState.SetPoppedOut(false);
        }

        private void ShowPreviewPaneDeferred()
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                // Let InitializeAsync return (package finishes loading) before we ask to show the
                // pane, otherwise ShowToolWindowAsync re-enters the still-loading package.
                await Task.Yield();
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                try
                {
                    await ShowToolWindowAsync(typeof(PreviewToolWindow), 0, create: true, DisposalToken);
                    Log.Write("Preview tool window auto-shown.");
                }
                catch (Exception ex)
                {
                    Log.Write("Auto-show tool window failed: " + ex);
                    Telemetry.PreviewTelemetry.LogException("AutoShowToolWindow", ex);
                }
            }).FileAndForget("winuixamlpreview/auto-show");
        }

        private void ShowPropertiesWindow()
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                try
                {
                    await ShowToolWindowAsync(typeof(PropertiesToolWindow), 0, create: true, DisposalToken);
                }
                catch (Exception ex)
                {
                    Log.Write("Show-properties failed: " + ex);
                    Telemetry.PreviewTelemetry.LogException("ShowProperties", ex);
                }
            }).FileAndForget("winuixamlpreview/show-properties");
        }

        private void OpenDocumentFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                try
                {
                    VsShellUtilities.OpenDocument(this, path);
                }
                catch (Exception ex)
                {
                    Log.Write($"Open-document failed ({path}): {ex.Message}");
                }
            }).FileAndForget("winuixamlpreview/open-document");
        }

        // ---- async tool window factory (recommended AsyncPackage pattern) ----

        public override IVsAsyncToolWindowFactory? GetAsyncToolWindowFactory(Guid toolWindowType)
        {
            return toolWindowType == typeof(PreviewToolWindow).GUID
                || toolWindowType == typeof(PropertiesToolWindow).GUID
                ? this
                : base.GetAsyncToolWindowFactory(toolWindowType);
        }

        protected override string GetToolWindowTitle(Type toolWindowType, int id)
            => toolWindowType == typeof(PropertiesToolWindow)
                ? "WinUI XAML Properties"
                : "WinUI XAML Preview";

        protected override Task<object?> InitializeToolWindowAsync(Type toolWindowType, int id, CancellationToken cancellationToken)
        {
            // The pane builds its own WPF content; nothing to prepare off the UI thread.
            return Task.FromResult<object?>(null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Dispose every live preview session first so no surface process outlives VS, then the tracker.
                PreviewPackageState.ShutdownAll();
                PreviewPackageState.ErrorList?.Dispose();
                PreviewPackageState.ErrorList = null;
                PreviewPackageState.EditorTracker?.Dispose();
                PreviewPackageState.EditorTracker = null;
                Log.Flush(1000);
            }

            base.Dispose(disposing);
        }
    }
}
