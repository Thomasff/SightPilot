using System.Runtime.InteropServices;

namespace SightPilot.Agent.Desktop;

// The parts of UIAutomationCore.dll used here. The order of the methods is that of the type library, and those not used only keep
// their place. To use another one, give its line the real signature.

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Rect(int Left, int Top, int Right, int Bottom);

[ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomation {
    void _0();   // CompareElements
    void _1();   // CompareRuntimeIds
    void _2();   // GetRootElement
    IUIAutomationElement ElementFromHandle(nint hwnd);
    void _4();   // ElementFromPoint
    IUIAutomationElement? GetFocusedElement();
    void _6();   // GetRootElementBuildCache
    IUIAutomationElement ElementFromHandleBuildCache(nint hwnd, IUIAutomationCacheRequest request);
    void _8();   // ElementFromPointBuildCache
    void _9();   // GetFocusedElementBuildCache
    void _10();   // CreateTreeWalker
    IUIAutomationTreeWalker ControlViewWalker();
    void _12();   // ContentViewWalker
    void _13();   // RawViewWalker
    void _14();   // RawViewCondition
    nint ControlViewCondition();
    void _16();   // ContentViewCondition
    IUIAutomationCacheRequest CreateCacheRequest();
    void _18();   // CreateTrueCondition
    void _19();   // CreateFalseCondition
    IUIAutomationCondition CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value);
    void _21();   // CreatePropertyConditionEx
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition one, IUIAutomationCondition two);
    void _23();   // CreateAndConditionFromArray
    void _24();   // CreateAndConditionFromNativeArray
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition one, IUIAutomationCondition two);
    void _26();   // CreateOrConditionFromArray
    void _27();   // CreateOrConditionFromNativeArray
    void _28();   // CreateNotCondition
    void _29();   // AddAutomationEventHandler
    void _30();   // RemoveAutomationEventHandler
    void _31();   // AddPropertyChangedEventHandlerNativeArray
    void _32();   // AddPropertyChangedEventHandler
    void _33();   // RemovePropertyChangedEventHandler
    void _34();   // AddStructureChangedEventHandler
    void _35();   // RemoveStructureChangedEventHandler
    void AddFocusChangedEventHandler(IUIAutomationCacheRequest? request, IUIAutomationFocusChangedEventHandler handler);
}

[ComImport, Guid("34723AFF-0C9D-49D0-9896-7AB52DF8CD8A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomation2 {
    void _0();   // CompareElements
    void _1();   // CompareRuntimeIds
    void _2();   // GetRootElement
    IUIAutomationElement ElementFromHandle(nint hwnd);
    void _4();   // ElementFromPoint
    IUIAutomationElement? GetFocusedElement();
    void _6();   // GetRootElementBuildCache
    IUIAutomationElement ElementFromHandleBuildCache(nint hwnd, IUIAutomationCacheRequest request);
    void _8();   // ElementFromPointBuildCache
    void _9();   // GetFocusedElementBuildCache
    void _10();   // CreateTreeWalker
    IUIAutomationTreeWalker ControlViewWalker();
    void _12();   // ContentViewWalker
    void _13();   // RawViewWalker
    void _14();   // RawViewCondition
    nint ControlViewCondition();
    void _16();   // ContentViewCondition
    IUIAutomationCacheRequest CreateCacheRequest();
    void _18();   // CreateTrueCondition
    void _19();   // CreateFalseCondition
    IUIAutomationCondition CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value);
    void _21();   // CreatePropertyConditionEx
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition one, IUIAutomationCondition two);
    void _23();   // CreateAndConditionFromArray
    void _24();   // CreateAndConditionFromNativeArray
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition one, IUIAutomationCondition two);
    void _26();   // CreateOrConditionFromArray
    void _27();   // CreateOrConditionFromNativeArray
    void _28();   // CreateNotCondition
    void _29();   // AddAutomationEventHandler
    void _30();   // RemoveAutomationEventHandler
    void _31();   // AddPropertyChangedEventHandlerNativeArray
    void _32();   // AddPropertyChangedEventHandler
    void _33();   // RemovePropertyChangedEventHandler
    void _34();   // AddStructureChangedEventHandler
    void _35();   // RemoveStructureChangedEventHandler
    void AddFocusChangedEventHandler(IUIAutomationCacheRequest? request, IUIAutomationFocusChangedEventHandler handler);
    void _37();   // RemoveFocusChangedEventHandler
    void _38();   // RemoveAllEventHandlers
    void _39();   // IntNativeArrayToSafeArray
    void _40();   // IntSafeArrayToNativeArray
    void _41();   // RectToVariant
    void _42();   // VariantToRect
    void _43();   // SafeArrayToRectNativeArray
    void _44();   // CreateProxyFactoryEntry
    void _45();   // ProxyFactoryMapping
    void _46();   // GetPropertyProgrammaticName
    void _47();   // GetPatternProgrammaticName
    void _48();   // PollForPotentialSupportedPatterns
    void _49();   // PollForPotentialSupportedProperties
    void _50();   // CheckNotSupported
    void _51();   // ReservedNotSupportedValue
    void _52();   // ReservedMixedAttributeValue
    void _53();   // ElementFromIAccessible
    void _54();   // ElementFromIAccessibleBuildCache
    void _55();   // AutoSetFocus
    void _56();   // AutoSetFocus
    uint GetConnectionTimeout();
    void SetConnectionTimeout(uint ms);
    uint GetTransactionTimeout();
    void SetTransactionTimeout(uint ms);
}

[ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationElement {
    void SetFocus();
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)]
    int[]? GetRuntimeId();
    void _2();   // FindFirst
    IUIAutomationElementArray? FindAll(int scope, IUIAutomationCondition condition);
    void _4();   // FindFirstBuildCache
    void _5();   // FindAllBuildCache
    void _6();   // BuildUpdatedCache
    void _7();   // GetCurrentPropertyValue
    void _8();   // GetCurrentPropertyValueEx
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCachedPropertyValue(int property);
    void _10();   // GetCachedPropertyValueEx
    void _11();   // GetCurrentPatternAs
    void _12();   // GetCachedPatternAs
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetCurrentPattern(int pattern);
    void _14();   // GetCachedPattern
    void _15();   // GetCachedParent
    IUIAutomationElementArray? GetCachedChildren();
    void _17();   // CurrentProcessId
    int CurrentControlType();
    void _19();   // CurrentLocalizedControlType
    [return: MarshalAs(UnmanagedType.BStr)]
    string? CurrentName();
    void _21();   // CurrentAcceleratorKey
    void _22();   // CurrentAccessKey
    void _23();   // CurrentHasKeyboardFocus
    void _24();   // CurrentIsKeyboardFocusable
    void _25();   // CurrentIsEnabled
    void _26();   // CurrentAutomationId
    void _27();   // CurrentClassName
    void _28();   // CurrentHelpText
    void _29();   // CurrentCulture
    void _30();   // CurrentIsControlElement
    void _31();   // CurrentIsContentElement
    [return: MarshalAs(UnmanagedType.Bool)]
    bool CurrentIsPassword();
    void _33();   // CurrentNativeWindowHandle
    void _34();   // CurrentItemType
    void _35();   // CurrentIsOffscreen
    void _36();   // CurrentOrientation
    void _37();   // CurrentFrameworkId
    void _38();   // CurrentIsRequiredForForm
    void _39();   // CurrentItemStatus
    [PreserveSig]
    int CurrentBoundingRectangle(out Rect rect);   // below 0: the control is gone
    void _41();   // CurrentLabeledBy
    void _42();   // CurrentAriaRole
    void _43();   // CurrentAriaProperties
    void _44();   // CurrentIsDataValidForForm
    void _45();   // CurrentControllerFor
    void _46();   // CurrentDescribedBy
    void _47();   // CurrentFlowsTo
    void _48();   // CurrentProviderDescription
    void _49();   // CachedProcessId
    void _50();   // CachedControlType
    void _51();   // CachedLocalizedControlType
    void _52();   // CachedName
    void _53();   // CachedAcceleratorKey
    void _54();   // CachedAccessKey
    void _55();   // CachedHasKeyboardFocus
    void _56();   // CachedIsKeyboardFocusable
    void _57();   // CachedIsEnabled
    void _58();   // CachedAutomationId
    void _59();   // CachedClassName
    void _60();   // CachedHelpText
    void _61();   // CachedCulture
    void _62();   // CachedIsControlElement
    void _63();   // CachedIsContentElement
    void _64();   // CachedIsPassword
    void _65();   // CachedNativeWindowHandle
    void _66();   // CachedItemType
    void _67();   // CachedIsOffscreen
    void _68();   // CachedOrientation
    void _69();   // CachedFrameworkId
    void _70();   // CachedIsRequiredForForm
    void _71();   // CachedItemStatus
    Rect CachedBoundingRectangle();
}

[ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationElementArray {
    int Length();
    IUIAutomationElement GetElement(int index);
}

[ComImport, Guid("B32A92B5-BC25-4078-9C08-D7EE95C48E03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationCacheRequest {
    void AddProperty(int property);
    void _1();   // AddPattern
    void _2();   // Clone
    void _3();   // TreeScope
    void SetTreeScope(int scope);
    void _5();   // TreeFilter
    void SetTreeFilter(nint condition);
}

[ComImport, Guid("32EBA289-3583-42C9-9C59-3B6D9A1E9B6A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextPattern {
    void _0();   // RangeFromPoint
    void _1();   // RangeFromChild
    IUIAutomationTextRangeArray? GetSelection();
    void _3();   // GetVisibleRanges
    IUIAutomationTextRange DocumentRange();
}

[ComImport, Guid("A543CC6A-F4AE-494B-8239-C814481187A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextRange {
    IUIAutomationTextRange Clone();
    void _1();   // Compare
    void _2();   // CompareEndpoints
    void _3();   // ExpandToEnclosingUnit
    void _4();   // FindAttribute
    IUIAutomationTextRange? FindText([MarshalAs(UnmanagedType.BStr)] string text, [MarshalAs(UnmanagedType.Bool)] bool backward, [MarshalAs(UnmanagedType.Bool)] bool ignoreCase);
    void _6();   // GetAttributeValue
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)]
    double[]? GetBoundingRectangles();   // left, top, width and height of each line
    void _8();   // GetEnclosingElement
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetText(int most);
    void _10();   // Move
    void _11();   // MoveEndpointByUnit
    void MoveEndpointByRange(int mine, IUIAutomationTextRange range, int its);
    void Select();
}

[ComImport, Guid("CE4AE76A-E717-4C98-81EA-47371D028EB6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTextRangeArray {
    int Length();
    IUIAutomationTextRange GetElement(int index);
}

[ComImport, Guid("C270F6B5-5C69-4290-9745-7A7F97169468"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationFocusChangedEventHandler {
    void HandleFocusChangedEvent(IUIAutomationElement? sender);
}

[ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationCondition;

[ComImport, Guid("4042C624-389C-4AFC-A630-9DF854A541FC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationTreeWalker {
    IUIAutomationElement? GetParentElement(IUIAutomationElement element);
}

[ComImport, Guid("A8EFA66A-0FDA-421A-9194-38021F3578EA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationSelectionItemPattern {
    void Select();
}

[ComImport, Guid("FB377FBE-8EA6-46D5-9C73-6499642D3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IUIAutomationInvokePattern {
    void Invoke();
}

public static class Uia {
    /// <summary>What Python has as COMError. .NET has exceptions of their own for some of its numbers, such as TimeoutException
    /// for a program that does not answer.</summary>
    public static bool Failed(Exception e) => e is COMException or TimeoutException or InvalidOperationException or ArgumentException
        or NotImplementedException or UnauthorizedAccessException or InvalidCastException or NullReferenceException;

    public static IUIAutomation2 Create() =>
        (IUIAutomation2)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("E22AD333-B25F-460C-83D0-0581107395C9"))!)!;
}
