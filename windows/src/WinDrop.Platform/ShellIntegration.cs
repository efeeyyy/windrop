using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinDrop.Platform;

/// <summary>
/// SendTo kısayolu ve otomatik başlangıç (yönetici gerektirmez). Yollar enjekte edilebilir; varsayılanlar gerçek
/// kullanıcı konumlarıdır (<c>%APPDATA%\Microsoft\Windows\SendTo\WinDrop.lnk</c>, <c>HKCU\...\Run</c>,
/// <c>HKCU\...\Explorer\StartupApproved\Run</c>).
/// </summary>
public sealed class ShellIntegration
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>Görev Yöneticisi > Başlangıç'ın devre dışı bırakma kaydını tuttuğu anahtar (değer adı <see cref="RunValueName"/>).</summary>
    public const string DefaultStartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string RunValueName = "WinDrop";

    private readonly string _exePath;
    private readonly string _shortcutPath;
    private readonly string _runKeyPath;
    private readonly string _startupApprovedKeyPath;

    /// <param name="startupApprovedKeyPath">
    /// Verilmezse: <paramref name="runKeyPath"/> da verilmemişse gerçek StartupApproved anahtarı; verilmişse (test) onun altındaki
    /// <c>StartupApproved</c> alt anahtarı (gerçek anahtara yanlışlıkla dokunulmaz; Run anahtarı silinince birlikte gider).
    /// </param>
    public ShellIntegration(string exePath, string? shortcutPath = null, string? runKeyPath = null, string? startupApprovedKeyPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        _exePath = Path.GetFullPath(exePath);
        _shortcutPath = shortcutPath ?? DefaultShortcutPath();
        _runKeyPath = runKeyPath ?? DefaultRunKeyPath;
        _startupApprovedKeyPath = startupApprovedKeyPath
            ?? (runKeyPath is null ? DefaultStartupApprovedKeyPath : runKeyPath + @"\StartupApproved");
    }

    public static string DefaultShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "SendTo", "WinDrop.lnk");

    public string ShortcutPath => _shortcutPath;

    // ---- SendTo ----

    /// <param name="description">Kısayol açıklaması; yerelleştirilmiş metni çağıran verir (Platform arayüz diline bağımlı değil).</param>
    public void CreateSendToShortcut(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Directory.CreateDirectory(Path.GetDirectoryName(_shortcutPath)!);
        WriteShortcut(_shortcutPath, _exePath, "--send", description);
    }

    public bool RemoveSendToShortcut()
    {
        if (!File.Exists(_shortcutPath)) return false;
        File.Delete(_shortcutPath);
        return true;
    }

    public bool IsSendToInstalled => File.Exists(_shortcutPath);

    /// <summary>Kısayolun hedef ve argümanını okur (yoksa null).</summary>
    public static (string Target, string Arguments)? ReadShortcut(string lnkPath) =>
        ReadShortcutFull(lnkPath) is { } r ? (r.Target, r.Arguments) : null;

    /// <summary>Kısayolun hedef, argüman ve açıklamasını okur (yoksa null).</summary>
    public static (string Target, string Arguments, string Description)? ReadShortcutFull(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return null;
        var shell = CreateWScriptShell();
        try
        {
            dynamic sc = shell.CreateShortcut(lnkPath);
            try { return ((string)sc.TargetPath, (string)sc.Arguments, (string)sc.Description); }
            finally { Marshal.FinalReleaseComObject(sc); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void WriteShortcut(string lnkPath, string target, string arguments, string description)
    {
        dynamic shell = CreateWScriptShell();
        try
        {
            dynamic sc = shell.CreateShortcut(lnkPath);
            try
            {
                sc.TargetPath = target;
                sc.Arguments = arguments;
                sc.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
                sc.Description = description;
                sc.IconLocation = target + ",0";
                sc.Save();
            }
            finally { Marshal.FinalReleaseComObject(sc); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static dynamic CreateWScriptShell()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new PlatformNotSupportedException("WScript.Shell kullanılamıyor.");
        return Activator.CreateInstance(type)!;
    }

    // ---- Otomatik başlangıç ----

    public string AutoStartCommand => $"\"{_exePath}\" --hidden";

    public void EnableAutoStart()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true))
            key.SetValue(RunValueName, AutoStartCommand, RegistryValueKind.String);
        // Kullanıcı Görev Yöneticisi'nden devre dışı bırakmışsa ve şimdi Ayarlar'da açıkça açtıysa kaydı sil (Windows yeniden oluşturur).
        using var approved = Registry.CurrentUser.OpenSubKey(_startupApprovedKeyPath, writable: true);
        if (approved?.GetValue(RunValueName) != null) approved.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    public bool DisableAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
        if (key?.GetValue(RunValueName) == null) return false;
        key.DeleteValue(RunValueName);
        return true;
    }

    /// <summary>Run değeri bu uygulamayı gösteriyor VE Görev Yöneticisi > Başlangıç'ta devre dışı bırakılmamış.</summary>
    public bool IsAutoStartEnabled
    {
        get
        {
            using (var key = Registry.CurrentUser.OpenSubKey(_runKeyPath))
            {
                if (key?.GetValue(RunValueName) is not string s || !string.Equals(s, AutoStartCommand, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return !IsDisabledInStartupApproved();
        }
    }

    /// <summary>
    /// <c>StartupApproved\Run</c> değeri REG_BINARY; ilk baytın en düşük biti 1 (0x03, 0x07 ...) = devre dışı, 0 (0x02, 0x06 ...) = etkin.
    /// Değer yoksa ya da biçimi beklenmedikse etkin sayılır.
    /// </summary>
    private bool IsDisabledInStartupApproved()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_startupApprovedKeyPath);
        return key?.GetValue(RunValueName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
    }

    /// <summary>Ayarlardaki istenen durumu uygular.</summary>
    public void Apply(AppSettings settings, string sendToDescription)
    {
        if (settings.SendToEnabled) CreateSendToShortcut(sendToDescription); else RemoveSendToShortcut();
        if (settings.AutoStartEnabled) EnableAutoStart(); else DisableAutoStart();
    }
}
