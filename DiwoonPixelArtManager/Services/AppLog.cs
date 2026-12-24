using System.IO;
using System.Text.RegularExpressions;

namespace DiwoonPixelArtManager.Services;

/// <summary>
/// Plain-text log in the data folder (app.log), kept small, to diagnose connection and sensor problems.
/// Network and Bluetooth addresses and the user's folder are taken out of every line, error messages included.
/// </summary>
public static partial class AppLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly string LogPath = Path.Combine(AppPaths.DataFolder, "app.log");
    private static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly object Gate = new();

    // Lines that could not be written because another program had the file open; they go out with the next one.
    private const int MaxPendingChars = 64 * 1024;
    private static string _pending = "";

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (_pending.Length > MaxPendingChars) _pending = "";
            _pending += $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {Redact(message)}{Environment.NewLine}";
            try
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxBytes)
                    File.Move(LogPath, LogPath + ".old", overwrite: true);
                File.AppendAllText(LogPath, _pending);
                _pending = "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never break the app.
            }
        }
    }

    /// <summary>One line, for failures that are part of normal use (display off, file in use).</summary>
    public static void Write(string context, Exception ex) =>
        Write($"{context}: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message.ReplaceLineEndings(" ")}");

    /// <summary>With the inner errors and the stack, for failures nobody expected.</summary>
    public static void WriteDetailed(string context, Exception ex) =>
        Write($"{context} (0x{ex.HResult:X8}):{Environment.NewLine}{ex}");

    internal static string Redact(string text)
    {
        if (UserFolder.Length > 0) text = text.Replace(UserFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return BluetoothAddress().Replace(IpAddress().Replace(text, "[address]"), "[address]");
    }

    [GeneratedRegex(@"(?<!Version=|\d|\.)(?!127\.)\d{1,3}(\.\d{1,3}){3}(?![\d.]\d)")]
    private static partial Regex IpAddress();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b|\b[0-9A-Fa-f]{12}\b")]
    private static partial Regex BluetoothAddress();
}
