using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Vireo.Tests;

/// <summary>The profiles that had windows at the last close come back once each, never the one started or one already open.</summary>
public class ReopenProfilesTests
{
    private static readonly HashSet<string> Known = ["", "work", "home"];

    [Fact]
    public void The_first_profile_is_written_as_a_dash()
    {
        Assert.Equal([""], MainWindow.ProfilesToReopen(["-"], "work", Known, new HashSet<string>()));
    }

    [Fact]
    public void Not_the_started_one_nor_one_open_nor_twice()
    {
        var back = MainWindow.ProfilesToReopen(["-", "work", "work", " home ", ""], "", Known, new HashSet<string> { "home" });
        Assert.Equal(["work"], back);
    }

    [Fact]
    public void A_profile_since_removed_does_not_come_back()
    {
        Assert.Empty(MainWindow.ProfilesToReopen(["gone"], "", Known, new HashSet<string>()));
    }
}

/// <summary>What is written as windows open and close, and read once before the first window of a start is made.</summary>
public class OpenProfilesListTests
{
    [Fact]
    public void Each_open_profile_once_first_profile_as_a_dash()
    {
        Assert.Equal(["work", "-"], MainWindow.OpenProfileLines(["work", "", "work"]));
    }

    [Fact]
    public void No_windows_left_means_an_empty_list_so_nothing_else_comes_back()
    {
        var lines = MainWindow.OpenProfileLines([]);
        Assert.Empty(lines);
        Assert.Empty(MainWindow.ProfilesToReopen(lines, "work", new HashSet<string> { "", "work" }, new HashSet<string>()));
    }

    [Fact]
    public void Only_profiles_that_were_open_come_back_not_every_profile()
    {
        // Work and Home were open at the crash; Personal (the first profile) was not: starting in Work brings back Home only.
        var saved = MainWindow.OpenProfileLines(["work", "home"]);
        var back = MainWindow.ProfilesToReopen(saved, "work", new HashSet<string> { "", "work", "home", "school" }, new HashSet<string>());
        Assert.Equal(["home"], back);
    }

    [Fact]
    public void The_list_is_read_before_the_first_window_writes_it()
    {
        // App.OnStartup reads it before making the first window; the window writes it only once it is loaded (its profile set).
        var app = File.ReadAllText(Path.Combine(Src, "App.xaml.cs"));
        Assert.True(app.IndexOf("ReadOpenProfilesAtStart()", StringComparison.Ordinal) < app.IndexOf("var browser = new Vireo.MainWindow();", StringComparison.Ordinal));
        var windows = File.ReadAllText(Path.Combine(Src, "MainWindow.Windows.cs"));
        var join = windows[windows.IndexOf("if (IsApp) { JoinApps(); return; }", StringComparison.Ordinal)..];
        join = join[..join.IndexOf("Closed += (_, _) =>", StringComparison.Ordinal)];
        Assert.DoesNotContain("        NoteOpenProfiles();", join);
        Assert.Contains("Loaded += (_, _) =>", join);
    }

    private static string Src
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "Vireo"))) d = d.Parent;
            return Path.Combine(d!.FullName, "src", "Vireo");
        }
    }
}
