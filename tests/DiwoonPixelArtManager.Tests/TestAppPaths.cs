// The services share singletons and one data folder, so the tests run one after another.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace DiwoonPixelArtManager.Services;

/// <summary>Takes the place of the app's AppPaths: settings, library and log go to a new temporary folder.</summary>
public static class AppPaths
{
    public static string DataFolder { get; } = Directory.CreateTempSubdirectory("diwoon-tests-").FullName;

    static AppPaths() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        try { Directory.Delete(DataFolder, recursive: true); } catch (IOException) { }
    };

    public static void WriteAllTextSafely(string path, string contents) => File.WriteAllText(path, contents);
}
