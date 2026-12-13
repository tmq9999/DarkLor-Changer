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
        ["Btn_InspectKeybox"] = ("Kiểm tra Keybox", "Inspect Keybox"),
        ["Btn_ClearKeybox"] = ("Xóa Keybox", "Clear Keybox"),
        ["Lbl_SdkMode"] = ("Chế độ SDK", "SDK mode"),
        ["Lbl_ProxyStatus"] = ("Proxy", "Proxy"),
        ["Lbl_WipeMode"] = ("Chế độ xóa", "Wipe mode"),
        ["Lbl_ApiStatus"] = ("API chưa chạy", "API stopped"),
        ["Msg_Ready"] = ("Sẵn sàng", "Ready"),
        ["Msg_DeviceBusy"] = ("Thiết bị đang bận", "Device busy"),
        ["Btn_Refresh"] = ("Làm mới", "Refresh"),
        ["Lbl_ApiRunning"] = ("API đang chạy", "API running"),
        ["Outcome_Verified"] = ("Đã xác minh", "Verified"),
        ["Outcome_Unverified"] = ("Chưa xác minh", "Unverified"),
        ["Outcome_Accepted"] = ("Đã nhận lệnh", "Accepted"),
        ["Outcome_Failed"] = ("Thất bại", "Failed"),
        ["Msg_BackupDisabled"] = ("Sao lưu/Khôi phục tạm khóa (chưa xác minh trên thiết bị)", "Backup/Restore disabled (unverified on device)"),
        ["Step_GenerateProfile"] = ("Đang tạo hồ sơ...", "Generating profile..."),
        ["Step_Connect"] = ("Đang kết nối daemon...", "Connecting to daemon..."),
        ["Step_ApplyReboot"] = ("Đang ghi hồ sơ & khởi động lại...", "Applying profile & rebooting..."),
        ["Step_VerifyStatus"] = ("Đang đọc lại STATUS...", "Verifying STATUS..."),
        ["Step_VerifyEarlyInit"] = ("Đang kiểm tra EARLY_INIT...", "Verifying EARLY_INIT..."),
        ["Step_VerifyIdentity"] = ("Đang đối chiếu danh tính...", "Verifying identity..."),
    };

    public static string Get(string key, string culture)
    {
        if (!Table.TryGetValue(key, out var entry)) return key;
        return culture.StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? entry.Vi : entry.En;
    }

    public static string Get(string key) => Get(key, CurrentCulture);
}
