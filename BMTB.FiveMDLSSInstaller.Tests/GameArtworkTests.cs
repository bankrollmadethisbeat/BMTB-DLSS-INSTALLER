using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using BMTB.FiveMDLSSInstaller.ViewModels;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// Banner art is read from what launchers already cache on disk.
public class GameArtworkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"bmtb-art-{Guid.NewGuid():N}");

    public GameArtworkTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Touch(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, new byte[64]);
        return path;
    }

    [Fact]
    public void SteamBannersAreFoundInEveryLibraryCacheLayout()
    {
        var steam = Folder("Steam");
        var cache = Folder("Steam", "appcache", "librarycache");

        var hashed = Touch(Folder("Steam", "appcache", "librarycache", "100", "242aed3d9e81"), "library_header.jpg");
        Touch(Folder("Steam", "appcache", "librarycache", "100", "4138eadd1bb4"), "library_hero.jpg");
        var flat = Touch(Folder("Steam", "appcache", "librarycache", "200"), "header.jpg");
        var legacy = Touch(cache, "300_header.jpg");
        var heroOnly = Touch(Folder("Steam", "appcache", "librarycache", "400"), "library_hero.jpg");

        Assert.Equal(hashed, GameArtworkService.FindSteamBanner(steam, "100"));
        Assert.Equal(flat, GameArtworkService.FindSteamBanner(steam, "200"));
        Assert.Equal(legacy, GameArtworkService.FindSteamBanner(steam, "300"));
        Assert.Equal(heroOnly, GameArtworkService.FindSteamBanner(steam, "400"));
        Assert.Null(GameArtworkService.FindSteamBanner(steam, "500"));
        Assert.Null(GameArtworkService.FindSteamBanner(steam, @"..\100"));
    }

    [Fact]
    public void XboxGamesUseThePackageSplashScreen()
    {
        var content = Folder("XboxGames", "Racing", "Content");
        File.WriteAllText(Path.Combine(content, "MicrosoftGame.config"), """
            <Game configVersion="0">
              <ShellVisuals DefaultDisplayName="Racing" Square150x150Logo="Logo.png" SplashScreenImage="SplashScreen.png" />
            </Game>
            """);
        var splash = Touch(content, "SplashScreen.png");
        var exe = Touch(Folder("XboxGames", "Racing", "Content", "Binaries", "Retail"), "Racing.exe");

        Assert.Equal(splash, GameArtworkService.FindBanner(steamRoot: null, steamAppId: null, exe));
        Assert.Null(GameArtworkService.FindBanner(null, null, Touch(Folder("Loose"), "game.exe")));
    }

    [Fact]
    public void ScannedSteamGamesCarryTheirBanner()
    {
        var steam = Folder("Steam");
        File.WriteAllText(Path.Combine(Folder("Steam", "steamapps"), "appmanifest_244210.acf"),
            "\"AppState\" { \"appid\" \"244210\" \"name\" \"Racing Sim\" \"installdir\" \"RacingSim\" }");
        File.WriteAllBytes(Path.Combine(Folder("Steam", "steamapps", "common", "RacingSim"), "RacingSim.exe"),
            new byte[8192]);
        var banner = Touch(Folder("Steam", "appcache", "librarycache", "244210"), "library_header.jpg");

        var log = new LoggingService(Path.Combine(_root, "installer.log"));
        var scan = new GameLibraryService(log, new FiveMDetectionService(log))
            .Scan(new GameLibraryRoots { SteamRoot = steam });

        var game = Assert.Single(scan.Games);
        Assert.Equal("Racing Sim", game.DisplayName);
        Assert.Equal(banner, game.ArtworkPath);
    }

    [Fact]
    public void StoreLaunchersUseTheirLargestTransparentLogo()
    {
        var package = Folder("Microsoft.GamingApp_1.0_x64");
        var assets = Folder("Microsoft.GamingApp_1.0_x64", "assets");
        Touch(assets, "Xbox_AppList.targetsize-32.png");
        Touch(assets, "Xbox_AppList.targetsize-256.png");
        var unplated = Touch(assets, "Xbox_AppList.targetsize-256_altform-unplated.png");

        Assert.Equal(unplated, LauncherIconService.PickLogoVariant(package, @"assets\Xbox_AppList.png"));

        File.Delete(unplated);
        Assert.Equal(Path.Combine(assets, "Xbox_AppList.targetsize-256.png"),
            LauncherIconService.PickLogoVariant(package, @"assets\Xbox_AppList.png"));
        Assert.Null(LauncherIconService.PickLogoVariant(package, @"missing\Logo.png"));
    }

    [Fact]
    public void EveryLauncherGetsAMarkEvenWhenItIsNotInstalled()
    {
        Assert.IsType<System.Windows.Media.DrawingImage>(LauncherIconService.Get("Some Launcher That Is Not Installed"));
        Assert.IsType<System.Windows.Media.DrawingImage>(LauncherIconService.Get(GameLibraryService.OtherLauncher));
        Assert.IsType<System.Windows.Media.DrawingImage>(LauncherIconService.Get(DiscoveredGame.ManualLauncher));
    }

    [Theory]
    [InlineData("Grand Theft Auto V", "GT")]
    [InlineData("BeamNG.drive", "BD")]
    [InlineData("Roblox", "R")]
    [InlineData("Call of Duty®", "CO")]
    [InlineData("---", "?")]
    public void GamesWithoutArtworkShowTheirInitials(string title, string initials)
    {
        Assert.Equal(initials, GameOption.MakeInitials(title));
    }
}
