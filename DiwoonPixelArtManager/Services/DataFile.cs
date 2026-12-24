using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace DiwoonPixelArtManager.Services;

public enum DataFileProblem
{
    None,

    /// <summary>The file is there but cannot be read now, for example because another program has it open. It is not written over.</summary>
    NotRead,

    /// <summary>The content is not valid. A copy was kept and the app started again from nothing.</summary>
    Damaged,

    /// <summary>The last change is only in memory. The next one that can be saved includes it.</summary>
    NotSaved
}

/// <summary>What is wrong with the user's files, so the window can say it.</summary>
public static class DataFileProblems
{
    private static readonly ConcurrentDictionary<string, DataFileProblem> Problems = new();

    /// <summary>Raised on any thread.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<(string File, DataFileProblem Problem)> Current =>
        Problems.Where(p => p.Value != DataFileProblem.None).OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToList();

    public static void Set(string file, DataFileProblem problem)
    {
        var before = Problems.GetValueOrDefault(file);
        Problems[file] = problem;
        if (before != problem) Changed?.Invoke();
    }
}

/// <summary>
/// One JSON file of the user's data. A file that could not be read is never written over in that run: what it holds is
/// the user's, and the app only has the defaults.
/// </summary>
public sealed class DataFile<T>(string name, JsonSerializerOptions options) where T : class, new()
{
    private readonly string _path = Path.Combine(AppPaths.DataFolder, name);
    private readonly object _gate = new();
    private DataFileProblem _problem;

    public T Load()
    {
        try
        {
            if (!File.Exists(_path)) return new T();
            var text = File.ReadAllText(_path);
            try
            {
                return JsonSerializer.Deserialize<T>(text, options) ?? new T();
            }
            catch (JsonException ex)
            {
                // Starts from nothing instead of blocking the start; the copy keeps what was there.
                File.Copy(_path, _path + ".bad", overwrite: true);
                Report(DataFileProblem.Damaged, ex);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(DataFileProblem.NotRead, ex);
        }
        return new T();
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            if (_problem == DataFileProblem.NotRead) return;
            try
            {
                AppPaths.WriteAllTextSafely(_path, JsonSerializer.Serialize(value, options));
                // The note about a damaged file stays: the user has to know why things are missing.
                if (_problem == DataFileProblem.NotSaved) Report(DataFileProblem.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Report(DataFileProblem.NotSaved, ex);
            }
        }
    }

    private void Report(DataFileProblem problem, Exception? ex = null)
    {
        if (problem == _problem) return;
        _problem = problem;
        if (ex is null) AppLog.Write($"{name}: saved again");
        else AppLog.Write($"{name}: {problem}", ex);
        DataFileProblems.Set(name, problem);
    }
}
