#nullable enable

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Newline-delimited JSON wire protocol for the WinUI previewer surface. Kept in lockstep
    /// with <c>surface/protocol/protocol.ts</c> (the shared contract, see its README) and the surface's
    /// <c>FrameServer</c>. Image frames are base64 (no embedded newlines) so newline framing is safe.
    /// </summary>
    internal static class Wire
    {
        /// <summary>The newest protocol this side speaks (sent as <c>protocol</c>).</summary>
        public const int ProtocolVersion = 1;

        /// <summary>The oldest protocol this side still speaks (sent as <c>minProtocol</c>).</summary>
        public const int MinProtocolVersion = 1;

        /// <summary>
        /// Handshake rule shared with <c>FrameServer</c> and <c>protocol.ts</c>: two peers can talk when each
        /// one's newest version is at least the other's oldest. A missing/nonpositive <c>protocol</c> is the
        /// legacy v1; a missing <c>minProtocol</c> means the peer only speaks its own <c>protocol</c>.
        /// </summary>
        public static bool IsCompatible(int localProtocol, int localMin, int? peerProtocol, int? peerMin)
        {
            int peer = peerProtocol.HasValue && peerProtocol.Value > 0 ? peerProtocol.Value : 1;
            int peerOldest = peerMin.HasValue && peerMin.Value > 0 ? System.Math.Min(peerMin.Value, peer) : peer;
            return peer >= localMin && localProtocol >= peerOldest;
        }

        public static bool IsCompatible(int? peerProtocol, int? peerMin)
            => IsCompatible(ProtocolVersion, MinProtocolVersion, peerProtocol, peerMin);
    }

    // ---- Client -> Surface --------------------------------------------------

    internal sealed class HelloMsg
    {
        [JsonPropertyName("type")] public string Type => "Hello";
        [JsonPropertyName("client")] public string Client { get; set; } = "vs";
        [JsonPropertyName("caps")] public string[] Caps { get; set; } = new[] { "frame-stream", "native-hwnd" };
        [JsonPropertyName("protocol")] public int Protocol { get; set; } = Wire.ProtocolVersion;
        [JsonPropertyName("minProtocol")] public int MinProtocol { get; set; } = Wire.MinProtocolVersion;
        /// <summary>The per-launch secret passed to the surface in <c>SURFACE_AUTH_TOKEN</c>.</summary>
        [JsonPropertyName("token"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Token { get; set; }
    }

    internal sealed class LoadXamlMsg
    {
        [JsonPropertyName("type")] public string Type => "LoadXaml";
        [JsonPropertyName("xaml")] public string Xaml { get; set; } = "";
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("scale")] public double Scale { get; set; }
        /// <summary>WS2-F6: placeholder sample data for {x:Bind}; null omits the field (server keeps its setting).</summary>
        [JsonPropertyName("sampleData"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? SampleData { get; set; }
        [JsonPropertyName("documentPath"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DocumentPath { get; set; }
    }

    internal sealed class UpdateXamlMsg
    {
        [JsonPropertyName("type")] public string Type => "UpdateXaml";
        [JsonPropertyName("xaml")] public string Xaml { get; set; } = "";
        /// <summary>WS2-F6: placeholder sample data for {x:Bind}; null omits the field (server keeps its setting).</summary>
        [JsonPropertyName("sampleData"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? SampleData { get; set; }
        [JsonPropertyName("documentPath"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DocumentPath { get; set; }
    }

    internal sealed class ResizeMsg
    {
        [JsonPropertyName("type")] public string Type => "Resize";
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("scale")] public double Scale { get; set; }
    }

    /// <summary>
    /// Enter native-HWND mode: the surface hosts the document live in its warm window and returns the
    /// window's HWND (an <see cref="HwndMsg"/>) for the client to reparent into the tool window.
    /// </summary>
    internal sealed class EnterNativeMsg
    {
        [JsonPropertyName("type")] public string Type => "EnterNative";
        [JsonPropertyName("xaml")] public string Xaml { get; set; } = "";
        [JsonPropertyName("width")] public double Width { get; set; }
        [JsonPropertyName("height")] public double Height { get; set; }
        [JsonPropertyName("scale")] public double Scale { get; set; }
        /// <summary>WS2-F6: placeholder sample data for {x:Bind}; null omits the field (server keeps its setting).</summary>
        [JsonPropertyName("sampleData"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? SampleData { get; set; }
        [JsonPropertyName("documentPath"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DocumentPath { get; set; }
        /// <summary>Initial window size in device pixels — the tool-window pane the HWND will be reparented into —
        /// so the surface fits the canvas to the final viewport before the reparent (no visible re-fit jump).</summary>
        [JsonPropertyName("paneWidthPx"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? PaneWidthPx { get; set; }
        [JsonPropertyName("paneHeightPx"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? PaneHeightPx { get; set; }
        /// <summary>Initial zoom/scroll to restore (from the replaced surface); null = zoom-to-fit.</summary>
        [JsonPropertyName("view"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ViewMsg? View { get; set; }
    }

    /// <summary>Leave native mode: the surface re-cloaks its window off-screen and resumes frame mode.</summary>
    internal sealed class ExitNativeMsg
    {
        [JsonPropertyName("type")] public string Type => "ExitNative";
    }

    /// <summary>
    /// Toggle the preview surface between "design" (clicks select an element) and "interact" (clicks reach
    /// the live content). A runtime toggle — the surface applies it live to the mounted preview surface with
    /// no re-render (plan §41).
    /// </summary>
    internal sealed class SetModeMsg
    {
        [JsonPropertyName("type")] public string Type => "SetMode";
        [JsonPropertyName("design")] public bool Design { get; set; }
    }

    /// <summary>
    /// Toggle the layout bounds overlay ("Show Object Boundaries") on the mounted preview surface.
    /// Applies live with no re-render.
    /// </summary>
    internal sealed class SetShowBoundsMsg
    {
        [JsonPropertyName("type")] public string Type => "SetShowBounds";
        [JsonPropertyName("show")] public bool Show { get; set; }
    }

    /// <summary>
    /// Client -> surface: select the element at an authored-tree index path (editor caret -> previewer, plan
    /// §41 #2). The client computes the path from the XAML source; the surface resolves it to a live element
    /// and replies with the usual <see cref="SelectedMsg"/>/props.
    /// </summary>
    internal sealed class SelectByPathMsg
    {
        [JsonPropertyName("type")] public string Type => "SelectByPath";
        [JsonPropertyName("path")] public string? Path { get; set; }
    }

    /// <summary>
    /// Client -> surface: TEST-ONLY (bug D3 regression). Headless equivalent of a design-mode pointer click at
    /// (<see cref="X"/>, <see cref="Y"/>) in artboard/host DIP coordinates. The surface runs its real
    /// PickForClick path and replies with the usual <see cref="SelectedMsg"/>. Not sent by the production VS
    /// margin; the D3 UI test uses it to assert point -> element selection without synthesizing pointer input.
    /// </summary>
    internal sealed class PickAtMsg
    {
        [JsonPropertyName("type")] public string Type => "PickAt";
        [JsonPropertyName("x")] public double X { get; set; }
        [JsonPropertyName("y")] public double Y { get; set; }
    }

    /// <summary>
    /// Client -> surface: apply a live property edit from the panel to the element with the given id (plan §41
    /// Phase C). The surface converts <see cref="Value"/> to the property's type, sets it on the live element,
    /// and replies with a fresh <see cref="ElementPropsMsg"/> (applied value, or reverted if it didn't convert).
    /// </summary>
    internal sealed class SetPropertyMsg
    {
        [JsonPropertyName("type")] public string Type => "SetProperty";
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("value")] public string? Value { get; set; }
    }

    /// <summary>
    /// Client -> surface: legacy theme request (Light/Dark/Default). Kept only so the wire contract and older
    /// clients stay valid — the surface logs it and does nothing. Theme is per-process (<c>SURFACE_THEME</c> at
    /// launch); the client changes theme by warm-swapping to a surface started in the new theme
    /// (<c>PreviewControl.SetTheme</c>). This client never sends it.
    /// </summary>
    internal sealed class SetThemeMsg
    {
        [JsonPropertyName("type")] public string Type => "SetTheme";
        [JsonPropertyName("theme")] public string Theme { get; set; } = "Light"; // Light | Dark | Default
    }

    /// <summary>
    /// Client -> surface: override the preview-canvas size to a device preset so the page lays out at a fixed
    /// artboard size (the WPF/Blend "device" presets). <see cref="Width"/>/<see cref="Height"/> &lt;= 0 clears
    /// the override (auto — the page's own size / default canvas). The surface re-hosts and replies with a
    /// fresh <see cref="HwndMsg"/>; the preview surface re-fits the new board into the pane.
    /// </summary>
    internal sealed class SetCanvasSizeMsg
    {
        [JsonPropertyName("type")] public string Type => "SetCanvasSize";
        [JsonPropertyName("width")] public double Width { get; set; }
        [JsonPropertyName("height")] public double Height { get; set; }
    }

    // ---- Surface -> Client --------------------------------------------------

    internal sealed class ReadyMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("protocol")] public int Protocol { get; set; }
        /// <summary>Oldest protocol the surface still speaks; absent from pre-negotiation surfaces (= <see cref="Protocol"/>).</summary>
        [JsonPropertyName("minProtocol"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MinProtocol { get; set; }
        [JsonPropertyName("caps")] public List<string>? Caps { get; set; }
        /// <summary>The Windows App SDK version the surface was actually built against (R3).</summary>
        [JsonPropertyName("wasdk")] public string? Wasdk { get; set; }
    }

    internal sealed class FrameMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("format")] public string? Format { get; set; }

        /// <summary>Encoded pixel dimensions (supersampled: dip * outputScale).</summary>
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }

        /// <summary>Logical design size in DIPs — the size to DISPLAY the image at.</summary>
        [JsonPropertyName("dipWidth")] public int DipWidth { get; set; }
        [JsonPropertyName("dipHeight")] public int DipHeight { get; set; }

        [JsonPropertyName("data")] public string? Data { get; set; }

        [JsonPropertyName("missingKeys"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? MissingKeys { get; set; }
        [JsonPropertyName("unmappedTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? UnmappedTypes { get; set; }
        [JsonPropertyName("newerTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? NewerTypes { get; set; }
        [JsonPropertyName("placeholderTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderTypes { get; set; }
        [JsonPropertyName("placeholderReasons"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderReasons { get; set; }

        /// <summary>True when the page's d: design values were left out because it failed to load with them.</summary>
        [JsonPropertyName("designValuesSkipped")] public bool DesignValuesSkipped { get; set; }
    }

    internal sealed class ErrorMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("phase")] public string? Phase { get; set; }
        [JsonPropertyName("message")] public string? Message { get; set; }
        [JsonPropertyName("line")] public int? Line { get; set; }
        [JsonPropertyName("column")] public int? Column { get; set; }

        /// <summary>P1: true when this is a structurally non-designable root (ResourceDictionary/Window/
        /// template placeholder), not a broken preview — the UI can show a "not a page" note instead of an error.</summary>
        [JsonPropertyName("notDesignable")] public bool NotDesignable { get; set; }

        [JsonPropertyName("missingKeys"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? MissingKeys { get; set; }
        [JsonPropertyName("unmappedTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? UnmappedTypes { get; set; }
        [JsonPropertyName("newerTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? NewerTypes { get; set; }
        [JsonPropertyName("placeholderTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderTypes { get; set; }
        [JsonPropertyName("placeholderReasons"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderReasons { get; set; }

        /// <summary>True when the page's d: design values were left out because it failed to load with them.</summary>
        [JsonPropertyName("designValuesSkipped")] public bool DesignValuesSkipped { get; set; }
    }

    /// <summary>
    /// Native-mode reply: the HWND of the live surface window to reparent, plus its logical (DIP) and
    /// physical (pixel) size and the surface's DPI scale so the client can size its host ~1:1.
    /// </summary>
    internal sealed class HwndMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("hwnd")] public long Hwnd { get; set; }
        [JsonPropertyName("dipWidth")] public double DipWidth { get; set; }
        [JsonPropertyName("dipHeight")] public double DipHeight { get; set; }
        [JsonPropertyName("pixelWidth")] public int PixelWidth { get; set; }
        [JsonPropertyName("pixelHeight")] public int PixelHeight { get; set; }
        [JsonPropertyName("scale")] public double Scale { get; set; }

        /// <summary>Resource keys the surface couldn't resolve while cleaning this document.</summary>
        [JsonPropertyName("missingKeys"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? MissingKeys { get; set; }

        /// <summary>Custom types the surface replaced with placeholders because nothing could map them.</summary>
        [JsonPropertyName("unmappedTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? UnmappedTypes { get; set; }
        [JsonPropertyName("newerTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? NewerTypes { get; set; }
        [JsonPropertyName("placeholderTypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderTypes { get; set; }
        [JsonPropertyName("placeholderReasons"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PlaceholderReasons { get; set; }

        /// <summary>True when the page's d: design values were left out because it failed to load with them.</summary>
        [JsonPropertyName("designValuesSkipped")] public bool DesignValuesSkipped { get; set; }
    }

    /// <summary>Acknowledgement that the surface left native mode (window re-cloaked off-screen).</summary>
    internal sealed class NativeExitedMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
    }

    /// <summary>
    /// Surface -> client: the user picked an element in the preview surface (plan §41). Carries the element's
    /// runtime id (stable for the mounted document), type, optional x:Name, and the adorner bounds (in
    /// artboard coordinates — echoed for reference; the adorner itself is drawn in the surface window).
    /// </summary>
    internal sealed class SelectedMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("elementType")] public string? ElementType { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("path")] public string? Path { get; set; }
        [JsonPropertyName("x")] public double X { get; set; }
        [JsonPropertyName("y")] public double Y { get; set; }
        [JsonPropertyName("w")] public double W { get; set; }
        [JsonPropertyName("h")] public double H { get; set; }
    }

    /// <summary>A single reflected property row for the design-time property panel.</summary>
    internal sealed class PropItemMsg
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("value")] public string? Value { get; set; }
        [JsonPropertyName("readOnly")] public bool ReadOnly { get; set; }
        [JsonPropertyName("options")] public List<string>? Options { get; set; }
    }

    /// <summary>Surface -> client: the reflected property rows for the just-selected element (id matches).</summary>
    internal sealed class ElementPropsMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("props")] public List<PropItemMsg>? Props { get; set; }
    }

    /// <summary>
    /// Surface -> client: the authored subtree's CUSTOM content-property names, keyed by simple runtime type
    /// name -> content-property name (e.g. <c>{ "ControlExample": "Example" }</c>) — bug D1. The client feeds
    /// this into <c>XamlSourceMap</c> so it recurses into explicit property elements
    /// (<c>&lt;controls:ControlExample.Example&gt;</c>) and derives the SAME authored-tree paths the surface
    /// does. Only non-standard content properties are sent ({Children, Content, Child, Items} are implicit).
    /// Sent after each (re)host. Kept in lockstep with the surface's <c>FrameServer</c> and
    /// <c>surface/protocol/protocol.ts</c>.
    /// </summary>
    internal sealed class ContentPropsMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }        // "ContentProps"
        [JsonPropertyName("map")] public Dictionary<string, string>? Map { get; set; } // simpleTypeName -> contentPropName
    }

    /// <summary>
    /// Surface -> client: the native preview surface's zoom/scroll after the user changes it (not sent per
    /// intermediate pan frame). The client hands it back on <see cref="EnterNativeMsg"/> when a new surface
    /// process replaces the old one for the same document (theme swap / fidelity upgrade) so the view is kept.
    /// </summary>
    internal sealed class ViewMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }        // "View"
        [JsonPropertyName("fit")] public bool Fit { get; set; }
        [JsonPropertyName("zoom")] public double Zoom { get; set; }
        [JsonPropertyName("offsetX")] public double OffsetX { get; set; }
        [JsonPropertyName("offsetY")] public double OffsetY { get; set; }
    }

    /// <summary>
    /// Surface -> client: the user selected a canvas size preset, custom size, or orientation flip from the
    /// surface's bottom-left viewport pill. (width &lt;= 0 || height &lt;= 0 means Auto.)
    /// </summary>
    internal sealed class CanvasSizeMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }        // "CanvasSize"
        [JsonPropertyName("width")] public double Width { get; set; }
        [JsonPropertyName("height")] public double Height { get; set; }
    }

    /// <summary>
    /// Surface -> client: the user invoked an action from the selection chip's overflow menu or right-click
    /// menu in Select mode ("properties" or "openXaml").
    /// </summary>
    internal sealed class ElementActionMsg
    {
        [JsonPropertyName("type")] public string? Type { get; set; }        // "ElementAction"
        [JsonPropertyName("action")] public string? Action { get; set; }
        [JsonPropertyName("path")] public string? Path { get; set; }
    }
}
