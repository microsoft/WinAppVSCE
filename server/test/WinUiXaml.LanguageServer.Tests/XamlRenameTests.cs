using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using WinUiXaml.LanguageServer;
using WinUiXaml.LanguageServer.Lsp;
using WinUiXaml.Workspace;
using Xunit;

namespace WinUiXaml.LanguageServer.Tests;

/// <summary>
/// Hermetic coverage for <see cref="XamlRename"/> (textDocument/prepareRename + textDocument/rename). A
/// <c>|</c> marks the caret in each buffer. Asserts the renameable-symbol gate, the exact edit set (every
/// occurrence of an x:Name or x:Key), new-name validation, and range precision — all without a running
/// server. Rename reuses the same occurrence engine as Find All References / Document Highlights.
/// </summary>
public class XamlRenameTests
{
    private const string Uri = "file:///C:/proj/Page.xaml";
    private static readonly XamlTypeSystem FrameworkTypeSystem = CreateFrameworkTypeSystem();

    [Theory]
    [InlineData("Local.xaml")]
    [InlineData("Nested/Outer.xaml")]
    [InlineData("Missing.xaml")]
    public void ExternalResourceOwnershipMustBeKnownBeforeRenaming(string source)
    {
        var doc = new TextDocument(Uri, $$"""
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Page.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="{{source}}"/>
              </ResourceDictionary.MergedDictionaries></ResourceDictionary></Page.Resources>
              <Border Background="{StaticResource Accent}"/>
            </Page>
            """);
        var error = Assert.Throws<RequestFailedException>(() =>
            XamlLanguageServer.EnsureUnambiguousResourceReferences(doc, "Accent", FrameworkTypeSystem));
        Assert.Contains("No changes were made", error.Message);
        XamlLanguageServer.EnsureUnambiguousResourceReferences(doc, "Unrelated", FrameworkTypeSystem);
    }

    [Fact]
    public void UnrelatedNestedSourcesDoNotBlockAnOuterResourceReference()
    {
        var doc = new TextDocument(Uri, """
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border Background="{StaticResource Accent}"/>
              <Grid><Grid.Resources><ResourceDictionary Source="Local.xaml"/></Grid.Resources></Grid>
            </Page>
            """);
        XamlLanguageServer.EnsureUnambiguousResourceReferences(doc, "Accent", FrameworkTypeSystem);
    }

    private static (TextDocument Doc, int Offset) Caret(string textWithCaret)
    {
        var offset = textWithCaret.IndexOf('|');
        Assert.True(offset >= 0, "test buffer must contain a '|' caret marker");
        return (new TextDocument(Uri, textWithCaret.Remove(offset, 1)), offset);
    }

    private static string Covered(TextDocument doc, Lsp.Range range) =>
        doc.Text.Substring(doc.OffsetAt(range.Start), doc.OffsetAt(range.End) - doc.OffsetAt(range.Start));

    private static List<TextEdit> RenameEdits(
        string textWithCaret,
        string newName,
        XamlTypeSystem? typeSystem = null)
    {
        var (doc, offset) = Caret(textWithCaret);
        var edit = XamlRename.Rename(doc, offset, newName, typeSystem ?? FrameworkTypeSystem);
        Assert.NotNull(edit);
        Assert.True(edit!.Changes.ContainsKey(Uri), "edit must target the open document");
        return edit.Changes[Uri];
    }

    [Theory]
    [InlineData("class")]
    [InlineData("namespace")]
    [InlineData("true")]
    [InlineData("@class")]
    public void RenameRejectsReservedIdentifiers(string name)
    {
        var (doc, offset) = Caret("<Grid x:Name=\"A|\"/>");
        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, name, FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("\u540d\u524d")]
    [InlineData("caf\u00e9")]
    [InlineData("a\u0301")]
    [InlineData("value")]
    public void RenameAcceptsCSharpIdentifiers(string name)
    {
        Assert.All(RenameEdits("<Grid x:Name=\"A|\"/>", name),
            edit => Assert.Equal(name, edit.NewText));
    }

    [Theory]
    [InlineData("<Grid><Button x:Name=\"A|\"/><Button x:Name=\"B\"/></Grid>")]
    [InlineData("<Grid><Button x:Name=\"A\"/><Button x:Name=\"B\"/><TextBox Text=\"{Binding ElementName=A|}\"/></Grid>")]
    [InlineData("<ResourceDictionary><Button x:Key=\"A|\"/><Button x:Key=\"B\"/></ResourceDictionary>")]
    [InlineData("<ResourceDictionary><Button x:Key=\"A\"/><Button x:Key=\"B\"/><Button Tag=\"{StaticResource A|}\"/></ResourceDictionary>")]
    public void RenameRejectsCollisionInDeclarationScope(string text)
    {
        var (doc, offset) = Caret(text);
        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, "B", FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("<Grid><Button x:Name=\"A|\"/><DataTemplate><Button x:Name=\"B\"/></DataTemplate></Grid>")]
    [InlineData("<ResourceDictionary><Button x:Key=\"A|\"/><DataTemplate x:Key=\"Template\"><Button><Button.Resources><Button x:Key=\"B\"/></Button.Resources></Button></DataTemplate></ResourceDictionary>")]
    public void RenameAllowsSameSpellingInAnotherScope(string text)
    {
        Assert.NotEmpty(RenameEdits(text, "B"));
    }

    [Fact]
    public void RenameToExistingSpellingIsANoOp()
    {
        Assert.Single(RenameEdits("<Grid x:Name=\"A|\"/>", "A"));
    }

