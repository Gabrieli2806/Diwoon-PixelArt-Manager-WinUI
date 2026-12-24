using System.Text.Json;
using System.Text.Json.Serialization;
using DiwoonPixelArtManager.Models;
using Microsoft.UI.Dispatching;

namespace DiwoonPixelArtManager.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // Declared after JsonOptions: static fields initialize in order, and the constructor reads files with those options.
    public static SettingsService Instance { get; } = new();

    private readonly DataFile<AppSettings> _file = new("settings.json", JsonOptions);
    private DispatcherQueue? _uiQueue;

    public AppSettings Settings { get; }

    /// <summary>Always raised on the UI thread, whichever thread saved.</summary>
    public event Action? SettingsChanged;

    private SettingsService()
    {
        Settings = _file.Load();
    }

    /// <summary>Call once from the UI thread at start.</summary>
    public void AttachToUiThread() => _uiQueue = DispatcherQueue.GetForCurrentThread();

    public void Save()
    {
        _file.Save(Settings);
        if (_uiQueue is null || _uiQueue.HasThreadAccess)
            SettingsChanged?.Invoke();
        else
            _uiQueue.TryEnqueue(() => SettingsChanged?.Invoke());
    }
}
