// Which app this build is, and where it installs. Asserts on Brand.* (names may change with the rename), plus the
// facts that must hold whatever the names are.
using System;
using System.IO;
using Xunit;

namespace LoreDesktop.Tests {
  public class BrandInstallerTests {
    static readonly string Lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    [Fact]
    public void This_is_the_Lore_Desktop_build() {
      Assert.True(Brand.IsLore);
      Assert.Equal(2, Brand.Major);
      Assert.Equal(0, Brand.Minor);
      Assert.Equal(Brand.Major + "." + Brand.Minor + "." + BuildInfo.Build, Brand.Version);
      Assert.EndsWith(".exe", Brand.ExeFile);
      Assert.EndsWith(".log", Brand.LogName);
    }

    [Fact]
    public void Start_with_Windows_hands_over_between_two_different_values() {
      // Start with Windows hands over between the two apps, so their Run values must differ.
      Assert.NotEqual(Brand.RunValue, Brand.OtherRunValue);
    }

    [Fact]
    public void Installs_per_user_under_Programs() {
      Assert.Equal(Path.Combine(Lad, "Programs", Brand.InstallFolder), Installer.Dir);
      Assert.Equal(Path.Combine(Installer.Dir, Brand.ExeFile), Installer.Exe);
      Assert.Equal(Brand.ShortcutTitle, Installer.Title);
    }

    [Fact]
    public void Shortcuts_carry_the_app_title() {
      Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Brand.ShortcutTitle + ".lnk"), Installer.StartMenuLink);
      Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Brand.ShortcutTitle + ".lnk"), Installer.DesktopLink);
    }

    [Fact]
    public void Install_folder_does_not_depend_on_the_settings_folder() {
      using (new TempHome()) Assert.StartsWith(Path.Combine(Lad, "Programs"), Installer.Dir);
    }

    [Fact]
    public void BuildOf_is_minus_one_for_missing_or_other_apps() {
      Assert.Equal(-1, Installer.BuildOf(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".exe")));
      // The test assembly is version 1.0.0: not this app's major version.
      Assert.Equal(-1, Installer.BuildOf(typeof(BrandInstallerTests).Assembly.Location));
    }
  }
}
