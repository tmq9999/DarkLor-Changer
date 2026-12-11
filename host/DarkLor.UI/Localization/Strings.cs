namespace DarkLor.UI.Localization;

public static class Strings
{
    public static string CurrentCulture { get; set; } = "vi-VN";

    private static readonly Dictionary<string, (string Vi, string En)> Table = new()
    {
        ["Tab_Devices"] = ("Thiết bị & Đổi danh tính", "Devices & Change"),
        ["Tab_Backup"] = ("Sao lưu & Khôi phục", "Backup & Restore"),
        ["Tab_Integrity"] = ("Kiểm tra toàn vẹn", "Integrity Audit"),
        ["Tab_Apps"] = ("Ứng dụng & Kịch bản", "Apps & Scripts"),
        ["Tab_Api"] = ("API & Cài đặt", "API & Settings"),
        ["Btn_Change"] = ("ĐỔI DANH TÍNH", "CHANGE IDENTITY"),
        ["Btn_Backup"] = ("Sao lưu", "Backup"),
        ["Btn_Restore"] = ("Khôi phục", "Restore"),
        ["Btn_Audit"] = ("Tự kiểm tra (5 lớp)", "Self-Audit (5 layers)"),
        ["Btn_Install"] = ("Cài đặt APK/XAPK", "Install APK/XAPK"),
        ["Btn_RunScript"] = ("Chạy kịch bản", "Run Script"),
        ["Btn_ClearProxy"] = ("XÓA PROXY", "CLEAR PROXY"),
        ["Btn_StartApi"] = ("Bật API", "Start API"),
        ["Btn_StopApi"] = ("Tắt API", "Stop API"),
        ["Btn_LoadPif"] = ("Nạp Keybox/PIF", "Load Keybox/PIF"),
        ["Lbl_SdkMode"] = ("Chế độ SDK", "SDK mode"),
        ["Lbl_ProxyStatus"] = ("Proxy", "Proxy"),
        ["Lbl_WipeMode"] = ("Chế độ xóa", "Wipe mode"),
        ["Lbl_ApiStatus"] = ("API chưa chạy", "API stopped"),
        ["Msg_Ready"] = ("Sẵn sàng", "Ready"),
        ["Msg_DeviceBusy"] = ("Thiết bị đang bận", "Device busy"),
        ["Btn_Refresh"] = ("Làm mới", "Refresh"),
        ["Lbl_ApiRunning"] = ("API đang chạy", "API running"),
    };

    public static string Get(string key, string culture)
    {
        if (!Table.TryGetValue(key, out var entry)) return key;
        return culture.StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? entry.Vi : entry.En;
    }

    public static string Get(string key) => Get(key, CurrentCulture);
}
