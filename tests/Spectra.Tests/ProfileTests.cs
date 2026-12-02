using System.IO;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class ProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "spectra-profiles-" + Guid.NewGuid().ToString("N"));
    public ProfileTests() => Environment.SetEnvironmentVariable("SPECTRA_PROFILES_ROOT", _root);
    public void Dispose() { Environment.SetEnvironmentVariable("SPECTRA_PROFILES_ROOT", null); try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Profiles_are_listed_with_the_default_first_and_get_safe_folder_names()
    {
        Assert.Single(Profiles.All());
        var work = Profiles.Add("Work / Office ✨");
        var work2 = Profiles.Add("Work / Office ✨");
        Assert.True(Profiles.ValidId(work.Id));
        Assert.NotEqual(work.Id, work2.Id);
        Assert.Equal(["", work.Id, work2.Id], Profiles.All().Select(p => p.Id));
        Assert.Equal(Path.Combine(_root, "profiles", work.Id), Profiles.FolderOf(work.Id));
        Assert.Equal(Path.Combine(_root, "profile"), Profiles.FolderOf(""));
        Profiles.Update(work with { Name = "Job", Color = "#7AA2FF" });
        Assert.Equal("Job", Profiles.Find(work.Id).Name);
        Directory.CreateDirectory(Profiles.FolderOf(work2.Id));
        Assert.True(Profiles.Remove(work2.Id));
        Assert.False(Directory.Exists(Profiles.FolderOf(work2.Id)));
        Assert.False(Profiles.Remove(""));      // the default one stays
        Assert.False(Profiles.Remove("../x"));  // nothing outside the profiles folder
    }

    [Fact]
    public void The_command_line_picks_the_profile_and_ignores_bad_names()
    {
        Assert.Equal("work", App.ProfileFrom(["Spectra.exe", "--profile", "work", "https://a.example"]));
        Assert.Equal("", App.ProfileFrom(["Spectra.exe", "--profile", "..\\..\\Windows"]));
        Assert.Equal("", App.ProfileFrom(["Spectra.exe", "https://a.example"]));
        Assert.Equal(["--profile", "work", "https://a.example"], Profiles.Arguments("work", "https://a.example"));
        Assert.Empty(Profiles.Arguments(""));
    }
}
