using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using WinUiXaml.LanguageServer.Lsp;
using WinUiXaml.Workspace;
using Xunit;

namespace WinUiXaml.LanguageServer.Tests;

public class XamlValidatorTests
{
    private const string Types = """
        namespace TestApp
        {
            public class BasePage : Microsoft.UI.Xaml.FrameworkElement
            {
                public string Hidden(string first, string second) => first;
                public void OnBaseClick() { }
                private void PrivateBaseClick() { }
                protected string ProtectedText { get; } = "";
                internal string InternalText { get; } = "";
                private protected string PrivateProtectedText { get; } = "";
            }

            public class Page : BasePage
            {
                public double Width { get; set; }
                public bool IsEnabled { get; set; }
                public Microsoft.UI.Xaml.Visibility Visibility { get; set; }
                public double? OptionalWidth { get; set; }
                public double? OptionalWidthTarget { get; set; }
                public ConvertibleWidth ConvertibleWidth { get; set; }
                public Microsoft.UI.Xaml.Data.BindingMode Mode { get; set; }
                public string Text { get; set; } = "";
                public static string StaticTitle { get; } = "";
                public static string StaticFormat(string value) => value;
                public static bool StaticNegate(bool value) => !value;
                public ushort Code { get; set; }
                private string SecretText { get; } = "";
                private char Letter { get; } = 'A';
                public Microsoft.UI.Xaml.CornerRadius CornerRadius { get; set; }
                public Microsoft.UI.Xaml.Thickness Margin { get; set; }
                public Microsoft.UI.Xaml.Media.Brush Foreground { get; set; } = new Microsoft.UI.Xaml.Media.Brush();
                public Microsoft.UI.Xaml.Media.ImageSource Image { get; set; }
                public Windows.UI.Xaml.Media.ImageSource LegacyImage { get; set; }
                public System.Uri Uri { get; set; }
                public System.Uri? OptionalUri { get; set; }
                public string ImagePath { get; set; } = "";
                public Microsoft.UI.Xaml.Input.ICommand Command { get; set; }
                public Microsoft.UI.Xaml.DataTemplate ItemTemplate { get; set; }
                public string? OptionalImagePath { get; set; }
                public Windows.UI.Color Color { get; set; }
                public Microsoft.UI.Xaml.ResourceDictionary Resources { get; } = new();
                public Child Child { get; } = new Child();
                public System.Collections.ObjectModel.ObservableCollection<Child> Children { get; } = new();
                public System.Collections.Generic.List<System.Collections.Generic.List<Child>> NestedChildren { get; } = new();
                public Formatter Formatter { get; } = new Formatter();
                public BasePage OtherBase { get; } = new BasePage();
                public string Format(string value) => value;
                private string PrivateFormat(string value) => value;
                public string Choose(string value) => value;
                public string Choose(string first, string second) => first;
                public string Optional(string value = "") => value;
                public string Variadic(params string[] values) => "";
                public string Zero() => "";
                public string Literal(string value) => value;
                public string Pair(string first, Child second) => first;
                public bool NegateReady() => false;
                public bool NegateArg(bool value) => !value;
                public Microsoft.UI.Xaml.Visibility ReadyVisibility() => Microsoft.UI.Xaml.Visibility.Visible;
                public int CalculateCount() => 0;
                public bool Select(string value) => true;
                public Microsoft.UI.Xaml.Visibility Select(Child value) => Microsoft.UI.Xaml.Visibility.Visible;
                public bool SelectLiteral(string value) => true;
                public Microsoft.UI.Xaml.Visibility SelectLiteral(bool value) => Microsoft.UI.Xaml.Visibility.Visible;
                public bool SelectNumber(int value) => true;
                public Microsoft.UI.Xaml.Visibility SelectNumber(double value) => Microsoft.UI.Xaml.Visibility.Visible;
                public bool Rank(string value) => true;
                public Microsoft.UI.Xaml.Visibility Rank(string value, string suffix = "") => Microsoft.UI.Xaml.Visibility.Visible;
                public bool Spread(string value) => true;
                public Microsoft.UI.Xaml.Visibility Spread(params string[] values) => Microsoft.UI.Xaml.Visibility.Visible;
                public new string Hidden(string value) => value;
                public event Handler Clicked;
                public event ValueHandler ValueChanged;
                private void OnClick() { }
                private string BadClick() => "";
                private void OnValueChanged(object sender, string value) { }
                private void BadValueChanged(string value) { }
                private void GenericValueChanged<T>(object sender, T value) { }
                private string WrongReturn(object sender, string value) => value;
            }

            public delegate void Handler();
            public delegate void ValueHandler(object sender, string value);

            public class Child
            {
                public string Name { get; } = "";
                public (int Count, string Label) Tuple { get; } = (1, "two");
                public (int, int, int, int, int, int, int, int) WideTuple { get; } = default;
                public (int Item1, int Item2) DefaultNamedTuple { get; } = default;
                public (int A, int B, int C, int D, int E, int F, int G, int H) WideNamedTuple { get; } = default;
                public System.IDisposable Resource { get; } = null;
                public FormatOnly FormatOnly { get; } = new FormatOnly();
                public EqualsOverload EqualsOverload { get; } = new EqualsOverload();
                public string Text { get; set; } = "";
                public Microsoft.UI.Xaml.Visibility Visibility { get; set; }
                public Formatter Formatter { get; } = new Formatter();
                public bool IsReady() => true;
                public int CalculateCount() => 0;
                internal string InternalText { get; } = "";
                internal string InternalFormat(string value) => value;
                private string Secret { get; } = "";
                public string PrivateGetter { private get; set; } = "";
            }

            public static class BindStatics
            {
                public static bool Flag { get; } = true;
                internal static bool InternalFlag { get; } = true;
                public static Child Child { get; } = new();
                public static System.Collections.Generic.List<Child> Children { get; } = new();
                public static Formatter Formatter { get; } = new();
                public static string Format(string value) => value;
                public static string Format(string first, string second) => first;
                public static bool Negate(bool value) => !value;
                public static Microsoft.UI.Xaml.Visibility ToVisibility(bool value) => Microsoft.UI.Xaml.Visibility.Visible;
                public static string PrivateGetter { private get; set; } = "";
            }

            public readonly struct ConvertibleWidth
            {
                public static implicit operator double(ConvertibleWidth value) => 0;
            }

            public class FormatOnly
            {
                public string ToString(string format) => format;
            }

            public class EqualsOverload
            {
                public bool Equals(EqualsOverload other) => true;
            }

            public class Formatter
            {
                public string Format(Child value) => value.Name;
                public bool IsReady(Child value) => true;
                public Microsoft.UI.Xaml.Visibility ToVisibility(Child value) => Microsoft.UI.Xaml.Visibility.Visible;
            }

            public class RenamedTemplate : Microsoft.UI.Xaml.FrameworkTemplate { }
            public class TemplateLookalike { }
            public class ResourceDictionary : System.Collections.Generic.Dictionary<object, object> { }
            public class DerivedDictionary : Microsoft.UI.Xaml.ResourceDictionary { }

            public class Grid
            {
                public System.Collections.Generic.List<RowDefinition> RowDefinitions { get; } = new();
                public Microsoft.UI.Xaml.Controls.ColumnDefinitionCollection ColumnDefinitions { get; } = new();
                public TransitionCollection ChildrenTransitions { get; } = new();
                public static int GetRow(object value) => 0;
                public static void SetRow(object value, int row) { }
            }
            public class ScrollViewer
            {
                public static string GetHorizontalScrollBarVisibility(object value) => "";
                public static void SetHorizontalScrollBarVisibility(object value, string visibility) { }
            }
            public class WriteOnlyAttached
            {
                public static void SetValue(object value, string text) { }
            }
            public class NarrowAttached
            {
                public static string GetValue(StyleHostOther value) => "";
                public static void SetValue(StyleHostOther value, string text) { }
            }

            public class RowDefinition { }
            public class ColumnDefinition { }
            public class Transition { }
            public class RepositionThemeTransition : Transition { }
            public class TransitionCollection : System.Collections.Generic.List<Transition> { }
            public class Button { }
            public class SampleRow
            {
                public System.Collections.ObjectModel.ObservableCollection<RowSample> SampleCards { get; } = new();
            }
            public class RowSample { }
            public class StyledControl
            {
                public string Text { get; set; } = "";
                public string WriteOnly { set { } }
                public System.Collections.Generic.IList<Child> Items { get; } =
                    new System.Collections.Generic.List<Child>();
            }
            public class StyleHostBase : Microsoft.UI.Xaml.FrameworkElement { }
            public class StyleHostDerived : StyleHostBase { }
            public class StyleHostOther : Microsoft.UI.Xaml.FrameworkElement { }
            public class ItemsHost
            {
                public object ItemsSource { get; set; }
                public Microsoft.UI.Xaml.DataTemplate ItemTemplate { get; set; }
            }
            public class BaseControl { }
            public abstract class AbstractElement : Microsoft.UI.Xaml.FrameworkElement { }
            public class ProtectedElement : Microsoft.UI.Xaml.FrameworkElement { protected ProtectedElement() { } }
            public class InternalCtorElement : Microsoft.UI.Xaml.FrameworkElement { internal InternalCtorElement() { } }
            public class NeedsArgs { public NeedsArgs(string value) { } }
            [Microsoft.UI.Xaml.Markup.ContentProperty(Name = "Children")]
            public class UiPanel : Microsoft.UI.Xaml.FrameworkElement
            {
                public System.Collections.Generic.List<Microsoft.UI.Xaml.UIElement> Children { get; } = new();
            }
            public class GoodRoot : BaseControl { }
            public class WrongRoot { }

            [Microsoft.UI.Xaml.Markup.ContentProperty(Name = "Content")]
            public class ContentHost
            {
                public object Content { get; set; }
            }

            [Microsoft.UI.Xaml.Markup.ContentProperty(Name = "Header")]
            public class SettingsExpander
            {
                public object Header { get; set; }
                public object ItemsHeader { get; set; }
                public Microsoft.UI.Xaml.DataTemplate ItemTemplate { get; set; }
            }
        }

        namespace Microsoft.UI.Xaml
        {
            public struct CornerRadius { }
            public struct Thickness { }
            public class FrameworkTemplate { }
            public class UIElement { }
            public class FrameworkElement : UIElement
            {
                public string Name { get; set; } = "";
                public Style Style { get; set; }
                public ResourceDictionary Resources { get; } = new();
            }
            public enum Visibility { Visible, Collapsed }
            public class ResourceDictionary
            {
                public System.Collections.Generic.IDictionary<object, object> ThemeDictionaries { get; }
                    = new System.Collections.Generic.Dictionary<object, object>();
            }
            public class DataTemplate : FrameworkTemplate { }
            public class Style { public System.Type TargetType { get; set; } }
            public class Setter { public string Property { get; set; } = ""; }
        }

        namespace Microsoft.UI.Xaml.Input
        {
            public interface ICommand { }
        }

        namespace Microsoft.UI.Xaml.Markup
        {
            [System.AttributeUsage(System.AttributeTargets.Class, Inherited = true)]
            public sealed class ContentPropertyAttribute : System.Attribute
            {
                public string Name { get; set; } = "";
            }
        }

        namespace Microsoft.UI.Xaml.Data
        {
            public enum BindingMode { OneTime, OneWay, TwoWay }
            public enum RelativeSourceMode { Self, TemplatedParent }
            public class RelativeSource
            {
                public RelativeSourceMode Mode { get; set; }
            }
            public class Binding
            {
                public string Path { get; set; } = "";
                public BindingMode Mode { get; set; }
                public string ElementName { get; set; } = "";
                public RelativeSource RelativeSource { get; set; }
                public object Converter { get; set; }
            }
        }

        namespace Microsoft.UI.Xaml.Controls
        {
            public class ColumnDefinitionCollection : System.Collections.Generic.List<TestApp.ColumnDefinition> { }
            public class ControlTemplate : Microsoft.UI.Xaml.FrameworkTemplate
            {
                public System.Type TargetType { get; set; }
            }
        }

        namespace Microsoft.UI.Xaml.Media
        {
            public class Brush { }
            public class SolidColorBrush : Brush { }
            public class ImageSource { }
        }

        namespace Windows.UI
        {
            public struct Color { }
        }

        namespace Windows.UI.Xaml.Media
        {
            public class ImageSource { }
        }

        namespace Toolkit
        {
            public static class FrameworkElementExtensions
            {
                public static bool GetIsEnabled(Microsoft.UI.Xaml.FrameworkElement value) => false;
                public static void SetIsEnabled(Microsoft.UI.Xaml.FrameworkElement value, bool enabled) { }
            }

            public static class ChildExtensions
            {
                public static int GetRank(TestApp.Child value) => 0;
                public static void SetRank(TestApp.Child value, int rank) { }
            }
        }

        namespace Microsoft.UI
        {
            public static class Colors
            {
                public static Windows.UI.Color Red => default;
                public static Windows.UI.Color Transparent => default;
            }
        }

        namespace System.Collections.ObjectModel
        {
            public class ObservableCollection<T> : System.Collections.Generic.List<T> { }
        }

        namespace TestApp.Controls
        {
            public class CustomButton : Microsoft.UI.Xaml.FrameworkElement { }
        }
        """;

