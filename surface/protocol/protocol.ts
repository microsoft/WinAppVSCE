/**
 * Surface v1 wire shapes, not a transport or renderer implementation.
 * See README.md for receiver defaults, asymmetries, and lifecycle limitations.
 */
export const protocolVersion = 1;
/** Oldest protocol this side still speaks; sent as `minProtocol` in Hello/Ready. */
export const minProtocolVersion = 1;
export const knownCapabilities = ['frame-stream', 'native-hwnd'] as const;
export type KnownCapability = typeof knownCapabilities[number];
export type Capability = string; // Unknown advertised capabilities are additive.
export type Theme = 'Light' | 'Dark' | 'Default';

export interface ProtocolRange { protocol?: number; minProtocol?: number }

/**
 * Handshake rule (README "Handshake"): peers can talk when each side's newest version is at least the
 * other's oldest. Missing/nonpositive `protocol` is legacy v1; missing `minProtocol` equals `protocol`.
 */
export function isCompatible(peer: ProtocolRange,
    local: Required<ProtocolRange> = { protocol: protocolVersion, minProtocol: minProtocolVersion }): boolean {
    const newest = (range: ProtocolRange) => range.protocol !== undefined && range.protocol > 0 ? range.protocol : 1;
    const oldest = (range: ProtocolRange) => range.minProtocol !== undefined && range.minProtocol > 0
        ? Math.min(range.minProtocol, newest(range)) : newest(range);
    return newest(peer) >= oldest(local) && newest(local) >= oldest(peer);
}

interface Size {
    width?: number;
    height?: number;
    scale?: number;
}

/** Design-surface zoom/scroll. Sent by the surface as `View`; echoed back in `EnterNative.view`. */
export interface ViewState {
    type?: 'View';
    fit: boolean;
    zoom: number;
    offsetX: number;
    offsetY: number;
}

export interface Hello {
    type: 'Hello';
    client?: string;
    caps?: Capability[];
    protocol?: number;
    minProtocol?: number;
    /** Per-launch secret from `SURFACE_AUTH_TOKEN`; required when the surface was launched with one. */
    token?: string;
}
export interface LoadXaml extends Size { type: 'LoadXaml'; xaml: string; sampleData?: boolean; documentPath?: string | null }
export interface UpdateXaml { type: 'UpdateXaml'; xaml: string; sampleData?: boolean; documentPath?: string | null }
export interface Resize extends Size { type: 'Resize' }
export interface EnterNative extends Size {
    type: 'EnterNative';
    xaml: string;
    sampleData?: boolean;
    /** XAML file being previewed (sticky); "" or null clears it, absent keeps it. */
    documentPath?: string | null;
    /** Final pane size in device pixels, so the canvas fits before reparenting. */
    paneWidthPx?: number;
    paneHeightPx?: number;
    /** Zoom/scroll to restore; absent = zoom to fit. */
    view?: ViewState;
}
export interface ExitNative { type: 'ExitNative' }
export interface Ping { type: 'Ping' }
export interface SetMode { type: 'SetMode'; design?: boolean }
export interface SetShowBounds { type: 'SetShowBounds'; show?: boolean }
export interface SelectByPath { type: 'SelectByPath'; path?: string | null }
/** Test-only command; coordinates are artboard/host DIPs. */
export interface PickAt { type: 'PickAt'; x: number; y: number }
export interface SetProperty {
    type: 'SetProperty';
    id: number;
    name: string;
    value?: string | null;
}
/** Live theme change. Applies immediately in native mode (silent); re-renders a Frame/Error in frame mode when loaded. */
export interface SetTheme { type: 'SetTheme'; theme?: Theme }
export interface SetCanvasSize { type: 'SetCanvasSize'; width?: number; height?: number }

export type ClientMessage = Hello | LoadXaml | UpdateXaml | Resize | EnterNative
    | ExitNative | Ping | SetMode | SetShowBounds | SelectByPath | PickAt | SetProperty | SetTheme | SetCanvasSize;

/** Optional fidelity hints attached to render/host replies (Frame, Hwnd, and renderer Error). */
export interface FidelityHints {
    missingKeys?: string[];
    unmappedTypes?: string[];
    placeholderTypes?: string[];
    placeholderReasons?: string[];
    newerTypes?: string[];
    designValuesSkipped?: boolean;
}

/** `wasdk` is the Windows App SDK version the surface binary was built against. */
export interface Ready { type: 'Ready'; protocol: number; minProtocol?: number; caps: Capability[]; wasdk: string }
export interface Frame extends FidelityHints {
    type: 'Frame';
    format: 'png';
    width: number;
    height: number;
    dipWidth: number;
    dipHeight: number;
    data: string;
}
/** `protocol`: the Hello was rejected (no shared version); fatal for this process, sent instead of Ready. */
export type KnownErrorPhase = 'parse' | 'activation' | 'render' | 'nonpage' | 'protocol';
export interface ErrorMessage extends FidelityHints {
    type: 'Error';
    phase: string; // Display unknown phases rather than treating them as malformed.
    message: string;
    line?: number | null;
    column?: number | null;
    notDesignable?: boolean;
}
export interface Hwnd extends FidelityHints {
    type: 'Hwnd';
    /** JSON signed Int64; JS consumers must reject values outside the safe integer range. */
    hwnd: number;
    dipWidth: number;
    dipHeight: number;
    pixelWidth: number;
    pixelHeight: number;
    scale: number;
}
export interface NativeExited { type: 'NativeExited' }
export interface Pong { type: 'Pong' }
export interface Selected {
    type: 'Selected';
    id: number;
    elementType: string;
    name?: string | null;
    path?: string | null;
    x: number;
    y: number;
    w: number;
    h: number;
}
export interface PropItem {
    name: string;
    category: string;
    type: string;
    value: string;
    readOnly: boolean;
    options?: string[] | null;
}
export interface ElementProps { type: 'ElementProps'; id: number; props: PropItem[] }
export interface ContentProps { type: 'ContentProps'; map: Record<string, string> }
/** Zoom/scroll changed in the native preview surface; the client stores it to carry across process swaps. */
export interface View extends ViewState { type: 'View' }
/** User chose a canvas size preset/custom size from the surface's viewport pill (<= 0 means Auto). */
export interface CanvasSize { type: 'CanvasSize'; width: number; height: number }
/** User invoked an action from the surface's element selection/context menu (e.g. "properties" or "openXaml"). */
export interface ElementAction { type: 'ElementAction'; action: string; path?: string | null }
export type ServerMessage = Ready | Frame | ErrorMessage | Hwnd | NativeExited | Pong
    | Selected | ElementProps | ContentProps | View | CanvasSize | ElementAction;
export type WireMessage = ClientMessage | ServerMessage;
