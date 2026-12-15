using System.Collections.Generic;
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
