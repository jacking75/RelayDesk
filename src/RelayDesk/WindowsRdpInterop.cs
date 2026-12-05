using System.Runtime.InteropServices;

namespace RelayDesk;

internal static class WindowsRdpInterop
{
    internal const string ClientClassId = "{A0C63C30-F08D-4AB4-907C-34905D770C7D}";
    internal static readonly Guid EventsId = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");
}

// These declarations project the members RelayDesk calls on the system mstscax.dll.
// Count gaps in the flattened native interfaces. Each property accessor takes one slot.
[ComImport, Guid("28904001-04B6-436C-A55B-0AF1A0883DC9")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMsRdpClient9
{
    string Server
    {
        [param: MarshalAs(UnmanagedType.BStr)]
        set;
    }
    void _VtblGap1_1();
    string Domain
    {
        [param: MarshalAs(UnmanagedType.BStr)]
        set;
    }
    void _VtblGap2_1();
    string UserName
    {
        [param: MarshalAs(UnmanagedType.BStr)]
        set;
    }
    void _VtblGap3_5();
    short Connected { get; }
    int DesktopWidth { set; get; }
    int DesktopHeight { set; get; }
    void _VtblGap4_11();
    void Connect();
    void Disconnect();
    void _VtblGap5_2();
    int ColorDepth { set; }
    void _VtblGap6_3();
    int ExtendedDisconnectReason { get; }
    void _VtblGap7_12();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetErrorDescription(uint disconnectReason, uint extendedDisconnectReason);
    void _VtblGap8_10();
    IMsRdpClientAdvancedSettings8 AdvancedSettings9
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        get;
    }
    void _VtblGap9_3();
    void UpdateSessionDisplaySettings(
        uint desktopWidth,
        uint desktopHeight,
        uint physicalWidth,
        uint physicalHeight,
        uint orientation,
        uint desktopScaleFactor,
        uint deviceScaleFactor
    );
}

[ComImport, Guid("89ACB528-2557-4D16-8625-226A30E97E9A")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMsRdpClientAdvancedSettings8
{
    void _VtblGap1_28();
    int RDPPort { set; }
    void _VtblGap2_68();
    bool SmartSizing
    {
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }
    void _VtblGap3_34();
    bool EnableAutoReconnect
    {
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }
    void _VtblGap4_7();
    uint AuthenticationLevel { set; }
    void _VtblGap5_25();
    bool EnableCredSspSupport
    {
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }
}

[ComImport, Guid("4F6996D5-D7B1-412C-B0FF-063718566907")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpClientNonScriptable5
{
    string ClearTextPassword
    {
        [param: MarshalAs(UnmanagedType.BStr)]
        set;
    }
    void _VtblGap1_43();
    bool PromptForCredsOnClient
    {
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }
    void _VtblGap2_15();
    bool AllowPromptingForCredentials
    {
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }
}

[ComImport, Guid("2F079C4C-87B2-4AFD-97AB-20CDB43038AE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpClientNonScriptable
{
    void _VtblGap1_9();
    void ResetPassword();
    void _VtblGap2_1();
    void SendKeys(
        int count,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0, ArraySubType = UnmanagedType.I2)]
            short[] released,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[] data
    );
}
