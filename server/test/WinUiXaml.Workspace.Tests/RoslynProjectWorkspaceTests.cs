using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace WinUiXaml.Workspace.Tests;

public sealed class RoslynProjectWorkspaceTests : IDisposable
{
    private static readonly Dictionary<string, string> WinUiProperties =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Configuration"] = "Debug",
            ["Platform"] = "x64",
            ["NuGetAudit"] = "false",
        };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "winui-xaml-workspace-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task FrameworkCompilationUsesProjectReferencesWithoutProjectSources()
    {
        Directory.CreateDirectory(_root);
        var projectPath = Path.Combine(_root, "Fixture.csproj");
        await File.WriteAllTextAsync(
            projectPath,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(_root, "SourceOnly.cs"),
            "namespace Fixture; public sealed class SourceOnly { }");

        using var workspace = await RoslynProjectWorkspace.LoadProjectAsync(projectPath);
        var framework = workspace.GetFrameworkCompilation();
        var full = await workspace.GetCompilationAsync();

        Assert.NotNull(framework.GetTypeByMetadataName("System.String"));
        Assert.Null(framework.GetTypeByMetadataName("Fixture.SourceOnly"));
        Assert.NotNull(full?.GetTypeByMetadataName("Fixture.SourceOnly"));
        Assert.Empty(framework.SyntaxTrees);
    }

    [Fact]
    public async Task UnbuiltProjectReferenceControlsAreLoadedFromSourceAndRefreshAfterInvalidation()
    {
        var controlsDirectory = Path.Combine(_root, "Controls");
        var appDirectory = Path.Combine(_root, "App");
        Directory.CreateDirectory(controlsDirectory);
        Directory.CreateDirectory(appDirectory);
        var controlsProject = Path.Combine(controlsDirectory, "Controls.csproj");
        var appProject = Path.Combine(appDirectory, "App.csproj");
        var xamlPath = Path.Combine(appDirectory, "Page.xaml");
        var controlsSource = Path.Combine(controlsDirectory, "Controls.cs");

        await File.WriteAllTextAsync(
            controlsProject,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            appProject,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Controls\Controls.csproj" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            controlsSource,
            """
            namespace Microsoft.UI.Xaml { public class DependencyObject { } }
            namespace Controls
            {
                public sealed class ProjectControl : Microsoft.UI.Xaml.DependencyObject { }
            }
            """);
        await File.WriteAllTextAsync(xamlPath, "<Page />");

        FixtureRestore.Run(appProject);

        Assert.False(File.Exists(Path.Combine(
            controlsDirectory, "bin", "Debug", "net10.0", "Controls.dll")));

        using var resolver = new XamlProjectResolver();
        var first = await resolver.ResolveAsync(xamlPath, _root);
        Assert.NotNull(first);
        Assert.Contains(
            first!.ReferencedAssemblies,
            assembly => assembly.GetTypeByMetadataName("Controls.ProjectControl") is not null);
        Assert.Contains(
            XamlTypeSystem.FromResolution(first).GetReferencedElementTypes(),
            type => type.ToDisplayString() == "Controls.ProjectControl");

        await File.WriteAllTextAsync(
            controlsSource,
            """
            namespace Microsoft.UI.Xaml { public class DependencyObject { } }
            namespace Controls
            {
                public sealed class ProjectControl : Microsoft.UI.Xaml.DependencyObject { }
                public sealed class AddedControl : Microsoft.UI.Xaml.DependencyObject { }
            }
            """);
        resolver.Invalidate(controlsProject);

        var refreshed = await resolver.ResolveAsync(xamlPath, _root);
        Assert.NotNull(refreshed);
        Assert.Contains(
            XamlTypeSystem.FromResolution(refreshed!).GetReferencedElementTypes(),
            type => type.ToDisplayString() == "Controls.AddedControl");
    }

    [Fact]
    public async Task DiamondProjectReferenceIsAvailableToEveryProjectThatDeclaresIt()
    {
        // App and Middle both reference Shared, so the graph walk must keep the sibling edge App needs for source compilation rather than let the first branch to Shared hide it.
        var sharedDirectory = Path.Combine(_root, "Shared");
        var middleDirectory = Path.Combine(_root, "Middle");
        var appDirectory = Path.Combine(_root, "App");
        Directory.CreateDirectory(sharedDirectory);
        Directory.CreateDirectory(middleDirectory);
        Directory.CreateDirectory(appDirectory);

        const string Library = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """;

        await File.WriteAllTextAsync(Path.Combine(sharedDirectory, "Shared.csproj"), Library);
        await File.WriteAllTextAsync(
            Path.Combine(sharedDirectory, "Shared.cs"),
            "namespace Shared; public sealed class SharedType { }");

        await File.WriteAllTextAsync(
            Path.Combine(middleDirectory, "Middle.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Shared\Shared.csproj" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(middleDirectory, "Middle.cs"),
            "namespace Middle; public sealed class MiddleType { }");

        var appProject = Path.Combine(appDirectory, "App.csproj");
        await File.WriteAllTextAsync(
            appProject,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Middle\Middle.csproj" />
                <ProjectReference Include="..\Shared\Shared.csproj" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(appDirectory, "App.cs"),
            "namespace App; public sealed class AppType { }");

        Assert.False(File.Exists(Path.Combine(
            sharedDirectory, "bin", "Debug", "net10.0", "Shared.dll")));

        FixtureRestore.Run(appProject);

        using var workspace = await RoslynProjectWorkspace.LoadProjectAsync(appProject);
        var compilation = await workspace.GetCompilationAsync();

        Assert.NotNull(compilation);
        Assert.NotNull(compilation!.GetTypeByMetadataName("Middle.MiddleType"));
        Assert.NotNull(compilation.GetTypeByMetadataName("Shared.SharedType"));
    }

    [Fact]
    public async Task DisposedWorkspaceStillServesCompilationReads()
    {
        Directory.CreateDirectory(_root);
        var projectPath = Path.Combine(_root, "Fixture.csproj");
        await File.WriteAllTextAsync(
            projectPath,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(_root, "Source.cs"),
            "namespace Fixture; public sealed class Probe { }");

        var workspace = await RoslynProjectWorkspace.LoadProjectAsync(projectPath);
        workspace.Dispose();

        // Documents the premise behind the lease in XamlProjectResolver: if this throws, an eviction
        // that disposes mid-resolve breaks the in-flight caller.
        var compilation = await workspace.GetCompilationAsync();
        Assert.NotNull(compilation?.GetTypeByMetadataName("Fixture.Probe"));
    }

    [Fact]
    public async Task InvalidationDuringPendingLoadEvictsTheCompletedGraph()
    {
        var controlsDirectory = Path.Combine(_root, "Controls");
        var appDirectory = Path.Combine(_root, "App");
        Directory.CreateDirectory(controlsDirectory);
        Directory.CreateDirectory(appDirectory);
        var controlsProject = Path.Combine(controlsDirectory, "Controls.csproj");
        var appProject = Path.Combine(appDirectory, "App.csproj");
        var xamlPath = Path.Combine(appDirectory, "Page.xaml");

        await File.WriteAllTextAsync(
            controlsProject,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            appProject,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Controls\Controls.csproj" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(controlsDirectory, "Controls.cs"),
            """
            namespace Microsoft.UI.Xaml { public class DependencyObject { } }
            namespace Controls
            {
                public sealed class ProjectControl : Microsoft.UI.Xaml.DependencyObject { }
            }
            """);
        await File.WriteAllTextAsync(xamlPath, "<Page />");

        FixtureRestore.Run(appProject);

        using var resolver = new XamlProjectResolver();

        // Invalidate the referenced project while the App load is still in flight. At this point the
        // project graph does not exist, so ContainsProject cannot be consulted; the invalidation has to
        // be replayed when the load completes or the cache keeps a pre-invalidation graph forever.
        var pending = resolver.ResolveAsync(xamlPath, _root);
        Assert.False(pending.IsCompleted, "the load completed too quickly to exercise the pending path");
        resolver.Invalidate(controlsProject);

        // The in-flight resolve must still finish cleanly: eviction may not dispose a workspace that an
        // active resolve is reading.
        var resolved = await pending;
        Assert.NotNull(resolved);

        Assert.False(
            resolver.IsCached(appProject),
            "the pending load was cached with a pre-invalidation graph");
    }

    [Fact]
    public async Task InvalidateAllDuringPendingLoadEvictsTheCompletedGraph()
    {
        Directory.CreateDirectory(_root);
        var projectPath = Path.Combine(_root, "Fixture.csproj");
        var xamlPath = Path.Combine(_root, "Page.xaml");
        await File.WriteAllTextAsync(
            projectPath,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(xamlPath, "<Page />");

        using var resolver = new XamlProjectResolver();
        var pending = resolver.ResolveAsync(xamlPath, _root);
        Assert.False(pending.IsCompleted, "the load completed too quickly to exercise the pending path");
        resolver.InvalidateAll();

        var resolved = await pending;
        Assert.NotNull(resolved);
        Assert.False(resolver.IsCached(projectPath));
    }

    [Fact]
    public async Task LightweightFrameworkProjectMatchesWorkspaceReferences()
    {
        var projectPath = GetWinUiFixturePath("SmokeFixture.csproj");

        var lightweight = MsBuildFrameworkProject.Load(projectPath, WinUiProperties);
        using var workspace = await RoslynProjectWorkspace.LoadProjectAsync(
            projectPath,
            WinUiProperties);

        Assert.NotNull(lightweight);
        Assert.NotNull(lightweight!.Compilation.GetTypeByMetadataName(
            "Microsoft.UI.Xaml.Controls.Button"));
        Assert.Empty(lightweight.Compilation.SyntaxTrees);

        var lightweightReferences = lightweight.Compilation.References
            .OfType<PortableExecutableReference>()
            .ToDictionary(
                reference => Path.GetFullPath(reference.FilePath!),
                reference => reference.Properties,
                StringComparer.OrdinalIgnoreCase);
        var workspaceReferences = workspace.MetadataReferences
            .OfType<PortableExecutableReference>()
            .ToDictionary(
                reference => Path.GetFullPath(reference.FilePath!),
                reference => reference.Properties,
                StringComparer.OrdinalIgnoreCase);
        Assert.True(
            lightweightReferences.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(workspaceReferences.Keys),
            $"Lightweight-only: {string.Join(", ", lightweightReferences.Keys.Except(workspaceReferences.Keys))}\n" +
            $"Workspace-only: {string.Join(", ", workspaceReferences.Keys.Except(lightweightReferences.Keys))}");
        foreach (var reference in lightweightReferences)
        {
            Assert.Equal(workspaceReferences[reference.Key], reference.Value);
        }
    }

    [Fact]
    public async Task CancelledFrameworkCallerDoesNotPoisonSharedLoad()
    {
        var xamlPath = GetWinUiFixturePath("MainWindow.xaml");
        using var resolver = new XamlProjectResolver(WinUiProperties);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => resolver.ResolveFrameworkAsync(
                xamlPath,
                cancellationToken: cancellation.Token));

        var resolution = await resolver.ResolveFrameworkAsync(xamlPath);
        Assert.NotNull(resolution);
        Assert.NotNull(resolution!.Compilation.GetTypeByMetadataName(
            "Microsoft.UI.Xaml.Controls.Button"));
    }

    [Fact]
    public async Task InvalidationReplacesLightweightFrameworkCompilation()
    {
        var projectPath = GetWinUiFixturePath("SmokeFixture.csproj");
        var xamlPath = GetWinUiFixturePath("MainWindow.xaml");
        using var resolver = new XamlProjectResolver(WinUiProperties);

        var first = await resolver.ResolveFrameworkAsync(xamlPath);
        resolver.Invalidate(projectPath);
        var second = await resolver.ResolveFrameworkAsync(xamlPath);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first!.Compilation, second!.Compilation);
    }

    [Fact]
    public async Task FullProjectCompilationResolvesWinUiBaseTypesAndInheritedMembers()
    {
        var xamlPath = GetWinUiFixturePath("SmokePage.xaml");
        using var resolver = new XamlProjectResolver(WinUiProperties);
        var resolution = await resolver.ResolveAsync(xamlPath);
        Assert.NotNull(resolution);
        Assert.NotNull(resolution!.ClassSymbol);
        Assert.NotEqual(TypeKind.Error, resolution.ClassSymbol!.BaseType?.TypeKind);
        var typeSystem = XamlTypeSystem.FromResolution(resolution);
        var userControl = typeSystem.ResolveType(
            XamlTypeSystem.PresentationNamespace, "UserControl");
        Assert.NotNull(userControl);

        Assert.NotNull(typeSystem.FindAttributeMember(resolution.ClassSymbol, "Background"));
        Assert.NotNull(typeSystem.FindAttributeMember(resolution.ClassSymbol, "Margin"));
        Assert.NotNull(typeSystem.FindAttributeMember(userControl!, "VerticalContentAlignment"));
        Assert.NotNull(typeSystem.FindAttributeMember(userControl!, "Background"));
        Assert.NotNull(typeSystem.FindAttributeMember(userControl!, "Margin"));
        var bindableNames = typeSystem.GetBindableMembers(userControl)
            .Select(member => member.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("HorizontalContentAlignment", bindableNames);
        Assert.Contains("VerticalContentAlignment", bindableNames);
        Assert.Contains("Background", bindableNames);
        Assert.Contains("BorderBrush", bindableNames);
        Assert.Contains("BorderThickness", bindableNames);
        Assert.Contains("CornerRadius", bindableNames);
        Assert.Contains(
            typeSystem.GetThemeResources(),
            resource => resource.Key == "PaneToggleButtonSize");
        var observableCollection = resolution.Compilation.GetTypeByMetadataName(
            "System.Collections.ObjectModel.ObservableCollection`1");
        Assert.NotNull(observableCollection);
        var rowSampleCollection = observableCollection!.Construct(
            resolution.Compilation.GetSpecialType(SpecialType.System_String));
        Assert.Equal(
            SpecialType.System_String,
            XamlTypeSystem.GetCollectionElementType(rowSampleCollection)?.SpecialType);
    }

    [Fact]
    public async Task FullProjectCompilationRunsCurrentCommunityToolkitMvvmGenerators()
    {
        var projectPath = GetWinUiFixturePath("SmokeFixture.csproj");

        using var workspace = await RoslynProjectWorkspace.LoadProjectAsync(
            projectPath,
            WinUiProperties);

        Assert.Null(workspace.GeneratorFailure);
        var viewModel = workspace.Compilation.GetTypeByMetadataName(
            "SmokeFixture.ToolkitViewModel");
        Assert.NotNull(viewModel);
        Assert.NotNull(viewModel!.GetMembers("Title").SingleOrDefault());
        Assert.NotNull(viewModel.GetMembers("RefreshCommand").SingleOrDefault());
    }

    [Fact]
    public async Task ResolutionCarriesTheProjectsBindingDiagnosticsSetting()
    {
        // Covers the production evaluate-and-compile path, not only MsBuildCli.Evaluate.
        Directory.CreateDirectory(_root);
        var projectPath = Path.Combine(_root, "App.csproj");
        var xamlPath = Path.Combine(_root, "Page.xaml");
        await File.WriteAllTextAsync(
            projectPath,
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableBindingDiagnostics>true</EnableBindingDiagnostics>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(xamlPath, "<Page />");
        FixtureRestore.Run(projectPath);

        using var resolver = new XamlProjectResolver();
        var resolution = await resolver.ResolveAsync(xamlPath, _root);

        Assert.NotNull(resolution);
        Assert.True(resolution!.BindingDiagnosticsEnabled);
    }

    private static string GetWinUiFixturePath(string fileName)
    {
        return Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "..", "..",
                "test", "fixtures", "xaml", "fixture", fileName));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
