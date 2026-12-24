using System.Text.Json;
using DiwoonPixelArtManager.Models;
using DiwoonPixelArtManager.Services;

namespace DiwoonPixelArtManager.Tests;

public sealed class DataFileTests : IDisposable
{
    private readonly string _name = $"{Guid.NewGuid():N}.json";
    private string FilePath => Path.Combine(AppPaths.DataFolder, _name);
    private DataFile<List<string>> Open() => new(_name, JsonSerializerOptions.Default);

    public void Dispose() => DataFileProblems.Set(_name, DataFileProblem.None);

    private DataFileProblem Problem => DataFileProblems.Current.FirstOrDefault(p => p.File == _name).Problem;

    private static FileStream Lock(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public void A_file_in_use_is_not_written_over_and_is_reported()
    {
        File.WriteAllText(FilePath, """["mine"]""");
        var file = Open();
        using (Lock(FilePath)) Assert.Empty(file.Load());
        Assert.Equal(DataFileProblem.NotRead, Problem);

        file.Save(["other"]);
        Assert.Equal("""["mine"]""", File.ReadAllText(FilePath));
        Assert.Equal(["mine"], Open().Load());
    }

    [Fact]
    public void A_damaged_file_is_kept_as_a_copy()
    {
        File.WriteAllText(FilePath, "[\"mi");
        var file = Open();
        Assert.Empty(file.Load());
        Assert.Equal(DataFileProblem.Damaged, Problem);
        file.Save(["new"]);
        Assert.Equal("[\"mi", File.ReadAllText(FilePath + ".bad"));
        Assert.Equal(["new"], Open().Load());
    }

    [Fact]
    public void A_damaged_file_that_cannot_be_copied_is_not_written_over()
    {
        File.WriteAllText(FilePath, "[\"mi");
        File.WriteAllText(FilePath + ".bad", "");
        var file = Open();
        using (Lock(FilePath + ".bad")) file.Load();
        file.Save(["new"]);
        Assert.Equal("[\"mi", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_save_that_fails_does_not_throw_and_the_next_one_includes_it()
    {
        var file = Open();
        file.Save(["1"]);
        using (Lock(FilePath)) file.Save(["1", "2"]);
        Assert.Equal(DataFileProblem.NotSaved, Problem);
        file.Save(["1", "2", "3"]);
        Assert.Equal(DataFileProblem.None, Problem);
        Assert.Equal(["1", "2", "3"], Open().Load());
    }

    /// <summary>The services read their files when they are created, which is the start of the app.</summary>
    [Theory] // 1.14
    [InlineData(typeof(SettingsService), "settings.json", """{ "SlideshowSeconds": 77 }""")]
    [InlineData(typeof(LibraryService), "library.json", """[{ "Path": "C:\\mine.png" }]""")]
    public void The_app_starts_with_its_files_in_use_and_keeps_them(Type service, string name, string content)
    {
        // The ones the other tests share must not be created while the files are in use.
        _ = (SettingsService.Instance, LibraryService.Instance);
        var path = Path.Combine(AppPaths.DataFolder, name);
        File.WriteAllText(path, content);
        try
        {
            object instance;
            using (Lock(path)) instance = Activator.CreateInstance(service, nonPublic: true)!;
            if (instance is SettingsService settings) settings.Save();
            else ((LibraryService)instance).Remove([new LibraryItem { Path = "" }]);
            Assert.Equal(content, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            DataFileProblems.Set(name, DataFileProblem.None);
        }
    }
}
