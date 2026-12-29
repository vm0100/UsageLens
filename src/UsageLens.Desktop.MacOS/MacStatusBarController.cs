using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Platform;
using Avalonia.Threading;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.MacOS;

/// <summary>
/// 原生 macOS AppKit NSStatusItem 桥接（纯离线、零第三方依赖、NativeAOT 兼容）：
/// - 左键松开图标：读取图标实时屏幕锚点并切换悬浮窗（自动跟随图标与当前显示器）
/// - 右键/Ctrl+左键松开图标：延后到主循环下一拍弹出原生 NSMenu，避免嵌套跟踪循环吞事件
/// - 动态切换 NSApplicationActivationPolicy（默认 Accessory 隐藏 Dock 图标，开主面板切 Regular）
/// </summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacStatusBarController : IDisposable
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string SystemLib = "/usr/lib/libSystem.B.dylib";
    private const ulong EventMaskLeftMouseUp = 1UL << 2;
    private const ulong EventMaskRightMouseUp = 1UL << 4;
    private const long EventTypeRightMouseDown = 3;
    private const long EventTypeRightMouseUp = 4;
    private const ulong ModifierFlagControl = 1UL << 18;
    private const ulong PopoverCollectionBehavior = (1UL << 0) | (1UL << 3) | (1UL << 8); // CanJoinAllSpaces | Transient | FullScreenAuxiliary

    private static MacStatusBarController? _active;
    private static nint _targetClass;

    private readonly Action<StatusIconAnchor?> _onTogglePopover;
    private readonly Action _onOpenMainWindow;
    private readonly Action _onRefreshNow;
    private readonly Action _onQuit;

    private readonly nint _clsNSScreen;
    private readonly nint _selWindow;
    private readonly nint _selScreens;
    private readonly nint _selCount;
    private readonly nint _selObjectAtIndex;
    private readonly nint _selFrame;
    private readonly nint _selScreen;
    private readonly nint _selVisibleFrame;

    private nint _statusBar;
    private nint _statusItem;
    private nint _button;
    private nint _target;
    private nint _contextMenu;
    private bool _isMenuOpen;
    private bool _disposed;

    public MacStatusBarController(
        byte[] iconPngBytes,
        string tooltip,
        Action<StatusIconAnchor?> onTogglePopover,
        Action onOpenMainWindow,
        Action onRefreshNow,
        Action onQuit)
    {
        _onTogglePopover = onTogglePopover;
        _onOpenMainWindow = onOpenMainWindow;
        _onRefreshNow = onRefreshNow;
        _onQuit = onQuit;
        _active = this;

        _clsNSScreen = objc_getClass("NSScreen");
        _selWindow = sel_registerName("window");
        _selScreens = sel_registerName("screens");
        _selCount = sel_registerName("count");
        _selObjectAtIndex = sel_registerName("objectAtIndex:");
        _selFrame = sel_registerName("frame");
        _selScreen = sel_registerName("screen");
        _selVisibleFrame = sel_registerName("visibleFrame");

        var targetCls = EnsureTargetClass();
        _target = objc_msgSend_nint(objc_msgSend_nint(targetCls, sel_registerName("alloc")), sel_registerName("init"));

        _statusBar = objc_msgSend_nint(objc_getClass("NSStatusBar"), sel_registerName("systemStatusBar"));
        _statusItem = objc_msgSend_nint_double(_statusBar, sel_registerName("statusItemWithLength:"), -1.0);
        objc_msgSend_nint(_statusItem, sel_registerName("retain"));

        _button = objc_msgSend_nint(_statusItem, sel_registerName("button"));
        if (_button != 0)
        {
            ApplyIcon(iconPngBytes);
            objc_msgSend_void_nint(_button, sel_registerName("setToolTip:"), CreateNSString(tooltip));
            objc_msgSend_void_nint(_button, sel_registerName("setTarget:"), _target);
            objc_msgSend_void_nint(_button, sel_registerName("setAction:"), sel_registerName("onStatusItemClick:"));
            objc_msgSend_long_ulong(_button, sel_registerName("sendActionOn:"), EventMaskLeftMouseUp | EventMaskRightMouseUp);
        }

        _contextMenu = BuildContextMenu();
    }

    public static void SetDockIconVisible(bool visible)
    {
        var nsApp = GetSharedApplication();
        if (nsApp == 0)
        {
            return;
        }

        // 0 = NSApplicationActivationPolicyRegular（显示 Dock 图标）, 1 = Accessory（仅状态栏驻留）
        objc_msgSend_bool_nint(nsApp, sel_registerName("setActivationPolicy:"), visible ? 0 : 1);
        if (visible)
        {
            objc_msgSend_void_bool(nsApp, sel_registerName("activateIgnoringOtherApps:"), true);
        }
    }

    public static void ActivateApp()
    {
        var nsApp = GetSharedApplication();
        if (nsApp != 0)
        {
            objc_msgSend_void_bool(nsApp, sel_registerName("activateIgnoringOtherApps:"), true);
        }
    }

    public static void TrimNativeMemory() => malloc_zone_pressure_relief(0, 0);

    public static void SetApplicationIcon(byte[] pngBytes)
    {
        var nsApp = GetSharedApplication();
        var nsImage = CreateNSImage(pngBytes);
        if (nsApp == 0 || nsImage == 0)
        {
            if (nsImage != 0)
            {
                objc_msgSend_void(nsImage, sel_registerName("release"));
            }
            return;
        }

        objc_msgSend_void_nint(nsApp, sel_registerName("setApplicationIconImage:"), nsImage);
        objc_msgSend_void(nsImage, sel_registerName("release"));
    }

    public static void ConfigurePopoverWindow(IPlatformHandle? handle)
    {
        if (handle is null || handle.Handle == 0 || !string.Equals(handle.HandleDescriptor, "NSWindow", StringComparison.Ordinal))
        {
            return;
        }

        var clearColor = objc_msgSend_nint(objc_getClass("NSColor"), sel_registerName("clearColor"));
        objc_msgSend_void_bool(handle.Handle, sel_registerName("setOpaque:"), false);
        objc_msgSend_void_nint(handle.Handle, sel_registerName("setBackgroundColor:"), clearColor);
        objc_msgSend_void_bool(handle.Handle, sel_registerName("setHasShadow:"), false);
        objc_msgSend_void_ulong(handle.Handle, sel_registerName("setCollectionBehavior:"), PopoverCollectionBehavior);
        objc_msgSend_void_bool(handle.Handle, sel_registerName("setHidesOnDeactivate:"), false);
    }

    public StatusIconAnchor? TryGetAnchor()
    {
        if (_disposed || _button == 0)
        {
            return null;
        }

        var buttonWindow = objc_msgSend_nint(_button, _selWindow);
        if (buttonWindow == 0)
        {
            return null;
        }

        var screens = objc_msgSend_nint(_clsNSScreen, _selScreens);
        if (screens == 0 || objc_msgSend_nuint(screens, _selCount) == 0)
        {
            return null;
        }

        var primaryScreen = objc_msgSend_nint_nuint(screens, _selObjectAtIndex, 0);
        var primaryFrame = GetCGRect(primaryScreen, _selFrame);
        var btnFrame = GetCGRect(buttonWindow, _selFrame);
        var targetScreen = objc_msgSend_nint(buttonWindow, _selScreen);
        if (targetScreen == 0)
        {
            targetScreen = primaryScreen;
        }

        var visibleFrame = GetCGRect(targetScreen, _selVisibleFrame);
        var menuBarBottomPt = primaryFrame.Size.Height - btnFrame.Origin.Y;

        return new StatusIconAnchor(
            btnFrame.Origin.X,
            btnFrame.Size.Width,
            menuBarBottomPt,
            visibleFrame.Origin.X,
            visibleFrame.Size.Width);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (ReferenceEquals(_active, this))
        {
            _active = null;
        }

        if (_button != 0)
        {
            objc_msgSend_void_nint(_button, sel_registerName("setTarget:"), 0);
            objc_msgSend_void_nint(_button, sel_registerName("setAction:"), 0);
            _button = 0;
        }

        if (_statusItem != 0)
        {
            objc_msgSend_void_nint(_statusItem, sel_registerName("setMenu:"), 0);
            if (_statusBar != 0)
            {
                objc_msgSend_void_nint(_statusBar, sel_registerName("removeStatusItem:"), _statusItem);
            }
            objc_msgSend_void(_statusItem, sel_registerName("release"));
            _statusItem = 0;
        }

        if (_contextMenu != 0)
        {
            objc_msgSend_void(_contextMenu, sel_registerName("release"));
            _contextMenu = 0;
        }

        if (_target != 0)
        {
            objc_msgSend_void(_target, sel_registerName("release"));
            _target = 0;
        }
    }

    private void ApplyIcon(byte[] pngBytes)
    {
        var nsImage = CreateNSImage(pngBytes);
        if (nsImage == 0)
        {
            return;
        }

        objc_msgSend_void_CGSize(nsImage, sel_registerName("setSize:"), new CGSize(18, 18));
        objc_msgSend_void_bool(nsImage, sel_registerName("setTemplate:"), true);
        objc_msgSend_void_nint(_button, sel_registerName("setImage:"), nsImage);
        objc_msgSend_void(nsImage, sel_registerName("release"));
    }

    private static nint CreateNSImage(byte[] pngBytes)
    {
        if (pngBytes.Length == 0)
        {
            return 0;
        }

        fixed (byte* ptr = pngBytes)
        {
            var data = objc_msgSend_nint_ptr_nuint(
                objc_getClass("NSData"),
                sel_registerName("dataWithBytes:length:"),
                (nint)ptr,
                (nuint)pngBytes.Length);
            if (data == 0)
            {
                return 0;
            }

            return objc_msgSend_nint_nint(
                objc_msgSend_nint(objc_getClass("NSImage"), sel_registerName("alloc")),
                sel_registerName("initWithData:"),
                data);
        }
    }

    private nint BuildContextMenu()
    {
        var menu = objc_msgSend_nint(
            objc_msgSend_nint(objc_getClass("NSMenu"), sel_registerName("alloc")),
            sel_registerName("init"));

        AddMenuItem(menu, "显示/隐藏悬浮窗", "onMenuTogglePopover:");
        AddMenuItem(menu, "打开完整主面板", "onMenuOpenMain:");
        AddSeparator(menu);
        AddMenuItem(menu, "立即刷新本地数据", "onMenuRefresh:");
        AddSeparator(menu);
        AddMenuItem(menu, "退出 UsageLens", "onMenuQuit:");

        return menu;
    }

    private void AddMenuItem(nint menu, string title, string actionSelectorName)
    {
        var item = objc_msgSend_nint_3(
            objc_msgSend_nint(objc_getClass("NSMenuItem"), sel_registerName("alloc")),
            sel_registerName("initWithTitle:action:keyEquivalent:"),
            CreateNSString(title),
            sel_registerName(actionSelectorName),
            CreateNSString(string.Empty));
        objc_msgSend_void_nint(item, sel_registerName("setTarget:"), _target);
        objc_msgSend_void_nint(menu, sel_registerName("addItem:"), item);
        objc_msgSend_void(item, sel_registerName("release"));
    }

    private static void AddSeparator(nint menu)
    {
        var sep = objc_msgSend_nint(objc_getClass("NSMenuItem"), sel_registerName("separatorItem"));
        objc_msgSend_void_nint(menu, sel_registerName("addItem:"), sep);
    }

    private void HandleStatusItemClick()
    {
        if (_disposed)
        {
            return;
        }

        if (IsRightOrControlClick() && _contextMenu != 0 && _button != 0)
        {
            // 延后到主循环下一拍再弹菜单，彻底脱离 NSControlTrackMouse 跟踪循环，避免 performClick: 吞掉 MouseUp 卡死退出调度
            Dispatcher.UIThread.Post(ShowContextMenu);
            return;
        }

        var anchor = TryGetAnchor();
        Dispatcher.UIThread.Post(() => _onTogglePopover(anchor));
    }

    private void ShowContextMenu()
    {
        if (_disposed || _isMenuOpen || _statusItem == 0 || _contextMenu == 0 || _button == 0)
        {
            return;
        }

        _isMenuOpen = true;
        try
        {
            // 使用 AppKit 标准状态栏菜单挂载模式，确保菜单紧贴菜单栏下缘展开且不出现误滚动箭头
            objc_msgSend_void_nint(_statusItem, sel_registerName("setMenu:"), _contextMenu);
            objc_msgSend_void_nint(_button, sel_registerName("performClick:"), 0);
            if (!_disposed && _statusItem != 0)
            {
                objc_msgSend_void_nint(_statusItem, sel_registerName("setMenu:"), 0);
            }
        }
        finally
        {
            _isMenuOpen = false;
        }
    }

    private static bool IsRightOrControlClick()
    {
        var nsApp = GetSharedApplication();
        if (nsApp == 0)
        {
            return false;
        }

        var currentEvent = objc_msgSend_nint(nsApp, sel_registerName("currentEvent"));
        if (currentEvent == 0)
        {
            return false;
        }

        var eventType = objc_msgSend_long(currentEvent, sel_registerName("type"));
        if (eventType is EventTypeRightMouseDown or EventTypeRightMouseUp)
        {
            return true;
        }

        var flags = objc_msgSend_ulong(currentEvent, sel_registerName("modifierFlags"));
        return (flags & ModifierFlagControl) != 0;
    }

    private static nint GetSharedApplication() =>
        objc_msgSend_nint(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));

    private static nint CreateNSString(string value) =>
        objc_msgSend_nint_utf8(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), value);

    private static CGRect GetCGRect(nint receiver, nint selector)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return objc_msgSend_CGRect(receiver, selector);
        }

        objc_msgSend_stret_CGRect(out var rect, receiver, selector);
        return rect;
    }

    private static nint EnsureTargetClass()
    {
        if (_targetClass != 0)
        {
            return _targetClass;
        }

        var existing = objc_getClass("UsageLensStatusBarTarget");
        if (existing != 0)
        {
            _targetClass = existing;
            return existing;
        }

        var nsObject = objc_getClass("NSObject");
        var cls = objc_allocateClassPair(nsObject, "UsageLensStatusBarTarget", 0);
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> clickPtr = &OnStatusItemClickNative;
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> togglePtr = &OnMenuTogglePopoverNative;
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> openMainPtr = &OnMenuOpenMainNative;
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> refreshPtr = &OnMenuRefreshNative;
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> quitPtr = &OnMenuQuitNative;

        class_addMethod(cls, sel_registerName("onStatusItemClick:"), (nint)clickPtr, "v@:@");
        class_addMethod(cls, sel_registerName("onMenuTogglePopover:"), (nint)togglePtr, "v@:@");
        class_addMethod(cls, sel_registerName("onMenuOpenMain:"), (nint)openMainPtr, "v@:@");
        class_addMethod(cls, sel_registerName("onMenuRefresh:"), (nint)refreshPtr, "v@:@");
        class_addMethod(cls, sel_registerName("onMenuQuit:"), (nint)quitPtr, "v@:@");
        objc_registerClassPair(cls);

        _targetClass = cls;
        return cls;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStatusItemClickNative(nint self, nint cmd, nint sender) =>
        _active?.HandleStatusItemClick();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMenuTogglePopoverNative(nint self, nint cmd, nint sender)
    {
        if (_active is { _disposed: false } ctrl)
        {
            var anchor = ctrl.TryGetAnchor();
            Dispatcher.UIThread.Post(() => ctrl._onTogglePopover(anchor));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMenuOpenMainNative(nint self, nint cmd, nint sender)
    {
        if (_active is { _disposed: false } ctrl)
        {
            Dispatcher.UIThread.Post(ctrl._onOpenMainWindow);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMenuRefreshNative(nint self, nint cmd, nint sender)
    {
        if (_active is { _disposed: false } ctrl)
        {
            Dispatcher.UIThread.Post(ctrl._onRefreshNow);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMenuQuitNative(nint self, nint cmd, nint sender)
    {
        if (_active is { _disposed: false } ctrl)
        {
            Dispatcher.UIThread.Post(ctrl._onQuit);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGPoint(double x, double y)
    {
        public readonly double X = x;
        public readonly double Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGSize(double width, double height)
    {
        public readonly double Width = width;
        public readonly double Height = height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGRect(CGPoint origin, CGSize size)
    {
        public readonly CGPoint Origin = origin;
        public readonly CGSize Size = size;
    }

    [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(ObjCLib, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool class_addMethod(nint cls, nint name, nint imp, string types);

    [LibraryImport(ObjCLib)]
    private static partial void objc_registerClassPair(nint cls);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_void(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_void_nint(nint receiver, nint selector, nint arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_void_bool(nint receiver, nint selector, [MarshalAs(UnmanagedType.U1)] bool arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_void_ulong(nint receiver, nint selector, ulong arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_void_CGSize(nint receiver, nint selector, CGSize arg1);

    [LibraryImport(SystemLib)]
    private static partial void malloc_zone_pressure_relief(nint zone, nuint goal);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool objc_msgSend_bool_nint(nint receiver, nint selector, nint arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial long objc_msgSend_long(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial long objc_msgSend_long_ulong(nint receiver, nint selector, ulong arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial ulong objc_msgSend_ulong(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nuint objc_msgSend_nuint(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint_nuint(nint receiver, nint selector, nuint arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint_double(nint receiver, nint selector, double arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint_nint(nint receiver, nint selector, nint arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint_ptr_nuint(nint receiver, nint selector, nint arg1, nuint arg2);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_nint_3(nint receiver, nint selector, nint arg1, nint arg2, nint arg3);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_msgSend_nint_utf8(nint receiver, nint selector, string arg1);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static partial CGRect objc_msgSend_CGRect(nint receiver, nint selector);

    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend_stret")]
    private static partial void objc_msgSend_stret_CGRect(out CGRect result, nint receiver, nint selector);
}
