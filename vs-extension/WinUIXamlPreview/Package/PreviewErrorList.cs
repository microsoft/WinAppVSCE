#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using WinUIXamlPreview.Logging;
using WinUIXamlPreview.UI;

namespace WinUIXamlPreview
{
    /// <summary>
    /// Syncs WinUI XAML Preview render errors to Visual Studio's Error List as clickable
    /// <see cref="TaskErrorCategory.Warning"/> items (<c>WXP001</c>). One entry per previewed document;
    /// automatically cleared on clean render, non-designable root, preview hide, or document close.
    /// </summary>
    internal sealed class PreviewErrorList : IDisposable
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ErrorListProvider _provider;
        private readonly PreviewErrorTracker _tracker = new PreviewErrorTracker();
        private readonly Dictionary<string, ErrorTask> _tasks =
            new Dictionary<string, ErrorTask>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public PreviewErrorList(IServiceProvider serviceProvider)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _serviceProvider = serviceProvider;
            _provider = new ErrorListProvider(serviceProvider)
            {
                ProviderName = "WinUI XAML Preview",
                ProviderGuid = new Guid("d89e1f4c-5b3a-4c11-9b82-7f32c5f9b410"),
            };
        }

        public void Report(string? documentPath, string? message, int? line, int? column)
        {
            if (_disposed || string.IsNullOrWhiteSpace(documentPath))
            {
                return;
            }

            if (!ThreadHelper.CheckAccess())
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Report(documentPath, message, line, column);
                }).FileAndForget("winuixamlpreview/error-list-report");
                return;
            }

            if (_disposed || !_tracker.Report(documentPath, message, line, column, out var entry))
            {
                return;
            }

            try
            {
                RemoveTask(entry.DocumentPath);

                var task = new ErrorTask
                {
                    ErrorCategory = TaskErrorCategory.Warning,
                    Category = TaskCategory.BuildCompile,
                    Document = entry.DocumentPath,
                    Line = entry.ZeroBasedLine,
                    Column = entry.ZeroBasedColumn,
                    Text = entry.Text,
                    HierarchyItem = TryResolveHierarchy(entry.DocumentPath),
                };
                task.Navigate += OnTaskNavigate;

                _tasks[entry.DocumentPath] = task;
                _provider.Tasks.Add(task);
            }
            catch (Exception ex)
            {
                Log.Write("Error List report failed: " + ex.Message);
            }
        }

        public void Clear(string? documentPath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(documentPath))
            {
                return;
            }

            if (!ThreadHelper.CheckAccess())
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Clear(documentPath);
                }).FileAndForget("winuixamlpreview/error-list-clear");
                return;
            }

            var key = PreviewErrorTracker.NormalizePath(documentPath);
            if (_disposed || !_tracker.Clear(key))
            {
                return;
            }

            try
            {
                RemoveTask(key);
            }
            catch (Exception ex)
            {
                Log.Write("Error List clear failed: " + ex.Message);
            }
        }

        public void Rename(string? oldPath, string? newPath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
            {
                return;
            }

            if (!ThreadHelper.CheckAccess())
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Rename(oldPath, newPath);
                }).FileAndForget("winuixamlpreview/error-list-rename");
                return;
            }

            var oldKey = PreviewErrorTracker.NormalizePath(oldPath);
            if (_disposed || !_tracker.Rename(oldKey, newPath, out var updated))
            {
                return;
            }

            try
            {
                RemoveTask(oldKey);
                RemoveTask(updated.DocumentPath);

                var task = new ErrorTask
                {
                    ErrorCategory = TaskErrorCategory.Warning,
                    Category = TaskCategory.BuildCompile,
                    Document = updated.DocumentPath,
                    Line = updated.ZeroBasedLine,
                    Column = updated.ZeroBasedColumn,
                    Text = updated.Text,
                    HierarchyItem = TryResolveHierarchy(updated.DocumentPath),
                };
                task.Navigate += OnTaskNavigate;

                _tasks[updated.DocumentPath] = task;
                _provider.Tasks.Add(task);
            }
            catch (Exception ex)
            {
                Log.Write("Error List rename failed: " + ex.Message);
            }
        }

        private void RemoveTask(string normalizedPath)
        {
            if (_tasks.TryGetValue(normalizedPath, out var existing))
            {
                existing.Navigate -= OnTaskNavigate;
                _provider.Tasks.Remove(existing);
                _tasks.Remove(normalizedPath);
            }
        }

        private void OnTaskNavigate(object? sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(sender is ErrorTask task) || string.IsNullOrEmpty(task.Document))
            {
                return;
            }

            try
            {
                VsShellUtilities.OpenDocument(
                    _serviceProvider,
                    task.Document,
                    Guid.Empty,
                    out _,
                    out _,
                    out _,
                    out var textView);

                if (textView != null)
                {
                    var line = Math.Max(0, task.Line);
                    var col = Math.Max(0, task.Column);
                    textView.SetCaretPos(line, col);
                    textView.CenterLines(line, 1);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Error List navigate failed ({task.Document}): {ex.Message}");
            }
        }

        private IVsHierarchy? TryResolveHierarchy(string documentPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (VsShellUtilities.IsDocumentOpen(_serviceProvider, documentPath, Guid.Empty, out var openHier, out _, out _))
                {
                    return openHier;
                }

                var projectPath = PreviewPackageState.GetOwningProjectPath(documentPath);
                if (!string.IsNullOrEmpty(projectPath)
                    && _serviceProvider.GetService(typeof(SVsSolution)) is IVsSolution solution
                    && ErrorHandler.Succeeded(solution.GetProjectOfUniqueName(projectPath, out var projectHier)))
                {
                    return projectHier;
                }
            }
            catch
            {
                // Project column is optional; never block Error List sync.
            }

            return null;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _tracker.ClearAll();
            try
            {
                foreach (var task in _tasks.Values)
                {
                    task.Navigate -= OnTaskNavigate;
                }
                _tasks.Clear();
                _provider.Tasks.Clear();
                _provider.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write("Error List dispose failed: " + ex.Message);
            }
        }
    }
}
