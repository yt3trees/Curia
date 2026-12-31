using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Curia.Models;
using Curia.Services;

namespace Curia.Mac.Services;

/// <summary>
/// Carbon の RegisterEventHotKey を使うグローバルホットキー。アクセシビリティなどの権限は要らない。
/// Carbon の API はスレッドセーフではないので、UI (メイン) スレッドから呼ぶ。macOS 以外では何もしない。
/// </summary>
public sealed class MacHotkeyService : IHotkeyService
{
    private const uint MainId = 1;
    private const uint CaptureId = 2;
    private const uint PaletteId = 3;

    private readonly HotkeyConfig _config;
    private readonly HotkeyConfig _captureConfig;
    private readonly HotkeyConfig _commandPaletteConfig;
    // ネイティブ側が持つのは関数ポインタだけなので、デリゲートはここで保持する
    private readonly Carbon.EventHandlerProc _handler;
    private IntPtr _handlerRef;
    private IntPtr _mainRef;
    private IntPtr _captureRef;
    private IntPtr _paletteRef;

    public bool IsAttached => _handlerRef != IntPtr.Zero;
    public bool HotkeyRegistered => _mainRef != IntPtr.Zero;
    public bool CaptureHotkeyRegistered => _captureRef != IntPtr.Zero;
    public bool CommandPaletteHotkeyRegistered => _paletteRef != IntPtr.Zero;
    public string HotkeyDisplayText { get; private set; }
    public Func<string, bool>? Recorder { get; set; }
    public Action? OnActivated { get; set; }
    public Action? OnCaptureActivated { get; set; }
    public Action? OnCommandPaletteActivated { get; set; }

    public MacHotkeyService(ConfigService configService)
    {
        _handler = HandleEvent;
        var settings = configService.LoadSettings();
        _config = settings.Hotkey ?? new HotkeyConfig();
        _captureConfig = settings.CaptureHotkey ?? new HotkeyConfig { Modifiers = "Ctrl+Shift", Key = "C" };
        _commandPaletteConfig = settings.CommandPaletteHotkey ?? new HotkeyConfig { Modifiers = "Ctrl+Shift", Key = "K" };
        HotkeyDisplayText = BuildDisplayText(_config.Modifiers, _config.Key);
    }

    public void Register()
    {
        if (!OperatingSystem.IsMacOS()) return;
        if (_handlerRef == IntPtr.Zero)
        {
            var types = new[] { new Carbon.EventTypeSpec { EventClass = Carbon.EventClassKeyboard, EventKind = Carbon.EventHotKeyPressed } };
            var status = Carbon.InstallEventHandler(Carbon.GetApplicationEventTarget(),
                Marshal.GetFunctionPointerForDelegate(_handler), (nuint)types.Length, types, IntPtr.Zero, out _handlerRef);
            if (status != Carbon.NoErr)
            {
                Debug.WriteLine($"[MacHotkeyService] InstallEventHandler failed: {status}");
                _handlerRef = IntPtr.Zero;
                return;
            }
        }
        Apply(ref _mainRef, MainId, _config);
        Apply(ref _captureRef, CaptureId, _captureConfig);
        Apply(ref _paletteRef, PaletteId, _commandPaletteConfig);
    }

    public void Unregister()
    {
        Release(ref _mainRef);
        Release(ref _captureRef);
        Release(ref _paletteRef);
    }

    public void ReRegister(string modifiers, string key)
    {
        _config.Modifiers = modifiers;
        _config.Key = key;
        HotkeyDisplayText = BuildDisplayText(modifiers, key);
        if (IsAttached) Apply(ref _mainRef, MainId, _config);
    }

    public void ReRegisterCapture(string modifiers, string key)
    {
        _captureConfig.Modifiers = modifiers;
        _captureConfig.Key = key;
        if (IsAttached) Apply(ref _captureRef, CaptureId, _captureConfig);
    }

    public void ReRegisterCommandPalette(string modifiers, string key)
    {
        _commandPaletteConfig.Modifiers = modifiers;
        _commandPaletteConfig.Key = key;
        if (IsAttached) Apply(ref _paletteRef, PaletteId, _commandPaletteConfig);
    }

    /// <summary>登録し直す。失敗した場合 (知らないキー、アプリ内の重複など) は hotKeyRef が 0 のまま。</summary>
    private static void Apply(ref IntPtr hotKeyRef, uint id, HotkeyConfig config)
    {
        Release(ref hotKeyRef);
        if (ConvertVirtualKey(config.Key) is not { } keyCode) return;

        var hotKeyId = new Carbon.EventHotKeyID { Signature = Carbon.Signature, Id = id };
        var status = Carbon.RegisterEventHotKey(keyCode, ConvertModifiers(config.Modifiers), hotKeyId,
            Carbon.GetApplicationEventTarget(), 0, out var created);
        if (status == Carbon.NoErr) hotKeyRef = created;
        else Debug.WriteLine($"[MacHotkeyService] RegisterEventHotKey({config.Modifiers}+{config.Key}) failed: {status}");
    }

    private static void Release(ref IntPtr hotKeyRef)
    {
        if (hotKeyRef == IntPtr.Zero) return;
        var status = Carbon.UnregisterEventHotKey(hotKeyRef);
        if (status != Carbon.NoErr) Debug.WriteLine($"[MacHotkeyService] UnregisterEventHotKey failed: {status}");
        hotKeyRef = IntPtr.Zero;
    }