    [Fact]
    public void AttachedPropertyBindPath_ValidatesOwnerAndMember()
    {
        var valid = Validate(Page("""Text="{x:Bind (Grid.Row)}" """));
        Assert.DoesNotContain(valid, d => d.Code == XamlValidator.UnknownAttachedPropertyCode);

        var invalid = Validate(Page("""Text="{x:Bind (Grid.Rwo)}" """));
        Assert.Contains(invalid, d =>
            d.Code == XamlValidator.UnknownAttachedPropertyCode &&
            d.Message.Contains("'Rwo'"));

        var invalidTail = Validate(Page("""Text="{x:Bind (Grid.Row).Missing}" """));
        Assert.Contains(invalidTail, d =>
            d.Code == XamlValidator.UnknownBindMemberCode &&
            d.Message.Contains("'Missing'"));
    }

    [Fact]
    public void BindFunction_ReportsUnsupportedArgumentCount()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Format(Child, Child)}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.InvalidBindFunctionCode &&
            d.Message.Contains("2 argument(s)"));
    }

    [Fact]
    public void BindFunction_ReportsNonCallableMember()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Child()}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.InvalidBindFunctionCode &&
            d.Message.Contains("not a callable method"));
    }

    // Parity with path bindings: an argument member that exists but is out of reach is inaccessible, not unknown.
    [Fact]
    public void BindFunction_ReportsInaccessibleArgumentMemberAsInaccessible()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Format(Child.Secret)}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.InaccessibleBindMemberCode &&
            d.Message.Contains("'Secret' is not accessible to x:Bind."));
        Assert.DoesNotContain(diagnostics, d => d.Code == XamlValidator.UnknownBindMemberCode);
    }

    [Theory]
    [InlineData("Choose(Text)")]
    [InlineData("Choose(Text, Text)")]
    [InlineData("Optional()")]
    [InlineData("Variadic()")]
    [InlineData("Variadic(Text, Text)")]
    [InlineData("Zero( )")]
    [InlineData("Literal('a,b')")]
    [InlineData("Formatter.Format(Child)")]
    [InlineData("Pair(')', Child)")]
    [InlineData("PrivateFormat(SecretText)")]
    [InlineData("Child.InternalFormat(Text)")]
    [InlineData("Format(Child.InternalText)")]
    public void BindFunction_AcceptsValidOverloadsAndFlexibleParameters(string path)
    {
        var diagnostics = Validate(Page($$"""Text="{x:Bind {{path}}}" """));

        Assert.DoesNotContain(diagnostics, d => d.Code == XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(diagnostics, d => d.Code == XamlValidator.UnknownBindMemberCode);
    }

    [Fact]
    public void BindPath_AcceptsRepeatedIndexers()
    {
        var diagnostics = Validate(
            Page("""Text="{x:Bind NestedChildren[0][0].Name}" """));

        Assert.DoesNotContain(
            diagnostics,
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindAssignmentCode);
    }

    // An attached step after a dot is a property path, not a call (WinUI ParsePath_TestPathDotAttached).
    [Fact]
    public void AttachedPathStep_IsNotTreatedAsAFunctionCall()
    {
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Child.(local:Grid.Row)}" """)),
            d => d.Code == XamlValidator.InvalidBindFunctionCode);
    }

    // A derived static Join(a) hides only same-arity base overloads on a qualified call.
    [Fact]
    public void QualifiedStaticCall_KeepsInheritedOverloadsWithADifferentParameterCount()
    {
        const string statics = """
            namespace TestApp
            {
                public class StaticBase { public static string Join(string a, string b) => a; }
                public class StaticDerived : StaticBase { public static string Join(string a) => a; }
            }
            """;

        Assert.DoesNotContain(
            ValidateWithSource(Page("""Text="{x:Bind local:StaticDerived.Join(Text, Text)}" """), Types + statics),
            d => d.Code == XamlValidator.InvalidBindFunctionCode);
        AssertErrorSurvivesErrorsOnly(
            ValidateWithSource(Page("""Text="{x:Bind local:StaticDerived.Join(Text, Text, Text)}" """), Types + statics),
            XamlValidator.InvalidBindFunctionCode);
    }

    // On the page, an x:Name resolves before an inherited member of the same name (WinUI ResolveNameOnRoot).
    [Fact]
    public void BindPath_OnThePagePrefersTheNamedElementOverAMember()
    {
        Assert.DoesNotContain(
            Validate(PageWithContent("""<Child x:Name="Text" /><Child Text="{x:Bind Text.Name}" />""")),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
        AssertErrorSurvivesErrorsOnly(
            Validate(PageWithContent("""<Child x:Name="Text" /><Child Text="{x:Bind Text.Nope}" />""")),
            XamlValidator.UnknownBindMemberCode);
    }

    // A '[' inside a quoted key is part of the key, not a second indexer.
    [Theory]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels['section[0]'].Length}" />""")]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels[&quot;section[0]&quot;].Length}" />""")]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels[&quot;a.b&quot;].Length}" />""")]
    [InlineData("""<Child Text="{x:Bind local:StaticLabels.Labels['section[0]'].Length}" />""")]
    [InlineData("""<Child Text="{x:Bind local:StaticLabels.Labels[&quot;section[0]&quot;].Length}" />""")]
    public void QuotedIndexerKeys_MayContainBrackets(string content)
    {
        const string statics = """
            namespace TestApp
            {
                public static class StaticLabels
                {
                    public static System.Collections.Generic.Dictionary<string, string> Labels { get; } = new();
                }
            }
            """;

        Assert.DoesNotContain(
            ValidateWithSource(PageWithContent(content), Types + UnresolvedBaseTypes + statics),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
    }

    // x:Bind finds an x:Name in an enclosing template's namescope (WinUI BindTestbed outOfScopeBlock).
    [Theory]
    [InlineData("outer.Text", false)]
    [InlineData("Formatter.Format(outer)", false)]
    [InlineData("outer.Nope", true)]
    public void BindPath_ResolvesNamesFromEnclosingTemplateScopes(string path, bool invalid)
    {
        var xaml = $$"""
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  xmlns:c="using:Microsoft.UI.Xaml.Controls"
                  x:Class="TestApp.Page">
              <ui:DataTemplate x:DataType="local:Child">
                <ContentHost>
                  <Child x:Name="outer" />
                  <ContentHost>
                    <c:ControlTemplate>
                      <Child Text="{x:Bind {{path}}, Mode=OneWay}" />
                    </c:ControlTemplate>
                  </ContentHost>
                </ContentHost>
              </ui:DataTemplate>
            </Page>
            """;

        var diagnostics = Validate(xaml);
        if (invalid)
        {
            AssertErrorSurvivesErrorsOnly(diagnostics, XamlValidator.UnknownBindMemberCode);
        }
        else
        {
            Assert.DoesNotContain(diagnostics, d => d.Code is
                XamlValidator.UnknownBindMemberCode or XamlValidator.InvalidBindFunctionCode);
        }
    }

    // Outside a template, a named element beats a same-named page member in function arguments.
    [Fact]
    public void BindFunctionArgument_OnThePagePrefersTheNamedElement()
    {
        Assert.DoesNotContain(
            Validate(PageWithContent("""<Child x:Name="Text" /><Child Text="{x:Bind Format(Text.Name)}" />""")),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
    }

    // Inside a template, an x:DataType member wins over a same-named element in function arguments.
    [Fact]
    public void BindFunctionArgument_PrefersTheTemplateDataTypeOverANamedElement()
    {
        const string rows = """
            namespace TestApp
            {
                public class Target { public string Label { get; } = ""; }
                public class Row
                {
                    public Target Target { get; } = new();
                    public string Show(string value) => value;
                }
            }
            """;
        const string template = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <ui:DataTemplate x:DataType="local:Row">
                <Child x:Name="Target" Text="{x:Bind Show(Target.PATH)}" />
              </ui:DataTemplate>
            </Page>
            """;

        Assert.DoesNotContain(
            ValidateWithSource(template.Replace("PATH", "Label"), Types + rows),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
        AssertErrorSurvivesErrorsOnly(
            ValidateWithSource(template.Replace("PATH", "Nope"), Types + rows),
            XamlValidator.UnknownBindMemberCode);
    }

    [Fact]
    public void CastPath_RejectsPrivateMembersOnTheCastType()
    {
        Assert.Single(
            Validate(Page("""Text="{x:Bind (local:Child)Secret}" """)),
            d => d.Code == XamlValidator.InaccessibleBindMemberCode);
    }

    // A derived Hidden(string) hides only same-arity base overloads; Hidden(string, string) stays callable.
    [Fact]
    public void BindFunction_KeepsInheritedOverloadsWithADifferentParameterCount()
    {
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Hidden(Text, Text)}" """)),
            d => d.Code == XamlValidator.InvalidBindFunctionCode);
        AssertErrorSurvivesErrorsOnly(
            Validate(Page("""Text="{x:Bind Hidden(Text, Text, Text)}" """)),
            XamlValidator.InvalidBindFunctionCode);
    }

    [Fact]
    public void BindFunction_ReportsInvalidDottedReceiverMember()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Child.Missing.Format(Child)}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.UnknownBindMemberCode &&
            d.Message.Contains("'Missing'"));
    }

    [Fact]
    public void BindFunction_ReportsUnknownMethodOnDottedReceiverType()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Formatter.Missing(Child)}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.InvalidBindFunctionCode &&
            d.Message.Contains("'Formatter'"));
    }

    [Fact]
    public void DesignInstance_ReportsUnknownType()
    {
        var diagnostics = Validate(Page(
            """d:DataContext="{d:DesignInstance Type=local:Missing}" """));

        Assert.Contains(diagnostics, d =>
            d.Code == XamlValidator.UnknownDirectiveTypeCode &&
            d.Message.Contains("local:Missing"));
    }

    [Fact]
    public void McIgnorable_ReportsOnlyUndeclaredEntries()
    {
        var diagnostics = Validate(Page("""mc:Ignorable="d missing" """));

        var diagnostic = Assert.Single(
            diagnostics, d => d.Code == XamlValidator.UnknownIgnorablePrefixCode);
        Assert.Contains("'missing'", diagnostic.Message);
    }

    [Theory]
    [InlineData("""Width="abc" """, true)]
    [InlineData("""Width="12.5" """, false)]
    [InlineData("""Width="Auto" """, false)]
    [InlineData("""Width='12.5' """, false)]
    [InlineData("""Width="{x:Bind Child}" """, false)]
    [InlineData("""IsEnabled="not-bool" """, true)]
    public void PrimitiveAttributeValues_AreValidatedConservatively(string attribute, bool invalid)
    {
        var diagnostics = Validate(Page(attribute));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.InvalidAttributeValueCode));
    }

    [Fact]
    public void AttachedPrimitiveAttributeValues_AreValidated()
    {
        var diagnostics = Validate(Page("""Grid.Row="abc" """));

        Assert.Contains(diagnostics, d => d.Code == XamlValidator.InvalidAttributeValueCode);
    }

    [Theory]
    [InlineData("""CornerRadius="8" """, false)]
    [InlineData("""CornerRadius="8,0,8,0" """, false)]
    [InlineData("""CornerRadius="8 0 8 0" """, false)]
    [InlineData("""CornerRadius="8,bad,8,0" """, true)]
    [InlineData("""CornerRadius="" """, true)]
    [InlineData("""Margin="4" """, false)]
    [InlineData("""Margin="4,8" """, false)]
    [InlineData("""Margin="4 8 4 8" """, false)]
    [InlineData("""Margin="4,,8" """, true)]
    [InlineData("""Margin="" """, true)]
    public void WinUiNumericStructValues_AreValidated(string attribute, bool invalid)
    {
        var diagnostics = Validate(Page(attribute));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.InvalidAttributeValueCode));
    }

    [Theory]
    [InlineData("""Foreground="Red" """, false)]
    [InlineData("""Foreground="transparent" """, false)]
    [InlineData("""Foreground="#123" """, false)]
    [InlineData("""Foreground="#80112233" """, false)]
    [InlineData("""Foreground="DefinitelyNotABrush" """, true)]
    [InlineData("""Foreground="#12XX34" """, true)]
    [InlineData("""Foreground="" """, true)]
    [InlineData("""Color="Red" """, false)]
    [InlineData("""Color="NoSuchColor" """, true)]
    public void BrushAndColorValues_AreValidated(string attribute, bool invalid)
    {
        var diagnostics = Validate(Page(attribute));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.InvalidAttributeValueCode));
    }

    [Fact]
    public void EmptyStringProperty_RemainsValid()
    {
        var diagnostics = Validate(Page("""Text="" """));

        Assert.DoesNotContain(diagnostics, d => d.Code == XamlValidator.InvalidAttributeValueCode);
    }

    [Fact]
    public void InvalidEnumAttributeValue_CarriesAuthoritativeMemberSuggestions()
    {
        var diagnostic = Assert.Single(
            Validate(Page("""Mode="OneWya" """)),
            d => d.Code == XamlValidator.InvalidAttributeValueCode);

        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("OneWya", data.Bad);
        Assert.Contains("OneWay", data.Suggestions);
    }

    [Fact]
    public void MisspelledBooleanValue_SuggestsTrueOrFalse()
    {
        var diagnostic = Assert.Single(
            Validate(Page("""IsEnabled="Flase" """)),
            d => d.Code == XamlValidator.InvalidAttributeValueCode);

        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("False", Assert.Single(data.Suggestions));
    }

    [Fact]
    public void MisspelledKnownThemeResource_IsReportedWithSuggestion()
    {
        var diagnostics = Validate(
            Page("""Foreground="{ui:ThemeResource TextFillColorSecondaryBru}" """),
            "TextFillColorSecondaryBrush");

        var diagnostic = Assert.Single(
            diagnostics,
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
        Assert.Equal(1, diagnostic.Severity);
        var data = Assert.IsType<Lsp.DiagnosticData>(diagnostic.Data);
        Assert.Contains("TextFillColorSecondaryBrush", data.Suggestions);
    }

    [Fact]
    public void KnownResourceKey_RemainsValidAndMissingKeyIsReported()
    {
        var known = Validate(
            Page("""Foreground="{ui:ThemeResource TextFillColorSecondaryBrush}" """),
            "TextFillColorSecondaryBrush");
        var missing = Validate(
            Page("""Foreground="{ui:ThemeResource LibraryProvidedBrush}" """),
            "TextFillColorSecondaryBrush");

        Assert.DoesNotContain(known, item => item.Code == XamlValidator.UnknownResourceKeyCode);
        Assert.Contains(missing, item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Theory]
    [InlineData("StaticResource", "StyleHostOther", "StyleHostBase")]
    [InlineData("ThemeResource", "StyleHostBase", "StyleHostDerived")]
    public void ResourceStyle_WithIncompatibleTargetType_IsReported(
        string resourceExtension,
        string consumerType,
        string targetType)
    {
        var xaml = $$"""
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <ui:Style x:Key="LocalStyle" TargetType="local:{{targetType}}" />
              </Page.Resources>
              <local:{{consumerType}} Style="{ui:{{resourceExtension}} LocalStyle}" />
            </Page>
            """;

        var diagnostic = Assert.Single(
            Validate(xaml),
            item => item.Code == XamlValidator.InvalidStyleTargetTypeCode);
        Assert.Equal(1, diagnostic.Severity);
        Assert.Contains($"targets '{targetType}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains($"element type '{consumerType}'", diagnostic.Message, StringComparison.Ordinal);

        var document = new TextDocument("file:///C:/test/Page.xaml", xaml);
        Assert.Equal(
            xaml.LastIndexOf("LocalStyle", StringComparison.Ordinal),
            document.OffsetAt(diagnostic.Range.Start));
        Assert.Equal(
            xaml.LastIndexOf("LocalStyle", StringComparison.Ordinal) + "LocalStyle".Length,
            document.OffsetAt(diagnostic.Range.End));
    }

    [Theory]
    [InlineData("StaticResource", "StyleHostBase")]
    [InlineData("ThemeResource", "StyleHostDerived")]
    public void ResourceStyle_WithCompatibleTargetType_RemainsClean(
        string resourceExtension,
        string consumerType)
    {
        var xaml = $$"""
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <ui:Style x:Key="LocalStyle" TargetType="local:StyleHostBase" />
              </Page.Resources>
              <local:{{consumerType}} Style="{ui:{{resourceExtension}} LocalStyle}" />
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.InvalidStyleTargetTypeCode);
    }

    [Fact]
    public void StaticResourceStyle_UsesNearestResourceScope()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <ui:Style x:Key="ScopedStyle" TargetType="local:StyleHostOther" />
              </Page.Resources>
              <local:StyleHostBase Style="{ui:StaticResource ScopedStyle}">
                <local:StyleHostBase.Resources>
                  <ui:Style x:Key="ScopedStyle" TargetType="local:StyleHostBase" />
                </local:StyleHostBase.Resources>
              </local:StyleHostBase>
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.InvalidStyleTargetTypeCode);
    }

    [Fact]
    public void StaticResourceStyle_WithoutLocalAuthoritativeTarget_RemainsClean()
    {
        Assert.DoesNotContain(
            Validate(
                Page("""Style="{ui:StaticResource ExternalStyle}" """),
                "ExternalStyle"),
            item => item.Code == XamlValidator.InvalidStyleTargetTypeCode);
    }

    [Fact]
    public void NestedMisspelledResource_IsReported()
    {
        var diagnostics = Validate(
            Page("""Foreground="{ui:Binding Source={ui:StaticResource AccentBru}}" """),
            "AccentBrush");

        Assert.Contains(diagnostics, item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void MissingConverterResource_IsReportedWithoutNearMatch()
    {
        var diagnostics = Validate(
            Page("""Text="{ui:Binding Converter={ui:StaticResource CompletelyMissingConverter}}" """),
            "AccentBrush");

        Assert.Contains(
            diagnostics,
            item => item.Code == XamlValidator.UnknownResourceKeyCode &&
                item.Message.Contains("CompletelyMissingConverter", StringComparison.Ordinal));
    }

    [Fact]
    public void ResourceReferencesAllowForwardDeclarationsInSameDictionary()
    {
        const string staticReference = """
            <ResourceDictionary
                xmlns="using:Microsoft.UI.Xaml"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:local="using:TestApp">
              <local:Child x:Key="Consumer" Text="{StaticResource Later}" />
              <local:Child x:Key="Later" />
            </ResourceDictionary>
            """;
        var themeReference = staticReference.Replace(
            "{StaticResource Later}",
            "{ThemeResource Later}",
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            Validate(staticReference),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
        Assert.DoesNotContain(
            Validate(themeReference),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void NamedAndKeyedResourceEntries_CollideInOneDictionary()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <Child x:Name="Duplicate" />
                <Child x:Key="Duplicate" />
              </Page.Resources>
            </Page>
            """;

        Assert.Single(
            Validate(xaml),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void NamedResourceEntry_IsVisibleToStaticResourceReferences()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <Child x:Name="ShowTransitions" />
              </Page.Resources>
              <Child Text="{ui:StaticResource ShowTransitions}" />
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void NestedResourceDictionaryKey_DoesNotLeakToOuterScope()
    {
        const string xaml = """
            <ResourceDictionary
                xmlns="using:Microsoft.UI.Xaml"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:local="using:TestApp">
              <ResourceDictionary x:Key="Nested">
                <local:Child x:Key="NestedOnly" />
              </ResourceDictionary>
              <local:Child x:Key="Consumer" Text="{StaticResource NestedOnly}" />
            </ResourceDictionary>
            """;

        Assert.Contains(
            Validate(xaml),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void ExplicitResourceDictionaryWrapper_IsTransparentButKeyedDictionaryIsNot()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <ui:ResourceDictionary>
                  <Child x:Key="Wrapped" />
                  <ui:ResourceDictionary x:Key="Nested">
                    <Child x:Key="NestedOnly" />
                  </ui:ResourceDictionary>
                </ui:ResourceDictionary>
              </Page.Resources>
              <Child Text="{ui:StaticResource Wrapped}" />
              <Child Text="{ui:StaticResource NestedOnly}" />
            </Page>
            """;

        var missing = Validate(xaml)
            .Where(item => item.Code == XamlValidator.UnknownResourceKeyCode)
            .ToArray();
        Assert.Single(missing);
        Assert.Contains("NestedOnly", missing[0].Message);
    }

    [Fact]
    public void ThemeDictionaryKeysAreVisibleButThemeDictionaryNamesDoNotLeak()
    {
        const string xaml = """
            <ui:ResourceDictionary
                xmlns="using:TestApp"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:ui="using:Microsoft.UI.Xaml">
              <ui:ResourceDictionary.ThemeDictionaries>
                <ui:ResourceDictionary x:Key="Default">
                  <Child x:Key="ThemeValue" />
                </ui:ResourceDictionary>
              </ui:ResourceDictionary.ThemeDictionaries>
              <Child x:Key="Good" Text="{ui:ThemeResource ThemeValue}" />
              <Child x:Key="Bad" Text="{ui:StaticResource Default}" />
            </ui:ResourceDictionary>
            """;

        var missing = Validate(xaml)
            .Where(item => item.Code == XamlValidator.UnknownResourceKeyCode)
            .ToArray();
        Assert.Single(missing);
        Assert.Contains("Default", missing[0].Message);
    }

    [Fact]
    public void ResourceLookupIgnoresTextualOrder()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Child Text="{ui:StaticResource LaterAncestor}" />
              <Page.Resources>
                <Child x:Key="LaterAncestor" />
              </Page.Resources>
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);

        const string sameDictionary = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <Child x:Key="First" Text="{ui:StaticResource Later}" />
                <Child x:Key="Later" />
              </Page.Resources>
            </Page>
            """;
        Assert.DoesNotContain(
            Validate(sameDictionary),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void IncompleteExternalResourceCatalogReportsMissingKeysAsWarnings()
    {
        var arbitrary = ValidateWithAuthority(
            Page("""Text="{ui:StaticResource RuntimeLibraryKey}" """),
            resourceCatalogIsAuthoritative: false,
            "KnownProjectKey");
        var typo = ValidateWithAuthority(
            Page("""Text="{ui:StaticResource KnownProjectKe}" """),
            resourceCatalogIsAuthoritative: false,
            "KnownProjectKey");

        Assert.Contains(arbitrary, item =>
            item.Code == XamlValidator.UnknownResourceKeyCode && item.Severity == 2);
        Assert.Contains(typo, item =>
            item.Code == XamlValidator.UnknownResourceKeyCode && item.Severity == 2);
    }

    [Fact]
    public void IncompleteExternalResourceCatalogSuggestsScopedDocumentResource()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <Child x:Key="LocalAccentBrush" />
              </Page.Resources>
              <Child Text="{ui:StaticResource LocalAcentBrush}" />
            </Page>
            """;

        var diagnostic = Assert.Single(
            ValidateWithAuthority(xaml, resourceCatalogIsAuthoritative: false),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Contains("LocalAccentBrush", data.Suggestions);
    }

    [Fact]
    public void IncompleteExternalResourceCatalogAllowsLocalForwardReference()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Page.Resources>
                <Child Text="{ui:StaticResource Later}" />
                <Child x:Key="Later" />
              </Page.Resources>
            </Page>
            """;

        Assert.DoesNotContain(
            ValidateWithAuthority(xaml, resourceCatalogIsAuthoritative: false),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Theory]
    [InlineData("""
        <Page.Resources>
          <Child x:Key="Container">
            <Child.Resources>
              <Child x:Key="ExternalOrNestedKey" />
            </Child.Resources>
          </Child>
        </Page.Resources>
        <Child Text="{ui:StaticResource ExternalOrNestedKe}" />
        """)]
    [InlineData("""
        <Child>
          <Child.Resources>
            <Child x:Key="ExternalOrNestedKey" />
          </Child.Resources>
        </Child>
        <Child Text="{ui:StaticResource ExternalOrNestedKe}" />
        """)]
    public void IncompleteExternalResourceCatalogIgnoresNearMissInaccessibleResource(
        string content)
    {
        const string prefix = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
            """;

        Assert.Contains(
            ValidateWithAuthority(
                prefix + content + "</Page>",
                resourceCatalogIsAuthoritative: false),
            item => item.Code == XamlValidator.UnknownResourceKeyCode);
    }

    [Fact]
    public void FrameworkTemplateSubclass_StartsIndependentNameScope()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child x:Name="Shared" />
              <RenamedTemplate>
                <Child x:Name="Shared" />
              </RenamedTemplate>
            </Page>
            """;

        Assert.DoesNotContain(Validate(xaml), item => item.Code == XamlValidator.DuplicateNameCode);
    }

    [Fact]
    public void TemplateLikeNameWithoutFrameworkTemplateBase_SharesParentNameScope()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child x:Name="Shared" />
              <TemplateLookalike>
                <Child x:Name="Shared" />
              </TemplateLookalike>
            </Page>
            """;

        Assert.Contains(Validate(xaml), item => item.Code == XamlValidator.DuplicateNameCode);
    }

    [Fact]
    public void DuplicateNameValidation_IsSuppressedWhenFrameworkMetadataIsUnavailable()
    {
        const string source = """
            namespace TestApp
            {
                public class Page { }
                public class Child { }
            }
            """;
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child x:Name="Shared" />
              <Child x:Name="Shared" />
            </Page>
            """;

        Assert.DoesNotContain(
            ValidateWithSource(xaml, source),
            item => item.Code == XamlValidator.DuplicateNameCode);
    }

    [Fact]
    public void DuplicateKeyValidation_UsesSdkResourceDictionaryIdentity()
    {
        const string derived = """
            <DerivedDictionary xmlns="using:TestApp"
                               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child x:Key="Shared" />
              <Child x:Key="Shared" />
            </DerivedDictionary>
            """;
        const string lookalike = """
            <ResourceDictionary xmlns="using:TestApp"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child x:Key="Shared" />
              <Child x:Key="Shared" />
            </ResourceDictionary>
            """;

        Assert.Contains(
            Validate(derived),
            item => item.Code == XamlValidator.DuplicateKeyCode);
        Assert.DoesNotContain(
            Validate(lookalike),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void DuplicateKeyValidationSupportsAlternateXamlPrefix()
    {
        const string xaml = """
            <DerivedDictionary xmlns="using:TestApp"
                               xmlns:lang="http://schemas.microsoft.com/winfx/2006/xaml">
              <Child lang:Key="Shared" />
              <Child lang:Key="Shared" />
            </DerivedDictionary>
            """;

        Assert.Contains(
            Validate(xaml),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void DuplicateThemeDictionaryKeysAreReportedInParentScope()
    {
        const string xaml = """
            <DerivedDictionary xmlns="using:TestApp"
                               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                               xmlns:ui="using:Microsoft.UI.Xaml">
              <ui:ResourceDictionary.ThemeDictionaries>
                <ui:ResourceDictionary x:Key="Dark" />
                <ui:ResourceDictionary x:Key="Dark" />
              </ui:ResourceDictionary.ThemeDictionaries>
            </DerivedDictionary>
            """;

        Assert.Contains(
            Validate(xaml),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void ThemeDictionaryKeysDoNotCollideWithOrdinaryResourceKeys()
    {
        const string xaml = """
            <DerivedDictionary xmlns="using:TestApp"
                               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                               xmlns:ui="using:Microsoft.UI.Xaml">
              <Child x:Key="Dark" />
              <ui:ResourceDictionary.ThemeDictionaries>
                <ui:ResourceDictionary x:Key="Dark" />
              </ui:ResourceDictionary.ThemeDictionaries>
            </DerivedDictionary>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void DuplicateImplicitTypeKeysUseExpandedNamespaceIdentity()
    {
        const string xaml = """
            <DerivedDictionary xmlns="using:TestApp"
                               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                               xmlns:lang="http://schemas.microsoft.com/winfx/2006/xaml"
                               xmlns:first="using:TestApp"
                               xmlns:second="using:TestApp">
              <Child x:Key="{x:Type first:Child}" />
              <Child lang:Key="{lang:Type second:Child}" />
            </DerivedDictionary>
            """;

        Assert.Contains(
            Validate(xaml),
            item => item.Code == XamlValidator.DuplicateKeyCode);
    }

    [Fact]
    public void CustomTypeMarkupExtensionIsNotTreatedAsXType()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:custom="using:TestApp">
              <Page.Resources>
                <Style TargetType="{custom:Type StyledControl}">
                  <Setter Property="Missing" />
                </Style>
              </Page.Resources>
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            item => item.Code == XamlValidator.InvalidSetterPropertyCode);
    }

    [Fact]
    public void ResourceDictionaryPropertyElement_AcceptsKeyedResourceValues()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="using:TestApp"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:Media="using:Microsoft.UI.Xaml.Media">
              <local:Page.Resources>
                <Media:SolidColorBrush x:Key="Primary" />
                <Media:SolidColorBrush x:Key="Secondary" />
                <Media:SolidColorBrush x:Key="Primary" />
              </local:Page.Resources>
            </Page>
            """;

        var diagnostics = Validate(xaml);

        Assert.Single(diagnostics);
        Assert.Equal(XamlValidator.DuplicateKeyCode, diagnostics[0].Code);
    }

    [Fact]
    public void InstancePropertyElementMustBelongToEnclosingType()
    {
        const string xaml = """
            <Page xmlns="using:TestApp">
              <Grid>
                <Child.Text>invalid owner</Child.Text>
              </Grid>
            </Page>
            """;

        Assert.Contains(
            Validate(xaml),
            item => item.Code == XamlValidator.UnknownPropertyElementCode &&
                item.Message.Contains("enclosing type 'Grid'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Valid_Name9", false)]
    [InlineData("9invalid", true)]
    [InlineData("has-dash", true)]
    [InlineData("Cafe\u0301", false)]
    [InlineData("a\u2163", false)]
    public void XamlName_UsesIdentifierGrammar(string name, bool invalid)
    {
        var diagnostics = Validate(Page($$"""x:Name="{{name}}" """));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.InvalidNameCode));
    }

    [Fact]
    public void FrameworkElementName_UsesIdentifierGrammar()
    {
        var diagnostics = Validate(Page("""Name="1Bad" """));

        Assert.Single(diagnostics, d => d.Code == XamlValidator.InvalidNameCode);
    }

    [Theory]
    [InlineData("OnClick", false)]
    [InlineData("OnBaseClick", false)]
    [InlineData("Missing", true)]
    public void PlainEventHandler_RequiresMethodInResolvedClassChain(string handler, bool missing)
    {
        var diagnostics = Validate(Page($$"""Clicked="{{handler}}" """));

        Assert.Equal(missing, diagnostics.Any(d => d.Code == XamlValidator.MissingEventHandlerCode));
    }

    [Fact]
    public void PlainEventHandler_IsSilentWithoutResolvedXClass()
    {
        const string xaml = """<Page xmlns="using:TestApp" Clicked="Missing" />""";

        Assert.DoesNotContain(Validate(xaml), d => d.Code == XamlValidator.MissingEventHandlerCode);
    }

    [Fact]
    public void ScalarContent_RejectsOnlyTheSecondObject()
    {
        const string xaml = """
            <ContentHost xmlns="using:TestApp">
              <Child />
              <Child />
            </ContentHost>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.MultipleScalarChildrenCode);
    }

    [Fact]
    public void ScalarContent_IgnoresNamespaceQualifiedPropertyElements()
    {
        const string xaml = """
            <toolkit:SettingsExpander
                xmlns="using:TestApp"
                xmlns:toolkit="using:TestApp">
              <Child />
              <toolkit:SettingsExpander.ItemsHeader>
                <Child />
              </toolkit:SettingsExpander.ItemsHeader>
              <toolkit:SettingsExpander.ItemTemplate>
                <DataTemplate />
              </toolkit:SettingsExpander.ItemTemplate>
            </toolkit:SettingsExpander>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            d => d.Code == XamlValidator.MultipleScalarChildrenCode);
    }

    [Fact]
    public void SetterProperty_IsCheckedAgainstResolvedStyleTarget()
    {
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:local="using:TestApp"
                   TargetType="local:StyledControl">
              <Setter Property="Text" />
              <Setter Property="Missing" />
            </Style>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.InvalidSetterPropertyCode);
    }

    [Fact]
    public void SetterAttachedProperty_IsCheckedAgainstResolvedOwner()
    {
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:local="using:TestApp"
                   TargetType="local:StyledControl">
              <Setter Property="local:Grid.Rwo" />
            </Style>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.InvalidSetterPropertyCode);
    }

    [Fact]
    public void SetterAttachedProperty_ReportsUnknownOwnerWithSuggestion()
    {
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:local="using:TestApp"
                   TargetType="local:StyledControl">
              <Setter Property="local:Gri.Row" />
            </Style>
            """;

        var diagnostic = Assert.Single(
            Validate(xaml),
            item => item.Code == XamlValidator.InvalidSetterPropertyCode);
        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("Gri", data.Bad);
        Assert.Contains("Grid", data.Suggestions);
    }

    [Fact]
    public void DataTemplate_ResetsInheritedBindRootAndRequiresDataType()
    {
        const string missing = """
            <Page xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  x:Class="TestApp.Page">
              <ui:DataTemplate><Child Text="{x:Bind Width}" /></ui:DataTemplate>
            </Page>
            """;
        const string typed = """
            <Page xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:local="using:TestApp" x:Class="TestApp.Page">
              <ui:DataTemplate x:DataType="local:Child"><Child Text="{x:Bind Name}" /></ui:DataTemplate>
            </Page>
            """;

        var missingDiagnostics = Validate(missing);
        Assert.Contains(missingDiagnostics, d => d.Code == XamlValidator.DataTemplateDataTypeRequiredCode);
        Assert.DoesNotContain(missingDiagnostics, d => d.Code == XamlValidator.UnknownBindMemberCode);
        Assert.DoesNotContain(Validate(typed), d => d.Code == XamlValidator.DataTemplateDataTypeRequiredCode);
    }

    [Theory]
    [InlineData("Secret")]
    [InlineData("PrivateGetter")]
    public void DataTemplate_RejectsInaccessibleDataTypeMembers(string path)
    {
        const string template = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:local="using:TestApp"
                  x:Class="TestApp.Page">
              <ui:DataTemplate x:DataType="local:Child">
                <Child Text="{x:Bind PATH}" />
              </ui:DataTemplate>
            </Page>
            """;

        Assert.Contains(
            Validate(template.Replace("PATH", path)),
            diagnostic => diagnostic.Code == XamlValidator.InaccessibleBindMemberCode);
    }

    [Fact]
    public void BindPath_RejectsProtectedMemberThroughBaseTypedReceiver()
    {
        Assert.Contains(
            Validate(Page("""Text="{x:Bind OtherBase.ProtectedText}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InaccessibleBindMemberCode);
    }

    [Fact]
    public void DataTemplateMissingDataType_CarriesProvenItemsSourceItemType()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <ItemsHost ItemsSource="{x:Bind Children}">
                <ItemsHost.ItemTemplate>
                  <ui:DataTemplate>
                    <Child Text="{x:Bind Name}" />
                  </ui:DataTemplate>
                </ItemsHost.ItemTemplate>
              </ItemsHost>
            </Page>
            """;

        var diagnostic = Assert.Single(
            Validate(xaml), d => d.Code == XamlValidator.DataTemplateDataTypeRequiredCode);
        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("using:TestApp", data.Bad);
        Assert.Equal(["Child"], data.Suggestions);
    }

    [Fact]
    public void DataTemplateMissingDataType_DoesNotGuessFromClassicBinding()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <ItemsHost ItemsSource="{ui:Binding Path=Children}">
                <ItemsHost.ItemTemplate>
                  <ui:DataTemplate>
                    <Child Text="{x:Bind Name}" />
                  </ui:DataTemplate>
                </ItemsHost.ItemTemplate>
              </ItemsHost>
            </Page>
            """;

        var diagnostic = Assert.Single(
            Validate(xaml), d => d.Code == XamlValidator.DataTemplateDataTypeRequiredCode);
        Assert.Null(diagnostic.Data);
    }

    [Fact]
    public void DuplicateAttributes_ReportSecondExpandedName()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:y="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Name="First" y:Name="Second" />
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.DuplicateAttributeCode);
    }

    [Fact]
    public void CollectionPropertyElement_RejectsWrongResolvedChildType()
    {
        const string xaml = """
            <Grid xmlns="using:TestApp">
              <Grid.RowDefinitions>
                <RowDefinition />
                <Child />
              </Grid.RowDefinitions>
            </Grid>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.InvalidPropertyElementChildCode);
    }

    [Fact]
    public void ObservableCollectionPropertyElement_AcceptsItsItemType()
    {
        const string xaml = """
            <SampleRow xmlns="using:TestApp">
              <SampleRow.SampleCards>
                <RowSample />
              </SampleRow.SampleCards>
            </SampleRow>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.InvalidPropertyElementChildCode);
    }

    [Fact]
    public void CollectionPropertyElement_AcceptsExplicitCollectionWrapper()
    {
        const string xaml = """
            <Grid xmlns="using:TestApp">
              <Grid.ChildrenTransitions>
                <TransitionCollection>
                  <RepositionThemeTransition />
                </TransitionCollection>
              </Grid.ChildrenTransitions>
            </Grid>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.InvalidPropertyElementChildCode);
    }

    [Fact]
    public void SelfOwnerDottedAttribute_ResolvesOrdinaryProperty()
    {
        const string xaml = """
            <Grid xmlns="using:TestApp" Grid.ColumnDefinitions="*,*" />
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownAttachedPropertyCode);
    }

    [Fact]
    public void UnknownNuGetAttachedPropertyOwner_IsReportedInKnownNamespace()
    {
        const string xaml = """
            <Button xmlns="using:TestApp"
                    xmlns:ui="using:CommunityToolkit.WinUI"
                    ui:NoSuchExtension.Value="1" />
            """;
        const string source = Types + """

            namespace CommunityToolkit.WinUI
            {
                public static class FrameworkElementExtensions
                {
                    public static int GetValue(object element) => 0;
                    public static void SetValue(object element, int value) { }
                }
            }
            """;

        Assert.Contains(
            ValidateWithSource(xaml, source),
            diagnostic => diagnostic.Code == XamlValidator.UnknownTypeCode &&
                diagnostic.Message.Contains("NoSuchExtension", StringComparison.Ordinal));
    }

    [Fact]
    public void DictionaryPropertyElement_AcceptsKeyedValueObjects()
    {
        const string xaml = """
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Default" />
              </ResourceDictionary.ThemeDictionaries>
            </ResourceDictionary>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.InvalidPropertyElementChildCode);
    }

    [Fact]
    public void StaticResourceObjectElement_IsACompilerIntrinsic()
    {
        const string xaml = """
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <StaticResource
                  x:Key="RailNavigationIconForegroundBrush"
                  ResourceKey="ControlAAFillColorDefaultBrush" />
            </ResourceDictionary>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownTypeCode);
    }

    [Fact]
    public void UnqualifiedProjectControlInAnotherNamespace_IsAnError()
    {
        const string xaml = """
            <Page xmlns="using:TestApp">
              <CustomButton />
            </Page>
            """;

        var diagnostic = Assert.Single(
            Validate(xaml),
            item => item.Code == XamlValidator.UnknownTypeCode);

        Assert.Equal(1, diagnostic.Severity);
    }

    [Fact]
    public void PresentationNamespaceColor_ResolvesAsResourceElement()
    {
        const string xaml = """
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Color x:Key="AccentColor">#ee9bbf</Color>
            </ResourceDictionary>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownTypeCode);
    }

    [Fact]
    public void XClass_MustBeAssignableToResolvedRoot()
    {
        const string valid = """
            <BaseControl xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         x:Class="TestApp.GoodRoot" />
            """;
        const string invalid = """
            <BaseControl xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         x:Class="TestApp.WrongRoot" />
            """;

        Assert.DoesNotContain(Validate(valid), d => d.Code == XamlValidator.InvalidRootClassCode);
        Assert.Contains(Validate(invalid), d => d.Code == XamlValidator.InvalidRootClassCode);
    }

    [Fact]
    public void XClass_MustResolveInProjectCompilation()
    {
        const string xaml = """
            <BaseControl xmlns="using:TestApp"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         x:Class="TestApp.MissingPage" />
            """;

        Assert.Contains(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownRootClassCode);
    }

    [Fact]
    public void ClassicBinding_InUntypedDataTemplate_ReportsWmc1510OnlyWhenBindingDiagnosticsAreEnabled()
    {
        const string xaml = """
            <ui:DataTemplate xmlns="using:TestApp"
                             xmlns:ui="using:Microsoft.UI.Xaml">
              <Page Text="{ui:Binding Name}" />
            </ui:DataTemplate>
            """;
        const string typed = """
            <ui:DataTemplate xmlns="using:TestApp"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:ui="using:Microsoft.UI.Xaml"
                             x:DataType="Child">
              <Page Text="{ui:Binding Name}" />
            </ui:DataTemplate>
            """;

        var diagnostic = Assert.Single(
            ValidateWithBindingDiagnostics(xaml),
            item => item.Code == XamlValidator.BindingDataTypeRecommendedCode);
        Assert.Contains("Native AOT", diagnostic.Message);
        Assert.DoesNotContain("cannot be compiled", diagnostic.Message);
        Assert.DoesNotContain(
            ValidateWithBindingDiagnostics(typed),
            diagnostic => diagnostic.Code == XamlValidator.BindingDataTypeRecommendedCode);
        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.BindingDataTypeRecommendedCode);
    }

    [Theory]
    [InlineData("""Visibility="collapsed" """)]
    [InlineData("""Visibility=" VISIBLE " """)]
    [InlineData("""Text="{x:Bind Child.Name, Mode=oneway}" """)]
    [InlineData("""Text="{ui:Binding Name, Mode=oneway}" """)]
    public void EnumValues_AreCaseInsensitive(string attribute)
    {
        var diagnostics = Validate(Page(attribute));

        Assert.DoesNotContain(diagnostics, d => d.Code is
            XamlValidator.InvalidAttributeValueCode or
            XamlValidator.InvalidBindModeCode or
            XamlValidator.InvalidBindingValueCode);
    }

    [Fact]
    public void CaseVariantTwoWayMode_StillReportsReadOnlySource()
    {
        var diagnostics = Validate(Page("""Text="{x:Bind Child.Name, Mode=twoway}" """));

        Assert.Contains(diagnostics, d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
    }

    [Theory]
    [InlineData("Child.ToString()")]
    [InlineData("Child.Equals(Child)")]
    [InlineData("Child.GetHashCode()")]
    [InlineData("OtherBase.ToString()")]
    [InlineData("Child.FormatOnly.ToString()")]
    [InlineData("Child.EqualsOverload.Equals(Child.Name)")]
    [InlineData("Child.Name.GetType()")]
    public void BindFunction_AcceptsInheritedObjectMethods(string path)
    {
        var diagnostics = Validate(Page($$"""Text="{x:Bind {{path}}}" """));

        Assert.DoesNotContain(diagnostics, d => d.Code is
            XamlValidator.InvalidBindFunctionCode or
            XamlValidator.UnknownBindMemberCode);
    }

    [Theory]
    [InlineData("Child.MemberwiseClone()")]
    [InlineData("Child.Resource.ToString()")]
    public void BindFunction_StillRejectsUnreachableObjectMethods(string path)
    {
        var diagnostics = Validate(Page($$"""Text="{x:Bind {{path}}}" """));

        Assert.Contains(diagnostics, d => d.Code == XamlValidator.InvalidBindFunctionCode);
    }

    [Theory]
    [InlineData("Child.Tuple.Item1", false)]
    [InlineData("Child.Tuple.Item2", false)]
    [InlineData("Child.Tuple.Item3", true)]
    [InlineData("Child.Tuple.Count", true)]
    [InlineData("Child.Tuple.Label", true)]
    [InlineData("Child.WideTuple.Item7", false)]
    [InlineData("Child.WideTuple.Item8", true)]
    [InlineData("Child.WideTuple.Rest.Item1", false)]
    [InlineData("Child.DefaultNamedTuple.Item1", false)]
    public void BindPath_ResolvesValueTupleElements(string path, bool invalid)
    {
        var diagnostics = Validate(Page($$"""Text="{x:Bind {{path}}}" """));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.UnknownBindMemberCode));
    }

    [Theory]
    [InlineData("Child.Tuple.Label", "Item2")]
    [InlineData("Child.WideNamedTuple.H", "Rest.Item1")]
    public void BindPath_NamedTupleElementPointsAtPhysicalField(string path, string expected)
    {
        var diagnostic = Assert.Single(
            Validate(Page($$"""Text="{x:Bind {{path}}}" """)),
            d => d.Code == XamlValidator.UnknownBindMemberCode);

        Assert.Contains($"Use '{expected}'", diagnostic.Message);
        var data = Assert.IsType<Lsp.DiagnosticData>(diagnostic.Data);
        Assert.Equal(new[] { expected }, data.Suggestions);
    }

    [Fact]
    public void BindPath_AcceptsWideTupleRestPath()
    {
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Child.WideNamedTuple.Rest.Item1}" """)),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
    }

    [Theory]
    [InlineData("ToString()", false)]
    [InlineData("GetHashCode()", false)]
    [InlineData("ToString", true)]
    public void BindPath_RootObjectMethodCallsMatchCompiler(string path, bool invalid)
    {
        var template = $$"""
            <Page xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:local="using:TestApp" x:Class="TestApp.Page">
              <ui:DataTemplate x:DataType="local:Child"><Child Text="{x:Bind {{path}}}" /></ui:DataTemplate>
            </Page>
            """;

        foreach (var xaml in new[] { template, Page($$"""Text="{x:Bind {{path}}}" """) })
        {
            var flagged = Validate(xaml).Any(d => d.Code is
                XamlValidator.UnknownBindMemberCode or XamlValidator.InvalidBindFunctionCode);
            Assert.Equal(invalid, flagged);
        }
    }

    [Theory]
    [InlineData("OneWay", false)]
    [InlineData("NotAMode", true)]
    public void BindMode_UsesSdkEnumMetadata(string mode, bool invalid)
    {
        var diagnostics = Validate(Page($$"""Text="{x:Bind Text, Mode={{mode}}}" """));

        Assert.Equal(invalid, diagnostics.Any(d => d.Code == XamlValidator.InvalidBindModeCode));
    }

    [Fact]
    public void NamedElementBindPath_UsesParsedElementType()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child x:Name="Target" Text="{x:Bind Target.Text}" />
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownBindMemberCode);

        var invalid = xaml.Replace("Target.Text", "Target.Missing");
        Assert.Contains(
            Validate(invalid),
            diagnostic => diagnostic.Code == XamlValidator.UnknownBindMemberCode &&
                diagnostic.Message.Contains("'Missing'"));
    }

    [Fact]
    public void ClassicBinding_ValidatesNamedArgumentsAndEnumValues()
    {
        var unknown = Validate(Page("""Text="{ui:Binding Pathh=Name}" """));
        var invalidMode = Validate(Page("""Text="{ui:Binding Path=Name, Mode=Sideways}" """));
        var invalidRelativeSource = Validate(Page(
            """Text="{ui:Binding Path=Name, RelativeSource={ui:RelativeSource Mode=Elsewhere}}" """));

        Assert.Single(unknown, d => d.Code == XamlValidator.UnknownBindingArgumentCode);
        Assert.Single(invalidMode, d => d.Code == XamlValidator.InvalidBindingValueCode);
        Assert.Single(invalidRelativeSource, d => d.Code == XamlValidator.InvalidRelativeSourceCode);
    }

    [Theory]
    [InlineData("""Text="{x:Bind Mode=OneTime}" """)]
    [InlineData("""Text="{x:Bind Mode = OneTime}" """)]
    [InlineData("""Text="{ui:Binding Mode=OneTime}" """)]
    [InlineData("""Text="{ui:Binding Mode = OneTime}" """)]
    public void BindingNamedArgumentsAllowWhitespace(string attribute)
    {
        Assert.DoesNotContain(
            Validate(Page(attribute)),
            diagnostic => diagnostic.Code is
                XamlValidator.InvalidBindModeCode or
                XamlValidator.InvalidBindingValueCode or
                XamlValidator.UnknownBindingArgumentCode);
    }

    // Regression #351: a classic Binding ElementName inside a template resolves through outer namescopes.
    [Fact]
    public void BindingElementName_InTemplateResolvesOuterNameScope()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:ui="using:Microsoft.UI.Xaml"
                  x:Class="TestApp.Page">
              <Child x:Name="Outside" />
              <ItemsHost>
                <ItemsHost.ItemTemplate>
                  <ui:DataTemplate x:DataType="Child">
                    <Child Text="{ui:Binding ElementName=Outside, Path=Text}" />
                    <Child Text="{ui:Binding ElementName=Missing, Path=Text}" />
                  </ui:DataTemplate>
                </ItemsHost.ItemTemplate>
              </ItemsHost>
            </Page>
            """;

        var diagnostic = Assert.Single(Validate(xaml),
            d => d.Code == XamlValidator.UnknownBindingElementNameCode);
        Assert.Contains("'Missing'", diagnostic.Message);
    }

    // Regression #352: string x:Bind sources are converted by XamlBindingHelper.ConvertValue.
    [Theory]
    [InlineData("Foreground")]
    [InlineData("Width")]
    [InlineData("Margin")]
    [InlineData("Visibility")]
    [InlineData("IsEnabled")]
    [InlineData("CornerRadius")]
    public void BindAssignment_AcceptsStringSourceForConvertibleTargets(string target)
    {
        Assert.DoesNotContain(
            Validate(Page($$"""{{target}}="{x:Bind Text}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Theory]
    [InlineData("IsEnabled", "Code")]
    [InlineData("Foreground", "Color")]
    [InlineData("Command", "Text")]
    [InlineData("ItemTemplate", "Text")]
    public void BindAssignment_StillReportsIncompatibleNonStringSources(string target, string source)
    {
        Assert.Single(
            Validate(Page($$"""{{target}}="{x:Bind {{source}}}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindingElementName_SeesNamesInsideItsControlTemplate()
    {
        const string xaml = """
            <controls:ControlTemplate xmlns="using:TestApp"
                                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                      xmlns:ui="using:Microsoft.UI.Xaml"
                                      xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                      TargetType="StyledControl">
              <Child x:Name="RootGrid" />
              <Child Text="{ui:Binding ElementName=RootGrid, Path=Text}" />
            </controls:ControlTemplate>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            d => d.Code == XamlValidator.UnknownBindingElementNameCode);
    }

    [Fact]
    public void TemplateBinding_ValidatesAgainstTemplateTargetType()
    {
        const string xaml = """
            <controls:ControlTemplate xmlns="using:TestApp"
                                xmlns:ui="using:Microsoft.UI.Xaml"
                                xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                TargetType="StyledControl">
              <Child Text="{ui:TemplateBinding Missing}" />
            </controls:ControlTemplate>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.InvalidTemplateBindingCode);
    }

    [Fact]
    public void TemplateBinding_AcceptsAttachedPropertyPaths()
    {
        const string xaml = """
            <controls:ControlTemplate xmlns="using:TestApp"
                                      xmlns:ui="using:Microsoft.UI.Xaml"
                                      xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                      TargetType="StyledControl">
              <Child Text="{ui:TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}" />
            </controls:ControlTemplate>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            d => d.Code == XamlValidator.InvalidTemplateBindingCode);
    }

    [Fact]
    public void TemplateBinding_AcceptsReadableGetOnlyCollection()
    {
        const string xaml = """
            <controls:ControlTemplate xmlns="using:TestApp"
                                      xmlns:ui="using:Microsoft.UI.Xaml"
                                      xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                      TargetType="StyledControl">
              <ItemsHost ItemsSource="{ui:TemplateBinding Items}" />
            </controls:ControlTemplate>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            d => d.Code == XamlValidator.InvalidTemplateBindingCode);
    }

    [Theory]
    [InlineData("WriteOnly")]
    [InlineData("local:Grid.Missing")]
    [InlineData("missing:Grid.Row")]
    public void TemplateBinding_RejectsUnreadableOrUnknownPaths(string path)
    {
        var xaml = $$"""
            <controls:ControlTemplate xmlns="using:TestApp"
                                      xmlns:local="using:TestApp"
                                      xmlns:ui="using:Microsoft.UI.Xaml"
                                      xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                      TargetType="StyledControl">
              <Child Text="{ui:TemplateBinding {{path}}}" />
            </controls:ControlTemplate>
            """;

        Assert.Single(
            Validate(xaml),
            d => d.Code == XamlValidator.InvalidTemplateBindingCode);
    }

    [Theory]
    [InlineData("WriteOnlyAttached.Value")]
    [InlineData("NarrowAttached.Value")]
    public void TemplateBinding_RejectsUnreadableOrInapplicableAttachedProperties(string path)
    {
        var xaml = $$"""
            <controls:ControlTemplate xmlns="using:TestApp"
                                      xmlns:ui="using:Microsoft.UI.Xaml"
                                      xmlns:controls="using:Microsoft.UI.Xaml.Controls"
                                      TargetType="StyledControl">
              <Child Text="{ui:TemplateBinding {{path}}}" />
            </controls:ControlTemplate>
            """;

        Assert.Single(
            Validate(xaml),
            d => d.Code == XamlValidator.InvalidTemplateBindingCode);
    }

    [Fact]
    public void MissingKnownDataType_IsReportedOnce()
    {
        const string xaml = """
            <ui:DataTemplate xmlns="using:TestApp"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:ui="using:Microsoft.UI.Xaml"
                             x:DataType="MissingChild">
              <Child Text="{x:Bind Name}" />
            </ui:DataTemplate>
            """;

        Assert.Single(Validate(xaml), d => d.Code == XamlValidator.UnknownDataTypeCode);
    }

    [Fact]
    public void XBind_ValidatesResultAssignmentAccessibilityAndStaticPaths()
    {
        Assert.DoesNotContain(
            Validate(Page("""Visibility="{x:Bind IsEnabled}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Text}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind SecretText}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
        foreach (var inheritedPath in new[]
                 {
                     "ProtectedText",
                     "InternalText",
                     "PrivateProtectedText",
                 })
        {
            Assert.DoesNotContain(
                Validate(Page($$"""Text="{x:Bind {{inheritedPath}}}" """)),
                d => d.Code is XamlValidator.UnknownBindMemberCode or
                    XamlValidator.InaccessibleBindMemberCode);
        }
        Assert.DoesNotContain(
            Validate(Page("""Code="{x:Bind Letter}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Code}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.Single(
            Validate(Page("""Width="{x:Bind Child}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Width="{x:Bind Child, Converter={StaticResource Converter}}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.Single(
            Validate(Page("""Text="{x:Bind Child.Secret}" """)),
            d => d.Code == XamlValidator.InaccessibleBindMemberCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Child.InternalText}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
        Assert.Single(
            Validate(Page("""Width="{x:Bind local:BindStatics.Flag}" """)),
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Visibility="{x:Bind local:BindStatics.InternalFlag}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Child.InternalText}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Children[0].Name}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Format(Text)}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Format(Text, Text)}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Format(Child.Name)}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Format((Text))}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Formatter.Format(Child)}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind local:BindStatics.Children[0].Name.ToString()}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or
                XamlValidator.InvalidBindFunctionCode);
        Assert.Contains(
            Validate(Page("""Text="{x:Bind local:BindStatics.Format()}" """)),
            d => d.Code == XamlValidator.InvalidBindFunctionCode);
        Assert.Contains(
            Validate(Page("""Text="{x:Bind local:BindStatics.PrivateGetter}" """)),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
        var missingNegated = Validate(Page("""Text="{x:Bind DefinitelyMissingNegated}" """));
        Assert.Single(
            missingNegated,
            d => d.Code == XamlValidator.UnknownBindMemberCode);
        Assert.DoesNotContain(
            missingNegated,
            d => d.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_UsesNullableAndUserDefinedConversions()
    {
        Assert.Contains(
            Validate(Page("""Width="{x:Bind OptionalWidth}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""OptionalWidthTarget="{x:Bind Width}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Width="{x:Bind ConvertibleWidth}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Theory]
    [InlineData("Image", "ImagePath")]
    [InlineData("Image", "OptionalImagePath")]
    [InlineData("LegacyImage", "ImagePath")]
    [InlineData("Uri", "ImagePath")]
    [InlineData("OptionalUri", "ImagePath")]
    public void BindAssignment_AcceptsBuiltInStringXamlConversions(
        string targetProperty,
        string sourceProperty)
    {
        Assert.DoesNotContain(
            Validate(Page($$"""{{targetProperty}}="{x:Bind {{sourceProperty}}}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_AcceptsDocumentedToStringAndBooleanToVisibilityConversions()
    {
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind Code}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
            Validate(Page("""Visibility="{x:Bind IsEnabled}" """)),
            diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_RestrictsBooleanToVisibilityConversionToPropertyPaths()
    {
       var invalidFunction = Assert.Single(
           Validate(Page("""Visibility="{x:Bind NegateReady()}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
       Assert.Contains(
           "The built-in Boolean-to-Visibility conversion applies only to property-path x:Bind expressions.",
           invalidFunction.Message);
       Assert.DoesNotContain(
           Validate(Page("""Visibility="{x:Bind ReadyVisibility()}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
       Assert.DoesNotContain(
           Validate(Page("""Text="{x:Bind CalculateCount()}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_ValidatesStaticDottedAndArgumentTakingFunctions()
    {
       foreach (var path in new[]
                {
                    "NegateArg(IsEnabled)",
                    "Formatter.IsReady(Child)",
                    "local:BindStatics.Negate(IsEnabled)",
                })
       {
           Assert.Single(
               Validate(Page($$"""Visibility="{x:Bind {{path}}}" """)),
               diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
       }

       foreach (var path in new[]
                {
                    "Formatter.ToVisibility(Child)",
                    "local:BindStatics.ToVisibility(IsEnabled)",
                })
       {
           Assert.DoesNotContain(
               Validate(Page($$"""Visibility="{x:Bind {{path}}}" """)),
               diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
       }
    }

    [Fact]
    public void BindAssignment_UsesArgumentTypesToSelectFunctionOverloads()
    {
       Assert.Single(
           Validate(Page("""Visibility="{x:Bind Select(Text)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
       Assert.DoesNotContain(
           Validate(Page("""Visibility="{x:Bind Select(Child)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_UsesLiteralTypesToSelectFunctionOverloads()
    {
        Assert.Single(
           Validate(Page("""Visibility="{x:Bind SelectLiteral('ready')}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
           Validate(Page("""Visibility="{x:Bind SelectLiteral(true)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.Single(
           Validate(Page("""Visibility="{x:Bind SelectNumber(1)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
           Validate(Page("""Visibility="{x:Bind SelectNumber(1.5)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_PrefersNormalAndNonOptionalOverloads()
    {
        Assert.Single(
           Validate(Page("""Visibility="{x:Bind Rank(Text)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.Single(
           Validate(Page("""Visibility="{x:Bind Spread(Text)}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_DoesNotMisclassifyCastPathsAsFunctions()
    {
        Assert.Single(
           Validate(Page("""Width="{x:Bind (local:Child)Formatter}" """)),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_ValidatesNamedElementFunctionReceivers()
    {
        const string xaml = """
           <Page xmlns="using:TestApp"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 x:Class="TestApp.Page">
             <Child x:Name="Target" />
             <Child Visibility="{x:Bind Target.IsReady()}" />
           </Page>
           """;

        Assert.Single(
           Validate(xaml),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
    }

    [Fact]
    public void BindAssignment_ValidatesNestedNamedElementFunctionReceiversAndArguments()
    {
        const string xaml = """
           <Page xmlns="using:TestApp"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 x:Class="TestApp.Page">
             <Child x:Name="Target" />
             <Child Visibility="{x:Bind Target.Formatter.IsReady(Child)}"
                    Text="{x:Bind Format(Target.Text)}" />
           </Page>
           """;

        Assert.Single(
           Validate(xaml),
           diagnostic => diagnostic.Code == XamlValidator.InvalidBindAssignmentCode);
        Assert.DoesNotContain(
           Validate(xaml),
           diagnostic => diagnostic.Code == XamlValidator.UnknownBindMemberCode);
    }

    [Theory]
    [InlineData("!IsEnabled")]
    [InlineData("!NegateReady()")]
    [InlineData("!NegateArg(IsEnabled)")]
    [InlineData("!Child.IsReady()")]
    [InlineData("!local:BindStatics.Negate(IsEnabled)")]
    public void BindExpression_RejectsUnsupportedNegation(string path)
    {
        var diagnostic = Assert.Single(
           Validate(Page($$"""Text="{x:Bind {{path}}}" """)),
           candidate => candidate.Code == XamlValidator.InvalidBindSyntaxCode);

        Assert.Contains("not supported", diagnostic.Message);
    }

    [Fact]
    public void BindExpression_AllowsExclamationMarkInsideStringLiteral()
    {
        Assert.DoesNotContain(
           Validate(Page("""Text="{x:Bind Literal('Hello!')}" """)),
           candidate => candidate.Code == XamlValidator.InvalidBindSyntaxCode);
    }

    [Fact]
    public void BindFunction_ReportsWhenArgumentTypesMatchNoOverload()
    {
        var diagnostic = Assert.Single(
           Validate(Page("""Text="{x:Bind SelectNumber(Child)}" """)),
           candidate => candidate.Code == XamlValidator.InvalidBindFunctionCode);

        Assert.Contains("'Child'", diagnostic.Message);
        Assert.Contains("argument type", diagnostic.Message);
    }

    [Fact]
    public void BindPath_AcceptsPrivateMembersOnTheGeneratedPagePartialClass()
    {
        Assert.DoesNotContain(
            Validate(Page("""Text="{x:Bind SecretText}" """)),
            diagnostic => diagnostic.Code is
                XamlValidator.UnknownBindMemberCode or
                XamlValidator.InaccessibleBindMemberCode);
    }

    [Fact]
    public void EventHandler_RequiresCompatibleDelegateSignature()
    {
        Assert.DoesNotContain(
            Validate(Page("""ValueChanged="OnValueChanged" """)),
            d => d.Code is XamlValidator.MissingEventHandlerCode or
                XamlValidator.IncompatibleEventHandlerCode);
        Assert.Single(
            Validate(Page("""ValueChanged="BadValueChanged" """)),
            d => d.Code == XamlValidator.IncompatibleEventHandlerCode);
        Assert.Single(
            Validate(Page("""ValueChanged="WrongReturn" """)),
            d => d.Code == XamlValidator.IncompatibleEventHandlerCode);
        Assert.Single(
            Validate(Page("""Clicked="PrivateBaseClick" """)),
            d => d.Code == XamlValidator.MissingEventHandlerCode);
        Assert.DoesNotContain(
            Validate(Page("""ValueChanged="GenericValueChanged" Page.ValueChanged="GenericValueChanged" """)),
            d => d.Code == XamlValidator.IncompatibleEventHandlerCode);
    }

    [Theory]
    [InlineData("Formatter. Format(Child)")]
    [InlineData("Formatter .Format(Child)")]
    [InlineData("local:BindStatics.Children [0].Name")]
    [InlineData("local:BindStatics. Children[0].Name")]
    public void BindPath_IgnoresWhitespaceAroundSteps(string path)
    {
        Assert.DoesNotContain(
            Validate(Page($$"""Text="{x:Bind {{path}}}" """)),
            d => d.Code is XamlValidator.UnknownBindMemberCode or XamlValidator.InvalidBindFunctionCode);
    }

    [Fact]
    public void UnknownLocalNamespace_IsWarned()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:empty="using:TestApp.Open_Source_Models.Image_Models.SINet"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child />
            </Page>
            """;

        var diagnostic = Assert.Single(
            ValidateWithSource(
                xaml,
                Types + """

                    namespace TestApp.OpenSourceModels.SINet
                    {
                        public class Sample { }
                    }
                    """),
            diagnostic => diagnostic.Code == XamlValidator.UnknownNamespaceDeclarationCode);
        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("using:TestApp.Open_Source_Models.Image_Models.SINet", data.Bad);
        Assert.Contains("using:TestApp.OpenSourceModels.SINet", data.Suggestions);
    }

    [Fact]
    public void UnknownLocalNamespace_WithAmbiguousStructuralMatches_DoesNotGuess()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:local="using:TestApp.Open_Source_Models.Image_Models.SINet"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child />
            </Page>
            """;

        var diagnostic = Assert.Single(
            ValidateWithSource(
                xaml,
                Types + """

                    namespace TestApp.OpenSourceModels.AAAAAAAAAAAAAAAAAAAA.SINet
                    {
                        public class First { }
                    }
                    namespace TestApp.OpenSourceModels.BBBBBBBBBBBBBBBBBBBB.SINet
                    {
                        public class Second { }
                    }
                    """),
            candidate => candidate.Code == XamlValidator.UnknownNamespaceDeclarationCode);

        Assert.Null(diagnostic.Data);
    }

    [Fact]
    public void UnknownLocalNamespace_WithDifferentSemanticBranch_DoesNotGuess()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:local="using:Company.Product.FeatureAlpha.Models"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child />
            </Page>
            """;

        var diagnostic = Assert.Single(
            ValidateWithSource(
                xaml,
                Types + """

                    namespace Company.Product.FeatureBeta.Models
                    {
                        public class Candidate { }
                    }
                    """),
            candidate => candidate.Code == XamlValidator.UnknownNamespaceDeclarationCode);

        Assert.Null(diagnostic.Data);
    }

    [Theory]
    [InlineData("using:TestApp")]
    [InlineData("clr-namespace:TestApp")]
    [InlineData("clr-namespace:TestApp;assembly=TestApp")]
    public void LoadedNamespaceDeclarations_RemainClean(string namespaceUri)
    {
        var xaml = $$"""
            <Page xmlns="using:TestApp"
                  xmlns:known="{{namespaceUri}}"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <known:Child />
            </Page>
            """;

        Assert.DoesNotContain(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownNamespaceDeclarationCode);
    }

    [Theory]
    [InlineData("using:")]
    [InlineData("clr-namespace:")]
    [InlineData("clr-namespace: ;assembly=External")]
    public void EmptyNamespaceDeclaration_IsWarned(string namespaceUri)
    {
        var xaml = $$"""
            <Page xmlns="using:TestApp"
                  xmlns:empty="{{namespaceUri}}"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child />
            </Page>
            """;

        Assert.Single(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownNamespaceDeclarationCode);
    }

    [Fact]
    public void NamespaceAbsentFromLoadedCompilation_IsWarned()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:external="using:Package.NotLoaded"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <Child />
            </Page>
            """;

        Assert.Single(
            Validate(xaml),
            diagnostic => diagnostic.Code == XamlValidator.UnknownNamespaceDeclarationCode);
    }

    [Fact]
    public void UndeclaredElementPrefix_SuggestsUniqueAuthoritativeUsingUri()
    {
        var diagnostic = Assert.Single(
            Validate("""<missing:Child />"""),
            d => d.Code == XamlValidator.UndeclaredPrefixCode);

        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);
        Assert.Equal("missing", data.Bad);
        Assert.Equal(["using:TestApp"], data.Suggestions);
    }

    [Fact]
    public void UndeclaredElementPrefix_DoesNotSuggestAmbiguousTypes()
    {
        const string ambiguousTypes = Types + """

            namespace Other
            {
                public class Child { }
            }
            """;

        var ambiguous = Assert.Single(
            ValidateWithSource("""<missing:Child />""", ambiguousTypes),
            d => d.Code == XamlValidator.UndeclaredPrefixCode);
        Assert.Null(ambiguous.Data);
    }

    [Theory]
    [InlineData("x", "Class", "http://schemas.microsoft.com/winfx/2006/xaml")]
    [InlineData("d", "DesignInstance", "http://schemas.microsoft.com/expression/blend/2008")]
    [InlineData("mc", "Ignorable", "http://schemas.openxmlformats.org/markup-compatibility/2006")]
    public void UndeclaredStandardPrefix_SuggestsCanonicalNamespace(
        string prefix,
        string localName,
        string namespaceUri)
    {
        var diagnostic = Assert.Single(
            Validate($$"""<Page {{prefix}}:{{localName}}="Value" />"""),
            d => d.Code == XamlValidator.UndeclaredPrefixCode);
        var data = Assert.IsType<DiagnosticData>(diagnostic.Data);

        Assert.Equal(prefix, data.Bad);
        Assert.Equal([namespaceUri], data.Suggestions);
    }

    [Fact]
    public void PrefixedAttachedPropertyDiscoveredByCompletionIsValidated()
    {
        const string valid = """
            <Page xmlns="using:TestApp"
                  xmlns:ui="using:Toolkit"
                  ui:FrameworkElementExtensions.IsEnabled="true" />
            """;
        const string invalid = """
            <Page xmlns="using:TestApp"
                  xmlns:ui="using:Toolkit"
                  ui:FrameworkElementExtensions.IsEnabld="true" />
            """;

        Assert.DoesNotContain(
            Validate(valid),
            diagnostic =>
                diagnostic.Code ==
                XamlValidator.UnknownAttachedPropertyCode);
        Assert.Contains(
            Validate(invalid),
            diagnostic =>
                diagnostic.Code ==
                XamlValidator.UnknownAttachedPropertyCode);

        const string incompatible = """
            <Page xmlns="using:TestApp"
                  xmlns:ui="using:Toolkit"
                  ui:ChildExtensions.Rank="1" />
            """;
        Assert.Contains(
            Validate(incompatible),
            diagnostic =>
                diagnostic.Code ==
                XamlValidator.UnknownAttachedPropertyCode);
    }

    [Fact]
    public void FrameworkLookalikes_DoNotEnableSdkBackedDiagnostics()
    {
        const string source = """
            namespace Fake
            {
                public sealed class ContentPropertyAttribute : System.Attribute
                {
                    public string Name { get; set; } = "";
                }
            }
            namespace TestApp
            {
                public class Page
                {
                    public string Text { get; set; } = "";
                    public double Width { get; set; }
                }
                public class DataTemplate { }
                public class Style { public string TargetType { get; set; } = ""; }
                public class Setter { public string Property { get; set; } = ""; }
                public class StyledControl { public string Text { get; set; } = ""; }
                [Fake.ContentProperty(Name = "Content")]
                public class ContentHost { public object Content { get; set; } }
            }
            """;
        const string template = """
            <Page xmlns="using:TestApp" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  x:Class="TestApp.Page">
              <DataTemplate><Page Text="{x:Bind Width, Mode=Bad}" /></DataTemplate>
            </Page>
            """;
        const string style = """
            <Style xmlns="using:TestApp" TargetType="StyledControl">
              <Setter Property="Missing" />
            </Style>
            """;
        const string content = """
            <ContentHost xmlns="using:TestApp"><Page /><Page /></ContentHost>
            """;

        var diagnostics = ValidateWithSource(template, source)
            .Concat(ValidateWithSource(style, source))
            .Concat(ValidateWithSource(content, source));
        Assert.DoesNotContain(diagnostics, d =>
            d.Code == XamlValidator.DataTemplateDataTypeRequiredCode ||
            d.Code == XamlValidator.InvalidBindModeCode ||
            d.Code == XamlValidator.InvalidSetterPropertyCode ||
            d.Code == XamlValidator.MultipleScalarChildrenCode);
    }

    // Regression #357: constructs the WinUI XAML compiler or runtime rejects.
    [Theory]
    [InlineData("<ui:ResourceDictionary><Child /></ui:ResourceDictionary>", XamlValidator.MissingResourceKeyCode)]
    [InlineData("<ui:ResourceDictionary><x:String>a</x:String></ui:ResourceDictionary>", XamlValidator.MissingResourceKeyCode)]
    [InlineData("<ui:ResourceDictionary><ui:DataTemplate /></ui:ResourceDictionary>", XamlValidator.MissingResourceKeyCode)]
    [InlineData("<ui:ResourceDictionary><ui:Style /></ui:ResourceDictionary>", XamlValidator.MissingResourceKeyCode)]
    [InlineData("""<Child Text="{x:Static local:BindStatics.Flag}" />""", XamlValidator.UnsupportedMarkupExtensionCode)]
    [InlineData("""<Child Text="{x:Type local:Child}" />""", XamlValidator.UnsupportedMarkupExtensionCode)]
    [InlineData("""<Child Text="{ui:DynamicResource Key}" />""", XamlValidator.UnsupportedMarkupExtensionCode)]
    [InlineData("<AbstractElement />", XamlValidator.NonConstructibleElementCode)]
    [InlineData("<ProtectedElement />", XamlValidator.NonConstructibleElementCode)]
    [InlineData("""<ui:ResourceDictionary><NeedsArgs x:Key="A" /></ui:ResourceDictionary>""", XamlValidator.NonConstructibleElementCode)]
    [InlineData("<InternalCtorElement />", XamlValidator.NonConstructibleElementCode)]
    [InlineData("""<ui:FrameworkElement x:Name="A" Name="B" />""", XamlValidator.ConflictingNameCode)]
    [InlineData("<UiPanel>hello</UiPanel>", XamlValidator.InvalidTextContentCode)]
    [InlineData("""<ContentHost Content="a"><ContentHost.Content>b</ContentHost.Content></ContentHost>""", XamlValidator.DuplicatePropertyAssignmentCode)]
    [InlineData("""<ContentHost Content="a"><Child /></ContentHost>""", XamlValidator.DuplicatePropertyAssignmentCode)]
    [InlineData("""<ContentHost><ContentHost.Content>a</ContentHost.Content><Child /></ContentHost>""", XamlValidator.DuplicatePropertyAssignmentCode)]
    [InlineData("""<Child x:Load="False" />""", XamlValidator.LoadRequiresNameCode)]
    [InlineData("""<ui:Style TargetType="Nope" />""", XamlValidator.UnknownTypeCode)]
    public void Structure_ReportsInvalidConstructs(string body, string code)
    {
        Assert.Contains(Validate(PageWithContent(body)), d => d.Code == code);
    }

    [Theory]
    [InlineData("""<ui:ResourceDictionary><Child x:Key="A" /><ui:Style TargetType="Child" /></ui:ResourceDictionary>""")]
    [InlineData("""<Child Text="{ui:StaticResource Key}" />""")]
    [InlineData("""<ui:FrameworkElement x:Name="A" />""")]
    [InlineData("""<ContentHost>text</ContentHost>""")]
    [InlineData("""<ContentHost><ContentHost.Content><Child /></ContentHost.Content></ContentHost>""")]
    [InlineData("""<Child x:Name="Lazy" x:Load="False" />""")]
    [InlineData("""<ui:Style TargetType="Child" />""")]
    [InlineData("""<ui:ResourceDictionary><ui:Visibility x:Key="V">Collapsed</ui:Visibility></ui:ResourceDictionary>""")]
    [InlineData("""<ui:ResourceDictionary><ui:Thickness x:Key="T" /></ui:ResourceDictionary>""")]
    [InlineData("""<ui:ResourceDictionary><x:String x:Key="S">a</x:String></ui:ResourceDictionary>""")]
    [InlineData("""<Child d:Tag="{x:Type local:Child}" />""")]
    [InlineData("""<ContentHost Content="a"><d:Child /></ContentHost>""")]
    [InlineData("""<d:Child><AbstractElement x:Load="False" /></d:Child>""")]
    [InlineData("""<StyleHostBase>Add</StyleHostBase>""")]
    [InlineData("""<Child x:Name="A" Name="B" />""")]
    public void Structure_AcceptsValidConstructs(string body)
    {
        var codes = new[]
        {
            XamlValidator.MissingResourceKeyCode, XamlValidator.UnsupportedMarkupExtensionCode,
            XamlValidator.NonConstructibleElementCode, XamlValidator.ConflictingNameCode,
            XamlValidator.InvalidTextContentCode, XamlValidator.DuplicatePropertyAssignmentCode,
            XamlValidator.LoadRequiresNameCode, XamlValidator.UnknownTypeCode,
        };
        Assert.DoesNotContain(Validate(PageWithContent(body), "Key"), d => codes.Contains(d.Code));
    }

    [Fact]
    public void Structure_UnsupportedMarkupExtensionSuggestsReplacement()
    {
        var diagnostic = Assert.Single(
            Validate(PageWithContent("""<Child Text="{ui:DynamicResource Key}" />""")),
            d => d.Code == XamlValidator.UnsupportedMarkupExtensionCode);
        Assert.Contains("ThemeResource", diagnostic.Message);

        // x:Static suggests a static x:Bind only where x:Bind compiles (code-behind, not a Setter).
        Assert.Contains("x:Bind", Assert.Single(
            Validate(PageWithContent("""<Child Text="{x:Static local:BindStatics.Flag}" />""")),
            d => d.Code == XamlValidator.UnsupportedMarkupExtensionCode).Message);
        Assert.DoesNotContain("x:Bind", Assert.Single(
            Validate(PageWithContent("""<ui:Setter Property="Text" Value="{x:Static local:BindStatics.Flag}" />""")),
            d => d.Code == XamlValidator.UnsupportedMarkupExtensionCode).Message);
    }

    [Fact]
    public void Structure_ReportsEmptyEventHandler()
    {
        Assert.Contains(Validate(Page("""Clicked="" """)), d => d.Code == XamlValidator.EmptyEventHandlerCode);
    }

    [Fact]
    public void Structure_ReportsBindToMethodWithoutCallAndReadOnlyTwoWay()
    {
        Assert.Contains(Validate(Page("""Text="{x:Bind Zero}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.Contains(Validate(Page("""Text="{x:Bind local:BindStatics.Format}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.Contains(Validate(Page("""Grid.Row="{x:Bind local:BindStatics.Format}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.Contains(Validate(Page("""Grid.Row="{x:Bind Zero}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.Contains(Validate(Page("""local:Grid.Row="{x:Bind local:BindStatics.Format}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.DoesNotContain(Validate(Page("""Page.Clicked="{x:Bind OnClick}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);
        Assert.DoesNotContain(Validate(Page("""Text="{x:Bind Zero()}" """)), d => d.Code == XamlValidator.BindMethodWithoutCallCode);

        Assert.Contains(Validate(Page("""Text="{x:Bind Child.Name, Mode=TwoWay}" """)), d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
        Assert.DoesNotContain(Validate(Page("""Text="{x:Bind Child.Text, Mode=TwoWay}" """)), d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
        Assert.DoesNotContain(Validate(Page("""Text="{x:Bind Child.Name, Mode=OneWay}" """)), d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
        Assert.Contains(
            Validate(PageWithContent("""<Child x:DefaultBindMode="TwoWay" Text="{x:Bind Child.Name}" />""")),
            d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
        Assert.DoesNotContain(
            Validate(PageWithContent("""<Child x:DefaultBindMode="TwoWay" Text="{x:Bind Child.Name, Mode=OneWay}" />""")),
            d => d.Code == XamlValidator.ReadOnlyTwoWayBindCode);
    }

    [Fact]
    public void Structure_ReportsInvalidBasedOn()
    {
        // A reused key (self or A->B->A) resolves outward at runtime, so only TargetType mismatches are errors.
        const string resources = """
            <ui:ResourceDictionary>
              <ui:Style x:Key="Self" TargetType="StyleHostBase" BasedOn="{ui:StaticResource Self}" />
              <ui:Style x:Key="A" TargetType="StyleHostBase" BasedOn="{ui:StaticResource B}" />
              <ui:Style x:Key="B" TargetType="StyleHostBase" BasedOn="{ui:StaticResource A}" />
              <ui:Style x:Key="Other" TargetType="StyleHostOther" />
              <ui:Style x:Key="Bad" TargetType="StyleHostDerived" BasedOn="{ui:StaticResource Other}" />
              <ui:Style x:Key="Base" TargetType="StyleHostBase" />
              <ui:Style x:Key="Good" TargetType="StyleHostDerived" BasedOn="{ui:StaticResource Base}" />
            </ui:ResourceDictionary>
            """;

        var basedOn = Validate(PageWithContent(resources))
            .Where(d => d.Code == XamlValidator.InvalidBasedOnCode)
            .Select(d => d.Message)
            .ToArray();
        Assert.Contains("'StyleHostOther'", Assert.Single(basedOn));
    }

    [Fact]
    public void Structure_SameKeyBasedOnResolvesToOuterStyle()
    {
        const string xaml = """
            <ui:FrameworkElement>
              <ui:FrameworkElement.Resources>
                <ui:Style x:Key="Shared" TargetType="StyleHostOther" />
              </ui:FrameworkElement.Resources>
              <ui:FrameworkElement>
                <ui:FrameworkElement.Resources>
                  <ui:Style x:Key="Shared" TargetType="StyleHostDerived" BasedOn="{ui:StaticResource Shared}" />
                </ui:FrameworkElement.Resources>
              </ui:FrameworkElement>
            </ui:FrameworkElement>
            """;

        // The inner style skips itself and reaches the outer 'Shared', whose TargetType is incompatible.
        Assert.Contains(
            Validate(PageWithContent(xaml)),
            d => d.Code == XamlValidator.InvalidBasedOnCode && d.Message.Contains("'StyleHostOther'"));
    }

    [Fact]
    public void Structure_ReportsStaticResourceOfWrongType()
    {
        const string xaml = """
            <Page xmlns="using:TestApp"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:media="using:Microsoft.UI.Xaml.Media"
                  xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  x:Class="TestApp.Page"
                  Width="{ui:StaticResource Accent}"
                  Foreground="{ui:StaticResource Accent}"
                  Margin="{ui:StaticResource Spacing}"
                  CornerRadius="{ui:StaticResource Spacing}">
              <Page.Resources>
                <media:SolidColorBrush x:Key="Accent" />
                <x:Double x:Key="Spacing">4</x:Double>
              </Page.Resources>
            </Page>
            """;

        var diagnostic = Assert.Single(Validate(xaml), d => d.Code == XamlValidator.InvalidResourceTypeCode);
        Assert.Contains("'Width'", diagnostic.Message);
    }

    // Compiler-rejected member lookups must be errors so errorsOnly keeps them (#355).
    [Theory]
    [InlineData("""Foo="1" """, XamlValidator.UnknownAttributeCode)]
    [InlineData("""Grid.Foo="1" """, XamlValidator.UnknownAttachedPropertyCode)]
    [InlineData("""Text="{x:Bind (Grid.Rwo)}" """, XamlValidator.UnknownAttachedPropertyCode)]
    [InlineData("""Text="{x:Bind Nope}" """, XamlValidator.UnknownBindMemberCode)]
    [InlineData("""Text="{x:Bind Child.Nope}" """, XamlValidator.UnknownBindMemberCode)]
    [InlineData("""Text="{x:Bind BindStatics.Nope}" """, XamlValidator.UnknownBindMemberCode)]
    [InlineData("""Text="{x:Bind Child.MemberwiseClone()}" """, XamlValidator.InvalidBindFunctionCode)]
    [InlineData("""Text="{x:Bind Format(Child, Child)}" """, XamlValidator.InvalidBindFunctionCode)]
    [InlineData("""Text="{x:Bind local:BindStatics.Nope(Child)}" """, XamlValidator.InvalidBindFunctionCode)]
    [InlineData("""Text="{x:Bind Format(StaticFormat)}" """, XamlValidator.UnknownBindMemberCode)]
    [InlineData("""Text="{x:Bind Format(StaticTitle.Length)}" """, XamlValidator.InvalidBindFunctionCode)]
    public void UnknownMembers_AreErrorsThatSurviveErrorsOnly(string attribute, string code)
    {
        AssertErrorSurvivesErrorsOnly(Validate(Page(attribute)), code);
    }

    // Calls the WinUI compiler accepts must stay silent now that these codes are errors (#355).
    [Theory]
    [InlineData("""Text="{x:Bind ToString()}" """)]
    [InlineData("""Text="{x:Bind GetHashCode()}" """)]
    [InlineData("""Text="{x:Bind Equals(Child)}" """)]
    [InlineData("""Text="{x:Bind Format(&quot;a,b&quot;)}" """)]
    [InlineData("""Text="{x:Bind Format(&apos;a,b&apos;)}" """)]
    [InlineData("""Text="{x:Bind Format('a^',b^'c')}" """)]
    [InlineData("""Text="{x:Bind local:BindStatics.ReferenceEquals(Child, Child)}" """)]
    [InlineData("""Text="{x:Bind Format(&quot;Hi!&quot;)}" """)]
    [InlineData("""Text="{x:Bind Format(&apos;Hi!&apos;)}" """)]
    [InlineData("""IsEnabled="{x:Bind StaticNegate(true)}" """)]
    [InlineData("""Text="{x:Bind StaticFormat(StaticTitle)}" """)]
    public void ValidFunctionCalls_AreNotReported(string attribute)
    {
        Assert.DoesNotContain(Validate(Page(attribute)), d => d.Code is
            XamlValidator.UnknownBindMemberCode or
            XamlValidator.InvalidBindFunctionCode or
            XamlValidator.InvalidBindSyntaxCode);
    }

    // WinUI resolves a cast operand and a bare static member against the bind root (#355).
    [Theory]
    [InlineData("""Text="{x:Bind (local:Formatter)Child.Name}" """, false)]
    [InlineData("""Text="{x:Bind ((local:Child)NestedChildren[0]).Name}" """, false)]
    [InlineData("""Text="{x:Bind ( (local:Child) NestedChildren[0] ).Name}" """, false)]
    [InlineData("""Text="{x:Bind StaticTitle}" """, false)]
    [InlineData("""Text="{x:Bind StaticTitle.Length}" """, false)]
    [InlineData("""Text="{x:Bind StaticFormat(Text)}" """, false)]
    [InlineData("""Text="{x:Bind StaticTitle.Contains(Text)}" """, false)]
    [InlineData("""Text="{x:Bind StaticFormat(StaticTitle)}" """, false)]
    [InlineData("""Text="{x:Bind Format(StaticTitle)}" """, false)]
    [InlineData("""Text="{x:Bind Format(StaticTitle.Nope)}" """, true)]
    [InlineData("""Text="{x:Bind StaticTitle.Nope}" """, true)]
    [InlineData("""Text="{x:Bind StaticTitle.Nope.ToString()}" """, true)]
    [InlineData("""Text="{x:Bind local:BindStatics.Child.Nope.ToString()}" """, true)]
    [InlineData("""Text="{x:Bind local:BindStatics.Child.Name.ToString()}" """, false)]
    [InlineData("""Text="{x:Bind StaticFormat(Nope)}" """, true)]
    [InlineData("""Text="{x:Bind StaticFormat(Child.Nope)}" """, true)]
    [InlineData("""Text="{x:Bind (local:Formatter)Child.Nope}" """, true)]
    [InlineData("""Text="{x:Bind (local:Formatter)Nope}" """, true)]
    public void CastOperandsAndStaticRootMembers_ResolveAgainstTheRoot(string attribute, bool invalid)
    {
        var diagnostics = Validate(Page(attribute));
        if (invalid)
        {
            AssertErrorSurvivesErrorsOnly(diagnostics, XamlValidator.UnknownBindMemberCode);
        }
        else
        {
            Assert.DoesNotContain(diagnostics, d => d.Code == XamlValidator.UnknownBindMemberCode);
        }
    }

    [Fact]
    public void StaticRootMemberTail_ReportsTheMissingMember()
    {
        var diagnostic = Assert.Single(
            Validate(Page("""Text="{x:Bind StaticTitle.Nope}" """)),
            d => d.Code == XamlValidator.UnknownBindMemberCode);
        Assert.Contains("'Nope'", diagnostic.Message);
        Assert.Contains("'String'", diagnostic.Message);
    }

    [Fact]
    public void OwnerQualifiedEvent_IsNotReportedButAnOwnerQualifiedTypoIs()
    {
        Assert.DoesNotContain(
            Validate(Page("""Page.Clicked="OnClick" """)),
            d => d.Code == XamlValidator.UnknownAttachedPropertyCode);
        AssertErrorSurvivesErrorsOnly(
            Validate(Page("""Page.Clickd="OnClick" """)),
            XamlValidator.UnknownAttachedPropertyCode);
    }

    [Fact]
    public void OwnerQualifiedEvent_ValidatesItsHandler()
    {
        Assert.DoesNotContain(
            Validate(Page("""Page.Clicked="OnClick" """)),
            d => d.Code is XamlValidator.MissingEventHandlerCode or XamlValidator.EmptyEventHandlerCode);
        AssertErrorSurvivesErrorsOnly(
            Validate(Page("""Page.Clicked="MissingHandler" """)),
            XamlValidator.MissingEventHandlerCode);
        AssertErrorSurvivesErrorsOnly(
            Validate(Page("""Page.Clicked="" """)),
            XamlValidator.EmptyEventHandlerCode);
    }

    [Fact]
    public void UnknownPropertyElement_IsAnErrorThatSurvivesErrorsOnly()
    {
        AssertErrorSurvivesErrorsOnly(
            Validate(PageWithContent("<Grid><Grid.Nope /></Grid>")),
            XamlValidator.UnknownPropertyElementCode);
    }

    private const string UnresolvedBaseTypes = """
        namespace TestApp
        {
            public class BrokenCard : Missing.Controls.UserControl
            {
                public string Title { get; set; } = "";
                public string Format(string value) => value;
            }

            public class BrokenOwner : Missing.Controls.Panel { }

            public class BrokenHost
            {
                public BrokenCard Card { get; } = null;
                public Missing.Models.Model Model { get; } = null;
                public string Format(string value) => value;
            }

            public class LabelHost
            {
                public System.Collections.Generic.Dictionary<string, string> Labels { get; } = new();
            }
        }
        """;

    // A base type that failed to load hides inherited members; reporting them as missing would be a false error.
    [Theory]
    [InlineData("""<BrokenCard VerticalContentAlignment="Top" />""")]
    [InlineData("""<BrokenCard><BrokenCard.Header>Text</BrokenCard.Header></BrokenCard>""")]
    [InlineData("""<Child BrokenOwner.Row="1" />""")]
    [InlineData("""<Child x:DataType="local:BrokenCard" Text="{x:Bind HorizontalContentAlignment}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Card.HorizontalContentAlignment}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Model.Name}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind (BrokenOwner.Row)}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Card.Refresh()}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Card.Format()}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Format(Model)}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenCard" Text="{x:Bind (x:String)Tag}" />""")]
    [InlineData("""<Child x:DataType="local:BrokenCard" Text="{x:Bind (local:Formatter)DataContext.Foo}" />""")]
    [InlineData("""<missing:SettingsCard xmlns:missing="using:Missing.Toolkit" x:Name="Card" /><Child Text="{x:Bind Card.Header}" />""")]
    [InlineData("""<missing:SettingsCard xmlns:missing="using:Missing.Toolkit" x:Name="Card" /><Child Text="{x:Bind Format(Card)}" />""")]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels['profile.header.title']}" />""")]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels['a.b'].Length}" />""")]
    public void UnresolvedBaseTypes_DoNotReportMissingMembers(string content)
    {
        var diagnostics = ValidateWithSource(PageWithContent(content), Types + UnresolvedBaseTypes);

        Assert.DoesNotContain(diagnostics, d => d.Code is
            XamlValidator.UnknownAttributeCode or
            XamlValidator.UnknownAttachedPropertyCode or
            XamlValidator.UnknownBindMemberCode or
            XamlValidator.UnknownPropertyElementCode or
            XamlValidator.InvalidBindFunctionCode);
    }

    [Theory]
    [InlineData("""<Child Txet="x" />""", XamlValidator.UnknownAttributeCode)]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Nope}" />""", XamlValidator.UnknownBindMemberCode)]
    [InlineData("""<Child x:DataType="local:BrokenHost" Text="{x:Bind Format(Card, Card)}" />""", XamlValidator.InvalidBindFunctionCode)]
    [InlineData("""<Child x:DataType="local:LabelHost" Text="{x:Bind Labels['a.b'].Nope}" />""", XamlValidator.UnknownBindMemberCode)]
    public void FullyResolvedTypes_StillReportMissingMembersBesideUnresolvedOnes(string content, string code)
    {
        AssertErrorSurvivesErrorsOnly(
            ValidateWithSource(PageWithContent(content), Types + UnresolvedBaseTypes),
            code);
    }

    private static void AssertErrorSurvivesErrorsOnly(
        System.Collections.Generic.List<Lsp.Diagnostic> diagnostics,
        string code)
    {
        Assert.Equal(1, Assert.Single(diagnostics, d => d.Code == code).Severity);
        Assert.Contains(
            XamlLanguageServer.FilterDiagnosticsForLevel(diagnostics, "errorsOnly"),
            d => d.Code == code);
    }

    private static string PageWithContent(string content) => Page(string.Empty).Replace("/>", ">" + content + "</Page>");

    private static string Page(string attributes) => $$"""
        <Page xmlns="using:TestApp"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:local="using:TestApp"
              xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              x:Class="TestApp.Page"
              {{attributes}} />
        """;

    private static System.Collections.Generic.List<Lsp.Diagnostic> Validate(
        string xaml,
        params string[] resourceKeys) =>
        ValidateWithSource(xaml, Types, resourceKeys);

    private static System.Collections.Generic.List<Lsp.Diagnostic> ValidateWithSource(
        string xaml,
        string source,
        params string[] resourceKeys)
    {
        var compilation = CSharpCompilation.Create(
            "TestApp",
            new[] { CSharpSyntaxTree.ParseText(source) },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var typeSystem = XamlTypeSystem.FromCompilation(
            compilation,
            ImmutableArray<IAssemblySymbol>.Empty);
        var document = new TextDocument("file:///C:/test/Page.xaml", xaml);

        return XamlValidator.Validate(document, typeSystem, resourceKeys);
    }

    private static System.Collections.Generic.List<Lsp.Diagnostic> ValidateWithBindingDiagnostics(string xaml)
    {
        var compilation = CSharpCompilation.Create(
            "TestApp",
            [CSharpSyntaxTree.ParseText(Types)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var typeSystem = XamlTypeSystem.FromCompilation(
            compilation,
            ImmutableArray<IAssemblySymbol>.Empty);

        return XamlValidator.Validate(
            new TextDocument("file:///C:/test/Page.xaml", xaml),
            typeSystem,
            bindingDiagnosticsEnabled: true);
    }

    private static System.Collections.Generic.List<Lsp.Diagnostic> ValidateWithAuthority(
        string xaml,
        bool resourceCatalogIsAuthoritative,
        params string[] resourceKeys)
    {
        var compilation = CSharpCompilation.Create(
            "TestApp",
            [CSharpSyntaxTree.ParseText(Types)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var typeSystem = XamlTypeSystem.FromCompilation(
            compilation,
            ImmutableArray<IAssemblySymbol>.Empty);
        var document = new TextDocument("file:///C:/test/Page.xaml", xaml);

        return XamlValidator.Validate(
            document,
            typeSystem,
            resourceKeys,
            resourceCatalogIsAuthoritative);
    }
}