    private static XamlTypeSystem CreateFrameworkTypeSystem()
    {
        const string source = """
            namespace Microsoft.UI.Xaml
            {
                public class FrameworkElement { public string Name { get; set; } = ""; public ResourceDictionary Resources { get; set; } = new(); }
                public class UIElement : FrameworkElement { }
                public class Setter { }
                public class Style { }
                public class FrameworkTemplate { }
                public class DataTemplate : FrameworkTemplate { }
                public class ResourceDictionary { }
            }
            namespace Microsoft.UI.Xaml.Markup
            {
                public abstract class MarkupExtension { }
            }
            namespace Microsoft.UI.Xaml.Data
            {
                public class Binding : Microsoft.UI.Xaml.Markup.MarkupExtension { }
            }
            namespace Microsoft.UI.Xaml.Controls
            {
                public class RelativePanel : Microsoft.UI.Xaml.UIElement
                {
                    public static object GetRightOf(Microsoft.UI.Xaml.UIElement element) => new object();
                    public static void SetRightOf(Microsoft.UI.Xaml.UIElement element, object value) { }
                    public static object GetAlignTopWith(Microsoft.UI.Xaml.UIElement element) => new object();
                    public static void SetAlignTopWith(Microsoft.UI.Xaml.UIElement element, object value) { }
                    public static object GetBelow(Microsoft.UI.Xaml.UIElement element) => new object();
                    public static void SetBelow(Microsoft.UI.Xaml.UIElement element, object value) { }
                }
                public class TextBox : Microsoft.UI.Xaml.UIElement { }
                public class Button : Microsoft.UI.Xaml.UIElement { }
                public class Page : Microsoft.UI.Xaml.UIElement { }
                public class StackPanel : Microsoft.UI.Xaml.UIElement { }
                public class ControlTemplate : Microsoft.UI.Xaml.FrameworkTemplate { }
            }
            namespace Microsoft.UI.Xaml.Media.Animation
            {
                public class Storyboard
                {
                    public static string GetTargetName(Microsoft.UI.Xaml.UIElement element) => "";
                    public static void SetTargetName(Microsoft.UI.Xaml.UIElement element, string value) { }
                    public static string GetTargetProperty(Microsoft.UI.Xaml.UIElement element) => "";
                    public static void SetTargetProperty(Microsoft.UI.Xaml.UIElement element, string value) { }
                }
            }
            namespace Contoso
            {
                public class Plain { public string Name { get; set; } = ""; }
                public class AppResources : Microsoft.UI.Xaml.ResourceDictionary { }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TestApp",
            new[] { CSharpSyntaxTree.ParseText(source) },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return XamlTypeSystem.FromCompilation(compilation, ImmutableArray<IAssemblySymbol>.Empty);
    }

    [Fact]
    public void CodeBehindReferenceToGeneratedNameFieldIsDetected()
    {
        var compilation = CSharpCompilation.Create(
            "RenameSafety",
            [
                CSharpSyntaxTree.ParseText(
                    "public partial class Page { public object Target = new(); }",
                    path: @"C:\proj\obj\Page.g.cs"),
                CSharpSyntaxTree.ParseText(
                    "public partial class Page { void Use() { _ = Target; } }",
                    path: @"C:\proj\Page.xaml.cs"),
            ],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var page = compilation.GetTypeByMetadataName("Page");

        Assert.NotNull(page);
        Assert.True(XamlLanguageServer.HasUserCodeReferencesToNamedElement(
            compilation,
            page!,
            "Target",
            path => !path.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void SameSpellingWithoutSymbolReferenceDoesNotBlockRename()
    {
        var compilation = CSharpCompilation.Create(
            "RenameSafety",
            [
                CSharpSyntaxTree.ParseText(
                    "public partial class Page { public object Target = new(); }",
                    path: @"C:\proj\obj\Page.g.cs"),
                CSharpSyntaxTree.ParseText(
                    "public partial class Page { void Use() { var Target = 1; _ = Target; } }",
                    path: @"C:\proj\Page.xaml.cs"),
            ],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var page = compilation.GetTypeByMetadataName("Page");

        Assert.NotNull(page);
        Assert.False(XamlLanguageServer.HasUserCodeReferencesToNamedElement(
            compilation,
            page!,
            "Target",
            path => !path.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase)));
    }

    // ---- prepareRename gating ------------------------------------------------

    [Fact]
    public void PrepareRename_OnNameDeclaration_ReturnsTokenRangeAndPlaceholder()
    {
        var (doc, offset) = Caret("<Grid x:Name=\"Ro|ot\" />");
        var result = XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem);
        Assert.NotNull(result);
        Assert.Equal("Root", result!.Placeholder);
        Assert.Equal("Root", Covered(doc, result.Range));
    }

    [Fact]
    public void PrepareRename_OnElementNameUsage_ReturnsUsageTokenRange()
    {
        var buffer =
            "<Grid x:Name=\"Root\">\n" +
            "  <TextBox Text=\"{Binding ElementName=Ro|ot}\" />\n" +
            "</Grid>";
        var (doc, offset) = Caret(buffer);
        var result = XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem);
        Assert.NotNull(result);
        Assert.Equal("Root", result!.Placeholder);
        Assert.Equal("Root", Covered(doc, result.Range));
        // The editable range is the usage on line 1, not the declaration on line 0.
        Assert.Equal(1, result.Range.Start.Line);
    }

    [Fact]
    public void PrepareRename_OnResourceKeyDeclaration_ReturnsPlaceholder()
    {
        var buffer =
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources></Page>";
        var (doc, offset) = Caret(buffer);
        var result = XamlRename.PrepareRename(doc, offset);
        Assert.NotNull(result);
        Assert.Equal("Accent", result!.Placeholder);
        Assert.Equal("Accent", Covered(doc, result.Range));
    }

    [Fact]
    public void PrepareRename_OnElementName_ReturnsNull()
    {
        var (doc, offset) = Caret("<Gr|id x:Name=\"Root\" />");
        Assert.Null(XamlRename.PrepareRename(doc, offset));
    }

    [Fact]
    public void PrepareRename_OnPlainAttributeValue_ReturnsNull()
    {
        var (doc, offset) = Caret("<Grid Width=\"1|00\" />");
        Assert.Null(XamlRename.PrepareRename(doc, offset));
    }

    [Fact]
    public void PrepareRename_InsideUnterminatedExtension_ReturnsNull()
    {
        var (doc, offset) = Caret("<Grid Background=\"{StaticResource Acc|ent\" />");
        Assert.Null(XamlRename.PrepareRename(doc, offset));
    }

    // ---- rename edit sets ----------------------------------------------------

    [Fact]
    public void Rename_Name_RewritesDeclarationAndAllUsages()
    {
        var buffer =
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" x:Name=\"Ro|ot\">\n" +
            "  <TextBox Text=\"{Binding ElementName=Root}\" />\n" +
            "  <Storyboard><DoubleAnimation Storyboard.TargetName=\"Root\" /></Storyboard>\n" +
            "</Grid>";
        var edits = RenameEdits(buffer, "Panel", CreateFrameworkTypeSystem());
        Assert.Equal(3, edits.Count);
        Assert.All(edits, e => Assert.Equal("Panel", e.NewText));
    }

    [Fact]
    public void Rename_Name_RewritesXBindPathRoot()
    {
        const string buffer = """
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Contact|sCVS" />
              <controls:TextBox Text="{x:Bind ContactsCVS.View, Mode=OneWay}" />
            </Page>
            """;

        var (doc, offset) = Caret(buffer);
        var edits = RenameEdits(buffer, "Contacts", CreateFrameworkTypeSystem());

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Contacts", edit.NewText));

        // The x:Bind edit must cover only the leading path segment, leaving ".View" intact.
        Assert.All(edits, edit => Assert.Equal("ContactsCVS", Covered(doc, edit.Range)));
    }

    [Fact]
    public void Rename_Name_IgnoresXBindNonRootSegmentsAndFunctionRoots()
    {
        const string buffer = """
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Ro|ot" />
              <controls:TextBox Text="{x:Bind Other.Root, Mode=OneWay}" />
              <controls:TextBox Tag="{x:Bind Root(), Mode=OneWay}" />
            </Page>
            """;

        var edits = RenameEdits(buffer, "Panel", CreateFrameworkTypeSystem());

        Assert.Single(edits);
    }

    [Theory]
    [InlineData("Format(Input.Text)", 3)]
    [InlineData("Format(Input.Text, Input.Text)", 4)]
    [InlineData("Format(Nested(Input.Text), 'Input.Text', Other.Input)", 3)]
    [InlineData("Input.Format(Input.Text)", 4)]
    public void RenameIncludesBindingFunctionArguments(string expression, int expected)
    {
        var buffer = $$"""
            <Page xmlns="using:Microsoft.UI.Xaml" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TextBox x:Name="In|put" />
              <TextBlock Text="{x:Bind Input.Text}" />
              <TextBlock Text="{x:Bind Path={{expression}}, Mode=OneWay}" />
            </Page>
            """;
        var (doc, offset) = Caret(buffer);
        var edits = RenameEdits(buffer, "Entry");
        Assert.Equal(expected, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Input", Covered(doc, edit.Range)));
        int argumentOffset = doc.Text.LastIndexOf("Input.Text", StringComparison.Ordinal) + 2;
        if (!expression.Contains('\''))
        {
            Assert.NotNull(XamlRename.PrepareRename(doc, argumentOffset, FrameworkTypeSystem));
        }
    }

    [Theory]
    [InlineData("Format(Input.Text")]
    [InlineData("Input.Items[Input.Selected]")]
    public void UnsupportedBindingRefusesRenameWithoutPartialEdits(string expression)
    {
        var (doc, offset) = Caret($$"""
            <Page xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TextBox x:Name="In|put" />
              <TextBlock Text="{x:Bind {{expression}}}" />
            </Page>
            """);
        Assert.Throws<RequestFailedException>(() => XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "Entry", FrameworkTypeSystem));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeVariantRenameIsRefusedAtDeclarationAndUsage(bool declaration)
    {
        var (doc, offset) = Caret($$"""
            <Page xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Page.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Default"><SolidColorBrush x:Key="{{(declaration ? "Ac|cent" : "Accent")}}" /></ResourceDictionary>
                <ResourceDictionary x:Key="Light"><SolidColorBrush x:Key="Accent" /></ResourceDictionary>
                <ResourceDictionary x:Key="HighContrast"><SolidColorBrush x:Key="Accent" /></ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries></ResourceDictionary></Page.Resources>
              <Border Background="{ThemeResource {{(declaration ? "Accent" : "Ac|cent")}}}" />
            </Page>
            """);
        Assert.Throws<RequestFailedException>(() => XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "Brand", FrameworkTypeSystem));
    }

    [Fact]
    public void LocalResourceShadowingThemeKeyRemainsRenameable()
    {
        var (doc, offset) = Caret("""
            <Page xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Page.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Default"><SolidColorBrush x:Key="Accent" /></ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries></ResourceDictionary></Page.Resources>
              <Grid><Grid.Resources><SolidColorBrush x:Key="Ac|cent"/></Grid.Resources>
                <Border Background="{ThemeResource Accent}"/>
              </Grid>
            </Page>
            """);
        var edit = XamlRename.Rename(doc, offset, "Local", FrameworkTypeSystem);
        Assert.Equal(2, Assert.Single(edit!.Changes).Value.Count);
    }

    [Fact]
    public void Rename_NameDoesNotCrossTemplateNameScope()
    {        const string buffer = """
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Sha|red" />
              <controls:TextBox Text="{Binding ElementName=Shared}" />
              <DataTemplate>
                <controls:Grid x:Name="Shared" />
                <controls:TextBox Text="{Binding ElementName=Shared}" />
              </DataTemplate>
            </Page>
            """;

        var edits = RenameEdits(buffer, "Outer", CreateFrameworkTypeSystem());

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Outer", edit.NewText));
    }

    // Regression #351: a template ElementName with no local match binds to the outer element, so rename follows it.
    [Theory]
    [InlineData("<controls:Grid x:Name=\"Out|er\" />", "<controls:TextBox Text=\"{Binding ElementName=Outer}\" />")]
    [InlineData("<controls:Grid x:Name=\"Outer\" />", "<controls:TextBox Text=\"{Binding ElementName=Out|er}\" />")]
    public void Rename_NameFollowsTemplateElementNameToOuterScope(string declaration, string usage)
    {
        var buffer = $$"""
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              {{declaration}}
              <DataTemplate>
                {{usage}}
              </DataTemplate>
            </Page>
            """;

        var edits = RenameEdits(buffer, "Renamed", CreateFrameworkTypeSystem());

        Assert.Equal(2, edits.Count);
    }

    [Fact]
    public void Rename_NameInsideTemplateDoesNotCrossToOuterNameScope()
    {
        const string buffer = """
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Shared" />
              <controls:TextBox Text="{Binding ElementName=Shared}" />
              <DataTemplate>
                <controls:Grid x:Name="Sha|red" />
                <controls:TextBox Text="{Binding ElementName=Shared}" />
              </DataTemplate>
            </Page>
            """;

        var edits = RenameEdits(buffer, "Inner", CreateFrameworkTypeSystem());

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Inner", edit.NewText));
    }

    [Theory]
    [InlineData("Out|er", "Inner", "Inner", "Outer")]
    [InlineData("Outer", "In|ner", "Outer", "Outer")]
    [InlineData("Out|er", "Inner", "Missing", "Missing")]
    public void Rename_RefusesWhenTemplateElementNameWouldResolveDifferently(string outer, string inner, string newName, string reference)
    {
        var (doc, offset) = Caret($$"""
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="{{outer}}" />
              <DataTemplate>
                <controls:Grid x:Name="{{inner}}" />
                <controls:TextBox Text="{Binding ElementName={{reference}}}" />
              </DataTemplate>
            </Page>
            """);

        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, newName, CreateFrameworkTypeSystem()));
    }

    [Fact]
    public void Rename_RefusesCaptureWhenOldNameIsReusedInNestedTemplate()
    {
        var (doc, offset) = Caret("""
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Target" />
              <DataTemplate>
                <controls:Grid x:Name="O|ld" />
                <DataTemplate>
                  <controls:Grid x:Name="Old" />
                  <controls:TextBox Text="{Binding ElementName=Target}" />
                </DataTemplate>
              </DataTemplate>
            </Page>
            """);

        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, "Target", CreateFrameworkTypeSystem()));
    }

    [Fact]
    public void Rename_SameNameWithElementNameReferenceIsAllowed()
    {
        var (doc, offset) = Caret("""
            <Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Grid x:Name="Ro|ot">
                <controls:TextBox Text="{Binding ElementName=Root}" />
              </controls:Grid>
            </Page>
            """);

        var edit = XamlRename.Rename(doc, offset, "Root", CreateFrameworkTypeSystem());

        Assert.Equal(2, Assert.Single(edit!.Changes!).Value.Count);
    }

    private const string SharedTemplatePage = """
        <controls:Page xmlns="using:Microsoft.UI.Xaml"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:controls="using:Microsoft.UI.Xaml.Controls">
          <controls:Page.Resources>
            <DataTemplate x:Key="ChildTemplate">
              <controls:TextBox Text="{Binding ElementName=Source}" />
            </DataTemplate>
          </controls:Page.Resources>
          <controls:StackPanel>
            <controls:TextBox x:Name="{{page}}" />
            <DataTemplate>
              <controls:StackPanel>
                {{row}}
              </controls:StackPanel>
            </DataTemplate>
          </controls:StackPanel>
        </controls:Page>
        """;

    private static string SharedTemplate(string page, string row = "") =>
        SharedTemplatePage.Replace("{{page}}", page).Replace("{{row}}", row);

    // Regression #395: the row's Source wins at runtime when ChildTemplate is hosted in the row template.
    [Theory]
    [InlineData("Sou|rce", "<controls:TextBox x:Name=\"Source\" />")]
    [InlineData("Source", "<controls:TextBox x:Name=\"Sou|rce\" />")]
    public void Rename_RefusesWhenSharedTemplateElementNameHostIsUnknown(string page, string row)
    {
        var (doc, offset) = Caret(SharedTemplate(page, row));

        Assert.Throws<RequestFailedException>(() => XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        var error = Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "PageSource", FrameworkTypeSystem));
        Assert.Contains("line 6", error.Message);
    }

    [Fact]
    public void FindReferencesFromAmbiguousSharedTemplateBindingIsEmpty()
    {
        var (doc, offset) = Caret(SharedTemplate("Source", "<controls:TextBox x:Name=\"Source\" />")
            .Replace("ElementName=Source", "ElementName=Sou|rce"));

        Assert.Empty(XamlLanguageServer.ResolveOccurrences(doc, doc.Parsed.Root!, offset, FrameworkTypeSystem)!);
    }

    [Fact]
    public void Rename_RefusesForSharedControlTemplateInStyle()
    {
        var (doc, offset) = Caret("""
            <controls:Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Page.Resources>
                <Style x:Key="Chrome">
                  <Setter Property="Template">
                    <Setter.Value>
                      <controls:ControlTemplate>
                        <controls:TextBox Text="{Binding ElementName=Source}" />
                      </controls:ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Style>
              </controls:Page.Resources>
              <controls:TextBox x:Name="Sou|rce" />
              <DataTemplate>
                <controls:TextBox x:Name="Source" />
              </DataTemplate>
            </controls:Page>
            """);

        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "PageSource", FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("Sou|rce")]
    [InlineData("Source")]
    public void Rename_UniquePageNameFollowsSharedTemplateReference(string page)
    {
        var buffer = SharedTemplate(page);
        if (!page.Contains('|'))
        {
            buffer = buffer.Replace("ElementName=Source", "ElementName=Sou|rce");
        }

        var edits = RenameEdits(buffer, "PageSource");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("PageSource", edit.NewText));
    }

    // Shadow: an inner Target could hide Source's new name. Capture: the shared template's Target binding could bind to the renamed element.
    [Theory]
    [InlineData("<controls:TextBox x:Name=\"Target\" />", "Source")]
    [InlineData("", "Target")]
    public void Rename_RefusesWhenNewNameCouldRetargetSharedTemplateReference(string row, string sharedReference)
    {
        var (doc, offset) = Caret(SharedTemplate("Sou|rce", row)
            .Replace("ElementName=Source", $"ElementName={sharedReference}"));

        Assert.Throws<RenameValidationException>(() => XamlRename.Rename(doc, offset, "Target", FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("Sou|rce", "<controls:TextBox x:Name=\"Source\" />", 2)]
    [InlineData("Source", "<controls:TextBox x:Name=\"Sou|rce\" />", 1)]
    public void Rename_TemplateLocalElementNameIsUnaffected(string template, string page, int expected)
    {
        var buffer = $$"""
            <controls:Page xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <controls:Page.Resources>
                <DataTemplate x:Key="ChildTemplate">
                  <controls:StackPanel>
                    <controls:TextBox x:Name="{{template}}" />
                    <controls:TextBox Text="{Binding ElementName=Source}" />
                  </controls:StackPanel>
                </DataTemplate>
              </controls:Page.Resources>
              {{page}}
            </controls:Page>
            """;

        Assert.Equal(expected, RenameEdits(buffer, "Renamed").Count);
    }

    [Fact]
    public void Rename_RefusesSharedTemplateReferenceInStandaloneDictionary()
    {
        var (doc, offset) = Caret("""
            <ResourceDictionary xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <DataTemplate x:Key="Host">
                <controls:TextBox x:Name="Sou|rce" />
              </DataTemplate>
              <DataTemplate x:Key="Child">
                <controls:TextBox Text="{Binding ElementName=Source}" />
              </DataTemplate>
            </ResourceDictionary>
            """);

        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "Renamed", FrameworkTypeSystem));
    }

    // A FrameworkElement inside an exported template does not make its nested resource local to this file.
    [Fact]
    public void Rename_RefusesNestedResourceTemplateInStandaloneDictionary()
    {
        var (doc, offset) = Caret("""
            <ResourceDictionary xmlns="using:Microsoft.UI.Xaml"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:controls="using:Microsoft.UI.Xaml.Controls">
              <DataTemplate x:Key="Outer">
                <controls:StackPanel>
                  <controls:StackPanel.Resources>
                    <DataTemplate x:Key="Inner">
                      <controls:TextBox Text="{Binding ElementName=Source}" />
                    </DataTemplate>
                  </controls:StackPanel.Resources>
                </controls:StackPanel>
              </DataTemplate>
              <DataTemplate x:Key="Unrelated">
                <controls:TextBox x:Name="Sou|rce" />
              </DataTemplate>
            </ResourceDictionary>
            """);

        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "Renamed", FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("Out|er", "Outer")]
    [InlineData("Outer", "Out|er")]
    public void Rename_UnsupportedOuterBindRefusesFromDeclarationAndTemplateReference(string declaration, string usage)
    {
        var (doc, offset) = Caret($$"""
            <Page xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TextBox x:Name="{{declaration}}" />
              <TextBlock Text="{x:Bind Format(Outer.Text}" />
              <DataTemplate>
                <TextBox Text="{Binding ElementName={{usage}}}" />
              </DataTemplate>
            </Page>
            """);

        Assert.Throws<RequestFailedException>(() => XamlRename.Rename(doc, offset, "Entry", FrameworkTypeSystem));
    }

    [Fact]
    public void Rename_Name_DoesNotRewriteCustomMarkupExtensionElementNameArgument()
    {
        const string source = """
            namespace Microsoft.UI.Xaml
            {
                public class UIElement { }
                public class Setter { }
            }
            namespace Microsoft.UI.Xaml.Controls
            {
                public class RelativePanel : Microsoft.UI.Xaml.UIElement { }
            }
            namespace Microsoft.UI.Xaml.Markup
            {
                public abstract class MarkupExtension { }
            }
            namespace Microsoft.UI.Xaml.Data
            {
                public class Binding : Microsoft.UI.Xaml.Markup.MarkupExtension { }
            }
            namespace Microsoft.UI.Xaml.Media.Animation
            {
                public class Storyboard { }
            }
            namespace TestApp
            {
                public class ProbeExtension : Microsoft.UI.Xaml.Markup.MarkupExtension
                {
                    public string ElementName { get; set; } = "";
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "TestApp",
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var typeSystem = XamlTypeSystem.FromCompilation(
            compilation,
            ImmutableArray<IAssemblySymbol>.Empty);
        var buffer =
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:local=\"using:TestApp\" x:Name=\"Ro|ot\">" +
            "<TextBox Text=\"{Binding ElementName=Root}\" Tag=\"{local:Probe ElementName=Root}\" />" +
            "</Grid>";

        var edits = RenameEdits(buffer, "Panel", typeSystem);

        Assert.Equal(2, edits.Count);
    }

    [Fact]
    public void Rename_Name_FromUsageCaret_RewritesSameSet()
    {
        var buffer =
            "<Grid x:Name=\"Root\">\n" +
            "  <TextBox Text=\"{Binding ElementName=Ro|ot}\" />\n" +
            "</Grid>";
        var edits = RenameEdits(buffer, "Panel");
        Assert.Equal(2, edits.Count);
        Assert.All(edits, e => Assert.Equal("Panel", e.NewText));
    }

    [Fact]
    public void Rename_ResourceKey_RewritesDeclarationAndStaticResourceUsages()
    {
        var buffer =
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources>\n" +
            "  <Grid Background=\"{StaticResource Accent}\" />\n" +
            "  <Border Background=\"{ThemeResource Accent}\" />\n" +
            "  <Border Background=\"{CustomResource Accent}\" />\n" +
            "</Page>";
        var edits = RenameEdits(buffer, "Brand");
        Assert.Equal(4, edits.Count);
        Assert.All(edits, e => Assert.Equal("Brand", e.NewText));
    }

    [Fact]
    public void ResourceNavigation_ReusesOneIndexForManyReferences()
    {
        const int referenceCount = 250;
        var references = string.Join(
            "\n",
            Enumerable.Range(0, referenceCount)
                .Select(_ => """  <Border Background="{StaticResource Accent}" />"""));
        var (doc, offset) = Caret(
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" />\n" +
            "</Page.Resources>\n" +
            references +
            "\n</Page>");
        var root = doc.Parsed.Root!;
        var index = XamlSemanticFacts.CreateResourceIndex(root, FrameworkTypeSystem);

        var occurrences = XamlLanguageServer.ResolveOccurrences(
            doc,
            root,
            offset,
            FrameworkTypeSystem,
            index);

        Assert.Equal(referenceCount + 1, occurrences?.Count);
        Assert.Equal(referenceCount, index.LookupCount);
    }

    [Fact]
    public void Rename_ResourceKeySupportsPresentationNamespaceAlias()
    {
        var buffer =
            "<Page xmlns:p=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources>\n" +
            "  <Grid Background=\"{p:StaticResource Accent}\" />\n" +
            "  <Border Background=\"{p:ThemeResource Accent}\" />\n" +
            "</Page>";

        var edits = RenameEdits(buffer, "Brand");

        Assert.Equal(3, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Brand", edit.NewText));
    }

    [Fact]
    public void Rename_ResourceKeyDoesNotCrossShadowingScopes()
    {
        const string buffer = """
            <Page>
              <Page.Resources>
                <SolidColorBrush x:Key="Shared" />
              </Page.Resources>
              <Border Background="{StaticResource Shared}" />
              <Grid>
                <Grid.Resources>
                  <SolidColorBrush x:Key="Sha|red" />
                </Grid.Resources>
                <Border Background="{StaticResource Shared}" />
              </Grid>
            </Page>
            """;

        var edits = RenameEdits(buffer, "Inner");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Inner", edit.NewText));
    }

    [Fact]
    public void Rename_OuterResourceKeyDoesNotCrossIntoShadowingScope()
    {
        const string buffer = """
            <Page>
              <Page.Resources>
                <SolidColorBrush x:Key="Sha|red" />
              </Page.Resources>
              <Border Background="{StaticResource Shared}" />
              <Grid>
                <Grid.Resources>
                  <SolidColorBrush x:Key="Shared" />
                </Grid.Resources>
                <Border Background="{StaticResource Shared}" />
              </Grid>
            </Page>
            """;

        var edits = RenameEdits(buffer, "Outer");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Outer", edit.NewText));
    }

    [Fact]
    public void Rename_ResourceKeyInStandaloneDictionary()
    {
        const string buffer = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <SolidColorBrush x:Key="Shared" />
              <Style BasedOn="{StaticResource Sha|red}" />
            </ResourceDictionary>
            """;

        var edits = RenameEdits(buffer, "DictionaryKey");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("DictionaryKey", edit.NewText));
    }

    [Fact]
    public void Rename_ResourceKeyInDerivedStandaloneDictionary()
    {
        const string buffer = """
            <local:AppResources xmlns:local="using:Contoso"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <SolidColorBrush x:Key="Shared" />
              <Style BasedOn="{StaticResource Sha|red}" />
            </local:AppResources>
            """;

        var edits = RenameEdits(buffer, "DerivedKey", FrameworkTypeSystem);

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("DerivedKey", edit.NewText));
    }

    [Fact]
    public void Rename_OuterResourceIgnoresNestedTemplateResource()
    {
        const string buffer = """
            <Page>
              <Page.Resources>
                <Style x:Key="ContainerStyle">
                  <Style.Template>
                    <ControlTemplate>
                      <Grid>
                        <Grid.Resources>
                          <SolidColorBrush x:Key="Shared" />
                        </Grid.Resources>
                        <Border Background="{StaticResource Shared}" />
                      </Grid>
                    </ControlTemplate>
                  </Style.Template>
                </Style>
                <SolidColorBrush x:Key="Sha|red" />
              </Page.Resources>
              <Border Background="{StaticResource Shared}" />
            </Page>
            """;

        var edits = RenameEdits(buffer, "PageKey");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("PageKey", edit.NewText));
    }

    [Fact]
    public void Rename_BareNameRejectsNonFrameworkElements()
    {
        var (doc, offset) = Caret(
            "<local:Plain xmlns:local=\"using:Contoso\" Name=\"Val|ue\" />");

        Assert.Null(XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        Assert.Null(XamlRename.Rename(doc, offset, "Other", FrameworkTypeSystem));
    }

    [Fact]
    public void Rename_RejectsDanglingElementNameReferences()
    {
        var (doc, offset) = Caret(
            "<TextBox xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "Text=\"{Binding ElementName=Miss|ing}\" />");

        Assert.Null(XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        Assert.Null(XamlRename.Rename(doc, offset, "Other", FrameworkTypeSystem));
    }

    [Fact]
    public void Rename_ResourceKeySupportsAlternateXamlPrefix()
    {
        var buffer =
            "<Page xmlns:lang=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Page.Resources>\n" +
            "  <SolidColorBrush lang:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources>\n" +
            "  <Grid Background=\"{StaticResource Accent}\" />\n" +
            "</Page>";

        var edits = RenameEdits(buffer, "Brand");

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Brand", edit.NewText));
    }

    [Fact]
    public void Rename_OnlyRewritesTheTargetedSymbol()
    {
        var buffer =
            "<Grid x:Name=\"Ro|ot\">\n" +
            "  <Grid x:Name=\"Other\" />\n" +
            "  <TextBox Text=\"{Binding ElementName=Other}\" />\n" +
            "</Grid>";
        var edits = RenameEdits(buffer, "Panel");
        Assert.Single(edits);
        Assert.Equal("Panel", edits[0].NewText);
    }

    [Fact]
    public void Rename_EditRangesCoverTheOldNameTokens()
    {
        var buffer =
            "<Grid x:Name=\"Root\">\n" +
            "  <TextBox Text=\"{Binding ElementName=Ro|ot}\" />\n" +
            "</Grid>";
        var (doc, offset) = Caret(buffer);
        var edit = XamlRename.Rename(doc, offset, "Panel", FrameworkTypeSystem);
        Assert.NotNull(edit);
        Assert.All(edit!.Changes[Uri], e => Assert.Equal("Root", Covered(doc, e.Range)));
    }

    [Fact]
    public void Rename_OnNonSymbol_ReturnsNull()
    {
        var (doc, offset) = Caret("<Gr|id x:Name=\"Root\" />");
        Assert.Null(XamlRename.Rename(doc, offset, "Panel"));
    }

    // ---- round 80: RelativePanel alignment + VSM Setter.Target element references ----

    [Fact]
    public void Rename_Name_RewritesRelativePanelAlignmentReferences()
    {
        var buffer =
            "<RelativePanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n" +
            "  <TextBox x:Name=\"An|chor\" />\n" +
            "  <Button RelativePanel.RightOf=\"Anchor\" RelativePanel.AlignTopWith=\"Anchor\" />\n" +
            "</RelativePanel>";
        var edits = RenameEdits(buffer, "Pivot", CreateFrameworkTypeSystem());
        Assert.Equal(3, edits.Count); // declaration + RightOf + AlignTopWith
        Assert.All(edits, e => Assert.Equal("Pivot", e.NewText));
    }

    [Fact]
    public void References_DanglingTargetNameInTemplateDoesNotReachOuterElement()
    {
        var (doc, offset) = Caret(
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:anim=\"using:Microsoft.UI.Xaml.Media.Animation\">\n" +
            "  <Border x:Name=\"Hero\" />\n" +
            "  <DataTemplate>\n" +
            "    <DoubleAnimation anim:Storyboard.TargetName=\"He|ro\" />\n" +
            "  </DataTemplate>\n" +
            "</Grid>");

        var occurrences = XamlLanguageServer.ResolveOccurrences(doc, doc.Parsed.Root!, offset, CreateFrameworkTypeSystem());

        Assert.DoesNotContain(occurrences ?? [], occurrence => occurrence.IsDeclaration);
    }

    [Fact]
    public void Rename_Name_RewritesPrefixedStoryboardTargetName()
    {
        var buffer =
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:anim=\"using:Microsoft.UI.Xaml.Media.Animation\">\n" +
            "  <Border x:Name=\"He|ro\" />\n" +
            "  <DoubleAnimation anim:Storyboard.TargetName=\"Hero\" />\n" +
            "</Grid>";
        var edits = RenameEdits(buffer, "Pivot", CreateFrameworkTypeSystem());
        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Equal("Pivot", edit.NewText));
    }

    [Fact]
    public void Rename_Name_FromRelativePanelUsageCaret_RewritesSameSet()
    {
        var buffer =
            "<RelativePanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n" +
            "  <TextBox x:Name=\"Anchor\" />\n" +
            "  <Button RelativePanel.Below=\"An|chor\" />\n" +
            "</RelativePanel>";
        var edits = RenameEdits(buffer, "Pivot", CreateFrameworkTypeSystem());
        Assert.Equal(2, edits.Count);
        Assert.All(edits, e => Assert.Equal("Pivot", e.NewText));
    }

    [Fact]
    public void Rename_Name_RewritesSetterTargetElementSegmentOnly()
    {
        var buffer =
            "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n" +
            "  <Border x:Name=\"He|ro\" />\n" +
            "  <Setter Target=\"Hero.Background\" Value=\"Red\" />\n" +
            "</Page>";
        var (doc, offset) = Caret(buffer);
        var edit = XamlRename.Rename(doc, offset, "Banner", CreateFrameworkTypeSystem());
        Assert.NotNull(edit);
        var edits = edit!.Changes[Uri];
        Assert.Equal(2, edits.Count); // declaration + Setter.Target element segment
        Assert.All(edits, e => Assert.Equal("Banner", e.NewText));
        // The razor: each edit covers exactly "Hero", never the ".Background" property tail.
        Assert.All(edits, e => Assert.Equal("Hero", Covered(doc, e.Range)));
    }

    [Fact]
    public void PrepareRename_OnSetterTargetElementSegment_ReturnsName()
    {
        var buffer =
            "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n" +
            "  <Border x:Name=\"Hero\" />\n" +
            "  <Setter Target=\"He|ro.Background\" Value=\"Red\" />\n" +
            "</Page>";
        var (doc, offset) = Caret(buffer);
        var result = XamlRename.PrepareRename(doc, offset, CreateFrameworkTypeSystem());
        Assert.NotNull(result);
        Assert.Equal("Hero", result!.Placeholder);
        Assert.Equal("Hero", Covered(doc, result.Range));
    }

    [Fact]
    public void PrepareRename_OnSetterTargetPropertySegment_ReturnsNull()
    {
        // The caret is on the ".Background" property tail — a member on Hero, not the element name.
        var buffer =
            "<Page>\n" +
            "  <Border x:Name=\"Hero\" />\n" +
            "  <Setter Target=\"Hero.Backgr|ound\" Value=\"Red\" />\n" +
            "</Page>";
        var (doc, offset) = Caret(buffer);
        Assert.Null(XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
    }

    // ---- new-name validation -------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1Panel")]
    [InlineData("My Panel")]
    [InlineData("Panel!")]
    [InlineData("local:Panel")]
    [InlineData("Panel.Child")]
    public void Rename_Name_RejectsInvalidIdentifier(string newName)
    {
        var (doc, offset) = Caret("<Grid x:Name=\"Ro|ot\" />");
        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, newName, FrameworkTypeSystem));
    }

    [Theory]
    [InlineData("Panel")]
    [InlineData("_hidden")]
    [InlineData("Panel2")]
    [InlineData("MyGrid_1")]
    public void Rename_Name_AcceptsValidIdentifier(string newName)
    {
        var edits = RenameEdits("<Grid x:Name=\"Ro|ot\" />", newName);
        Assert.Single(edits);
        Assert.Equal(newName, edits[0].NewText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bad<Key")]
    [InlineData("Bad>Key")]
    [InlineData("Bad&Key")]
    [InlineData("Bad{Key")]
    [InlineData("Bad}Key")]
    [InlineData("Bad\"Key")]
    [InlineData("Brand,Accent")]
    [InlineData("Brand=Accent")]
    public void Rename_Key_RejectsForbiddenCharacters(string newName)
    {
        var buffer =
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources></Page>";
        var (doc, offset) = Caret(buffer);
        Assert.Throws<RenameValidationException>(() => XamlRename.Rename(doc, offset, newName));
    }

    [Theory]
    [InlineData("Brand,Accent", "StaticResource", true)]
    [InlineData("Brand,Accent", "StaticResource", false)]
    [InlineData("Brand=Accent", "StaticResource", true)]
    [InlineData("Brand=Accent", "StaticResource", false)]
    [InlineData("Brand,Accent", "ThemeResource", true)]
    [InlineData("Brand,Accent", "ThemeResource", false)]
    [InlineData("Brand=Accent", "ThemeResource", true)]
    [InlineData("Brand=Accent", "ThemeResource", false)]
    public void Rename_KeyRejectsMarkupDelimitersFromDeclarationAndUsage(
        string newName, string extension, bool fromDeclaration)
    {
        var text = $$"""
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Page.Resources><SolidColorBrush x:Key="Accent" Color="Red"/></Page.Resources>
              <Border Background="{ {{extension}} Accent}"/>
            </Page>
            """;
        var doc = new TextDocument(Uri, text);
        var offset = (fromDeclaration ? text.IndexOf("Accent", StringComparison.Ordinal)
            : text.LastIndexOf("Accent", StringComparison.Ordinal)) + 2;
        Assert.NotNull(XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem));
        Assert.Throws<RenameValidationException>(() =>
            XamlRename.Rename(doc, offset, newName, FrameworkTypeSystem));
        Assert.Equal(text, doc.Text);
    }

    [Theory]
    [InlineData("Brand")]
    [InlineData("Brand.Accent")]
    [InlineData("Accent-2")]
    public void Rename_Key_AcceptsPermissiveNames(string newName)
    {
        var buffer =
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\"Acc|ent\" Color=\"Red\" />\n" +
            "</Page.Resources>\n" +
            "  <Grid Background=\"{StaticResource Accent}\" />\n" +
            "</Page>";
        var edits = RenameEdits(buffer, newName);
        Assert.Equal(2, edits.Count);
        Assert.All(edits, e => Assert.Equal(newName, e.NewText));
    }

    [Fact]
    public void Rename_TrimsSurroundingWhitespaceFromNewName()
    {
        var edits = RenameEdits("<Grid x:Name=\"Ro|ot\" />", "  Panel  ");
        Assert.Single(edits);
        Assert.Equal("Panel", edits[0].NewText);
    }

    // ---- robustness ----------------------------------------------------------

    [Fact]
    public void Rename_IsDeterministicAcrossRepeatedCalls()
    {
        var buffer =
            "<Grid x:Name=\"Ro|ot\">\n" +
            "  <TextBox Text=\"{Binding ElementName=Root}\" />\n" +
            "</Grid>";
        var (doc, offset) = Caret(buffer);
        var first = XamlRename.Rename(doc, offset, "Panel", FrameworkTypeSystem)!.Changes[Uri];
        var second = XamlRename.Rename(doc, offset, "Panel", FrameworkTypeSystem)!.Changes[Uri];
        Assert.Equal(first.Count, second.Count);
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].NewText, second[i].NewText);
            Assert.Equal(first[i].Range.Start.Line, second[i].Range.Start.Line);
            Assert.Equal(first[i].Range.Start.Character, second[i].Range.Start.Character);
            Assert.Equal(first[i].Range.End.Line, second[i].Range.End.Line);
            Assert.Equal(first[i].Range.End.Character, second[i].Range.End.Character);
        }
    }

    [Fact]
    public void PrepareRename_OnEmptyDocument_ReturnsNull()
    {
        var doc = new TextDocument(Uri, string.Empty);
        Assert.Null(XamlRename.PrepareRename(doc, 0));
    }

    // ---- whitespace-padded values (round-42 red-team) ------------------------
    // A padded attribute value (e.g. x:Name="Root ") must resolve to the trimmed token only: the edit /
    // highlight range never swallows surrounding whitespace, and a caret out in the padding is off-token.

    [Fact]
    public void Rename_Name_PaddedDeclaration_CoversTrimmedTokenOnly()
    {
        var buffer =
            "<Grid x:Name=\"Ro|ot \">\n" +
            "  <TextBox Text=\"{Binding ElementName=Root}\" />\n" +
            "</Grid>";
        var (doc, offset) = Caret(buffer);
        var edit = XamlRename.Rename(doc, offset, "Panel", FrameworkTypeSystem);
        Assert.NotNull(edit);
        Assert.Equal(2, edit!.Changes[Uri].Count);
        Assert.All(edit.Changes[Uri], e => Assert.Equal("Root", Covered(doc, e.Range)));
    }

    [Fact]
    public void Rename_Name_LeadingAndTrailingWhitespace_CoversTrimmedTokenOnly()
    {
        var edits = RenameEdits("<Grid x:Name=\" Ro|ot \" />", "Panel");
        var (doc, offset) = Caret("<Grid x:Name=\" Ro|ot \" />");
        Assert.Single(edits);
        Assert.Equal("Root", Covered(doc, edits[0].Range));
    }

    [Fact]
    public void Rename_Name_PaddedStoryboardTargetName_CoversTrimmedTokenOnly()
    {
        var buffer =
            "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" x:Name=\"Ro|ot\">\n" +
            "  <Storyboard><DoubleAnimation Storyboard.TargetName=\"Root \" /></Storyboard>\n" +
            "</Grid>";
        var (doc, offset) = Caret(buffer);
        var edit = XamlRename.Rename(doc, offset, "Panel", CreateFrameworkTypeSystem());
        Assert.NotNull(edit);
        Assert.Equal(2, edit!.Changes[Uri].Count);
        Assert.All(edit.Changes[Uri], e => Assert.Equal("Root", Covered(doc, e.Range)));
    }

    [Fact]
    public void Rename_Key_PaddedDeclaration_CoversTrimmedTokenOnly()
    {
        var buffer =
            "<Page><Page.Resources>\n" +
            "  <SolidColorBrush x:Key=\" Acc|ent \" Color=\"Red\" />\n" +
            "</Page.Resources>\n" +
            "  <Grid Background=\"{StaticResource Accent}\" />\n" +
            "</Page>";
        var (doc, offset) = Caret(buffer);
        var edit = XamlRename.Rename(doc, offset, "Brand");
        Assert.NotNull(edit);
        Assert.Equal(2, edit!.Changes[Uri].Count);
        Assert.All(edit.Changes[Uri], e => Assert.Equal("Accent", Covered(doc, e.Range)));
    }

    [Fact]
    public void PrepareRename_PaddedDeclaration_ReturnsTrimmedTokenRange()
    {
        var (doc, offset) = Caret("<Grid x:Name=\"Ro|ot \" />");
        var result = XamlRename.PrepareRename(doc, offset, FrameworkTypeSystem);
        Assert.NotNull(result);
        Assert.Equal("Root", Covered(doc, result!.Range));
    }

    [Fact]
    public void Rename_CaretAtTokenEndBoundary_RenamesTrimmedToken()
    {
        // Caret sits immediately after the last identifier char (before the trailing space): this is the
        // token's end boundary, so it renames — but only the token, never the trailing whitespace.
        var (doc, offset) = Caret("<Grid x:Name=\"Root| \" />");
        var edit = XamlRename.Rename(doc, offset, "Panel", FrameworkTypeSystem);
        Assert.NotNull(edit);
        Assert.Single(edit!.Changes[Uri]);
        Assert.Equal("Root", Covered(doc, edit.Changes[Uri][0].Range));
    }

    [Fact]
    public void Rename_CaretInTrailingPadding_ReturnsNull()
    {
        // Caret sits past the token, out in the value's trailing whitespace: not renameable.
        var (doc, offset) = Caret("<Grid x:Name=\"Root |\" />");
        Assert.Null(XamlRename.Rename(doc, offset, "Panel"));
        Assert.Null(XamlRename.PrepareRename(doc, offset));
    }

    [Fact]
    public void Rename_Name_RejectsPartialEditWithoutCompleteSdkSemantics()
    {
        var (doc, offset) = Caret(
            "<Grid x:Name=\"Ro|ot\">" +
            "<TextBox Text=\"{Binding ElementName=Root}\" />" +
            "<DoubleAnimation Storyboard.TargetName=\"Root\" />" +
            "</Grid>");

        Assert.Null(XamlRename.PrepareRename(doc, offset));
        Assert.Null(XamlRename.Rename(doc, offset, "Panel"));
    }
}
