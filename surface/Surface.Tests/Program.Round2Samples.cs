using System.Xml.Linq;

namespace Surface.Tests.Fixtures
{
    public class ExplodingList
    {
        public ExplodingList() => throw new System.Reflection.TargetInvocationException(new InvalidOperationException("boom"));
    }
}

namespace Surface.Tests
{
    internal static partial class Program
    {
        private static void Round2Samples()
        {
            // SD4: compounds, plurals and Sub/Grand prefixes are counts; look-alike words aren't.
            foreach (var name in new[] { "itemcount", "ItemCount", "Subtotal", "SubTotal", "GrandTotal", "Totals", "Counts", "totalprice", "headcount", "numberofseats" })
            {
                Check($"SD4: {name} is a count", SamplePlanner.IsCountName(name));
            }
            foreach (var name in new[] { "Country", "Counter", "Account", "Accounts", "Discount", "DiscountCode", "Totally" })
            {
                Check($"SD4: {name} is not a count", !SamplePlanner.IsCountName(name));
            }
            Check("SD4: Subtotal text is a number", long.TryParse(SamplePlanner.TextByName("Subtotal", 0), out _), SamplePlanner.TextByName("Subtotal", 0));

            // SD1: an object initializer writes the new object, not the view model's own member of the same name.
            var types = SampleTypeModel.FromSources(
                "namespace App1 {\n" +
                "public sealed partial class InitPage {\n" +
                "  public bool IsOpen { get; set; } = true;\n" +
                "  public bool IsReady { get; set; } = true;\n" +
                "  public InitPage() { S = new StatusInfo { IsOpen = false }; IsReady = false; }\n" +
                "}\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel><ToggleSwitch x:Name=\"Open\" IsOn=\"{x:Bind IsOpen}\" /><ToggleSwitch x:Name=\"Ready\" IsOn=\"{x:Bind IsReady}\" /></StackPanel>",
                rootAttrs: "x:Class=\"App1.InitPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Eq("SD1: initializer on another object doesn't flip IsOpen", "True", Attr(Named(r, "Open"), "IsOn"));
            Eq("SD1: the constructor's own write still counts", "False", Attr(Named(r, "Ready"), "IsOn"));

            // SD2: a generated nested-context name skips names the document already uses.
            var specs = DesignTimeData.ExtractNestedSpecs(
                $"<Page {DtdNs} xmlns:x=\"{XNs}\"><Grid x:Name=\"__wxpDc0\"/><Grid d:DataContext=\"{{d:DesignInstance f:B}}\"/>" +
                "<Grid Name=\"__wxpDc1\"/><Grid d:DataContext=\"{d:DesignInstance f:C}\"/></Page>");
            Eq("SD2: generated names don't collide", "__wxpDc2=My.Vms.B,__wxpDc3=My.Vms.C", string.Join(",", specs.Select(s => $"{s.Name}={s.Spec.TypeFullName}")));
            var nested = CleanRoot(Doc(
                "<StackPanel><TextBlock x:Name=\"__wxpDc0\" /><StackPanel d:DataContext=\"{d:DesignInstance Type=sys:Object, IsDesignTimeCreatable=True}\">" +
                "<TextBlock Text=\"{Binding Title}\" /></StackPanel></StackPanel>",
                rootAttrs: "xmlns:sys=\"using:System\""), sample: true);
            var names = nested.DescendantsAndSelf().Select(e => (string?)e.Attribute(X + "Name")).Where(n => n is not null).ToList();
            Check("SD2: cleaned document names are unique", names.Count == 2 && names.Distinct().Count() == 2, string.Join(",", names));

            // SD3: a creatable type whose public constructor throws is not applied, so its bindings get samples.
            string RootText(string dc) =>
                Attr(Named(CleanRoot(Doc("<TextBlock x:Name=\"T\" Text=\"{Binding Title}\" />", rootAttrs: $"d:DataContext=\"{dc}\""), sample: true), "T"), "Text") ?? "";
            Check("SD3: throwing constructor -> sample", !RootText("{d:DesignInstance Type=f:Exploding, IsDesignTimeCreatable=True}").StartsWith('{'),
                RootText("{d:DesignInstance Type=f:Exploding, IsDesignTimeCreatable=True}"));
            Check("SD3: throwing constructor in a list -> sample",
                !RootText("{d:DesignInstance Type=f:ExplodingList, IsDesignTimeCreatable=True, CreateList=True}").StartsWith('{'));
            Eq("SD3: constructible type -> binding kept", "{Binding Title}", RootText("{d:DesignInstance Type=f:Card, IsDesignTimeCreatable=True}"));

            // SD11: a row member shown both as an image and as text never shows the placeholder's file path.
            var picTypes = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class ShotPage { public List<Shot> Shots { get; } = new(); }\n" +
                "public class Shot { public string PhotoUrl { get; set; } public string Title { get; set; } }\n" +
                "}");
            var pics = CleanRoot(Doc(
                "<StackPanel>" +
                "<ListView x:Name=\"Bound\" ItemsSource=\"{x:Bind Shots}\"><ListView.ItemTemplate><DataTemplate x:DataType=\"local:Shot\"><StackPanel>" +
                "<Image x:Name=\"Pic\" Source=\"{x:Bind PhotoUrl}\" /><TextBlock x:Name=\"PicText\" Text=\"{x:Bind PhotoUrl}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "<ListView x:Name=\"Classic\" ItemsSource=\"{Binding Things}\"><ListView.ItemTemplate><DataTemplate><StackPanel>" +
                "<Image x:Name=\"CPic\" Source=\"{Binding Photo}\" /><TextBlock Text=\"{Binding Photo}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "<ListView x:Name=\"Only\" ItemsSource=\"{x:Bind Shots}\"><ListView.ItemTemplate><DataTemplate x:DataType=\"local:Shot\">" +
                "<Image x:Name=\"OnlyPic\" Source=\"{x:Bind PhotoUrl}\" />" +
                "</DataTemplate></ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.ShotPage\" xmlns:local=\"using:App1\""), sample: true, types: picTypes);
            Eq("SD11: shared image shows the placeholder directly", SampleImage.Uri, Attr(Named(pics, "Pic"), "Source"));
            Check("SD11: shared text slot falls back to a file name", Attr(Named(pics, "PicText"), "Text")?.Contains("image.png") == true && !Attr(Named(pics, "PicText"), "Text")!.Contains("file:"),
                Attr(Named(pics, "PicText"), "Text"));
            var boundTag = Attr(Named(pics, "Bound"), "Tag") ?? "";
            Check("SD11: rows carry no file path", boundTag.Contains("\"PhotoUrl\":\"image.png\"") && !boundTag.Contains("file:"), boundTag);
            Eq("SD11: classic shared image shows the placeholder directly", SampleImage.Uri, Attr(Named(pics, "CPic"), "Source"));
            var classicTag = Attr(Named(pics, "Classic"), "Tag") ?? "";
            Check("SD11: classic rows carry no file path", classicTag.Length > 0 && !classicTag.Contains("file:"), classicTag);
            Eq("SD11: an image-only slot still binds its row", "{Binding PhotoUrl}", Attr(Named(pics, "OnlyPic"), "Source"));
        }
    }
}