    private int HandleEvent(IntPtr callRef, IntPtr inEvent, IntPtr userData)
    {
        // 例外をネイティブ側へ出すとプロセスが落ちる
        try
        {
            var status = Carbon.GetEventParameter(inEvent, Carbon.EventParamDirectObject, Carbon.TypeEventHotKeyID,
                IntPtr.Zero, (nuint)Marshal.SizeOf<Carbon.EventHotKeyID>(), IntPtr.Zero, out var hotKeyId);
            if (status != Carbon.NoErr || hotKeyId.Signature != Carbon.Signature) return Carbon.EventNotHandledErr;

            var id = hotKeyId.Id;
            Dispatcher.UIThread.Post(() => Fire(id));
            return Carbon.NoErr;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MacHotkeyService] handler failed: {ex}");
            return Carbon.EventNotHandledErr;
        }
    }

    private void Fire(uint id)
    {
        var (config, action) = id switch
        {
            MainId => (_config, OnActivated),
            CaptureId => (_captureConfig, OnCaptureActivated),
            PaletteId => (_commandPaletteConfig, OnCommandPaletteActivated),
            _ => (null, null),
        };
        if (config == null) return;
        if (Recorder?.Invoke(BuildDisplayText(config.Modifiers, config.Key)) == true) return;
        action?.Invoke();
    }

    private static uint ConvertModifiers(string modifiers)
    {
        uint result = 0;
        var parts = modifiers.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            result |= part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => Carbon.ControlKey,
                "ALT" => Carbon.OptionKey,
                "SHIFT" => Carbon.ShiftKey,
                "WIN" or "WINDOWS" => Carbon.CmdKey,
                _ => 0u,
            };
        }
        return result;
    }

    // kVK_* (HIToolbox/Events.h)。文字ではなくキーの位置を表し、値は ANSI (US) 配列が基準
    private static uint? ConvertVirtualKey(string key) => key.ToUpperInvariant() switch
    {
        "A" => 0x00, "B" => 0x0B, "C" => 0x08, "D" => 0x02, "E" => 0x0E, "F" => 0x03, "G" => 0x05,
        "H" => 0x04, "I" => 0x22, "J" => 0x26, "K" => 0x28, "L" => 0x25, "M" => 0x2E, "N" => 0x2D,
        "O" => 0x1F, "P" => 0x23, "Q" => 0x0C, "R" => 0x0F, "S" => 0x01, "T" => 0x11, "U" => 0x20,
        "V" => 0x09, "W" => 0x0D, "X" => 0x07, "Y" => 0x10, "Z" => 0x06,
        "0" => 0x1D, "1" => 0x12, "2" => 0x13, "3" => 0x14, "4" => 0x15,
        "5" => 0x17, "6" => 0x16, "7" => 0x1A, "8" => 0x1C, "9" => 0x19,
        "F1" => 0x7A, "F2" => 0x78, "F3" => 0x63, "F4" => 0x76, "F5" => 0x60, "F6" => 0x61,
        "F7" => 0x62, "F8" => 0x64, "F9" => 0x65, "F10" => 0x6D, "F11" => 0x67, "F12" => 0x6F,
        "SPACE" => 0x31,
        "TAB" => 0x30,
        "ESC" or "ESCAPE" => 0x35,
        _ => null,
    };

    private static string BuildDisplayText(string modifiers, string key)
        => string.IsNullOrWhiteSpace(modifiers) ? key : $"{modifiers}+{key}";

    /// <summary>Carbon (HIToolbox)。OSStatus は SInt32、ItemCount と ByteCount は unsigned long。</summary>
    private static class Carbon
    {
        private const string Lib = "/System/Library/Frameworks/Carbon.framework/Carbon";

        public const int NoErr = 0;
        public const int EventNotHandledErr = -9874;
        public const uint EventClassKeyboard = 0x6B657962;      // 'keyb'
        public const uint EventHotKeyPressed = 5;
        public const uint EventParamDirectObject = 0x2D2D2D2D;  // '----'
        public const uint TypeEventHotKeyID = 0x686B6964;       // 'hkid'
        public const uint Signature = 0x43757261;               // 'Cura'
        public const uint CmdKey = 1 << 8;
        public const uint ShiftKey = 1 << 9;
        public const uint OptionKey = 1 << 11;
        public const uint ControlKey = 1 << 12;

        [StructLayout(LayoutKind.Sequential)]
        public struct EventTypeSpec
        {
            public uint EventClass;
            public uint EventKind;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct EventHotKeyID
        {
            public uint Signature;
            public uint Id;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int EventHandlerProc(IntPtr callRef, IntPtr inEvent, IntPtr userData);

        [DllImport(Lib)]
        public static extern IntPtr GetApplicationEventTarget();

        [DllImport(Lib)]
        public static extern int InstallEventHandler(IntPtr target, IntPtr handler, nuint numTypes,
            [In] EventTypeSpec[] types, IntPtr userData, out IntPtr handlerRef);

        [DllImport(Lib)]
        public static extern int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyID hotKeyId,
            IntPtr target, uint options, out IntPtr hotKeyRef);

        [DllImport(Lib)]
        public static extern int UnregisterEventHotKey(IntPtr hotKeyRef);

        [DllImport(Lib)]
        public static extern int GetEventParameter(IntPtr inEvent, uint name, uint desiredType,
            IntPtr actualType, nuint bufferSize, IntPtr actualSize, out EventHotKeyID data);
    }
}
