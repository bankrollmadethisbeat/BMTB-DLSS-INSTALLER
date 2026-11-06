using System.Text;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// The library scan against fake launcher layouts. Nothing here reads the real machine.
public class GameLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"bmtb-library-{Guid.NewGuid():N}");
    private readonly GameLibraryService _library;

    public GameLibraryTests()
    {
        Directory.CreateDirectory(_root);
        var log = new LoggingService(Path.Combine(_root, "installer.log"));
        _library = new GameLibraryService(log, new FiveMDetectionService(log));
    }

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

    private static void Touch(string folder, string fileName, int size = 4096) =>
        File.WriteAllBytes(Path.Combine(folder, fileName), new byte[size]);

    private const string XboxGameConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <Game configVersion="0">
          <Identity Name="Studio.RacingGame" Publisher="CN=Studio" Version="1.0.0.0" />
          <ExecutableList>
            <Executable Name="Binaries\Retail\Racing.exe" Id="Game" OverrideDisplayName="Racing Game" TargetDeviceFamily="PC" />
          </ExecutableList>
          <ShellVisuals DefaultDisplayName="Racing Game (Shell)" />
        </Game>
        """;

    private const string XboxDlcConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <Game configVersion="0">
          <Identity Name="Studio.RacingGame.CarPack" Publisher="CN=Studio" Version="1.0.0.0" />
          <ShellVisuals DefaultDisplayName="Car Pack" />
          <TargetDeviceFamilyForDLC>PC</TargetDeviceFamilyForDLC>
        </Game>
        """;

    [Fact]
    public void TheXboxInstallFolderIsReadFromEachDrivesGamingRoot()
    {
        // Byte-for-byte what the Xbox app wrote on a real machine with games on D:.
        var data = new byte[] { 0x52, 0x47, 0x42, 0x58, 0x01, 0x00, 0x00, 0x00 }
            .Concat(Encoding.Unicode.GetBytes("Games\0"))
            .ToArray();

        Assert.Equal(new[] { @"D:\Games" }, GameLibraryService.ParseGamingRoot(data, @"D:\"));
        Assert.Empty(GameLibraryService.ParseGamingRoot(Encoding.ASCII.GetBytes("not a gaming root"), @"D:\"));
    }

    [Fact]
    public void XboxGamesUseTheExecutableTheirPackageNamesAndDlcIsSkipped()
    {
        var xbox = Folder("XboxGames");

        var game = Folder("XboxGames", "Racing Game", "Content");
        File.WriteAllText(Path.Combine(game, "MicrosoftGame.config"), XboxGameConfig);
        Touch(game, "gamelaunchhelper.exe", 100_000);
        Touch(Folder("XboxGames", "Racing Game", "Content", "Binaries", "Retail"), "Racing.exe");

        var dlc = Folder("XboxGames", "Car Pack", "Content");
        File.WriteAllText(Path.Combine(dlc, "MicrosoftGame.config"), XboxDlcConfig);
        Touch(dlc, "gamelaunchhelper.exe", 100_000);

        var scan = _library.Scan(new GameLibraryRoots { XboxGamesDirectories = new[] { xbox } });

        var only = Assert.Single(scan.Games);
        Assert.Equal("Racing Game", only.DisplayName);
        Assert.Equal("Xbox", only.LauncherName);
        Assert.Equal("Racing.exe", only.Location.GameExecutableName);
        Assert.Contains(scan.FoundLaunchers, launcher => launcher.Name == "Xbox");
    }

    [Fact]
    public void NonSteamGamesAddedToSteamAreRead()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "\0shortcuts\0\u00000\0\u0002appid\0\u0001\u0002\u0003\u0004" +
            "\u0001AppName\0My Indie Game\0\u0001Exe\0\"D:\\Indie\\game.exe\"\0\u0001StartDir\0\"D:\\Indie\\\"\0\b\b" +
            "\u00001\0\u0001appname\0Old Format Game\0\u0001exe\0C:\\Old\\old.exe\0\b\b\b\b");

        var shortcuts = GameLibraryService.ParseSteamShortcuts(bytes);

        Assert.Equal(new[] { ("My Indie Game", "\"D:\\Indie\\game.exe\""), ("Old Format Game", "C:\\Old\\old.exe") }, shortcuts);
    }

    [Fact]
    public void RiotGamesAreReadFromTheirProductSettings()
    {
        const string yaml = """
            product_install_full_path: "C:/Riot Games/VALORANT/live"
            product_install_root: "C:/Riot Games"
            """;

        Assert.Equal(@"C:\Riot Games\VALORANT\live", GameLibraryService.ParseRiotInstallPath(yaml));
        Assert.Null(GameLibraryService.ParseRiotInstallPath("unrelated: true"));
    }

    [Fact]
    public void LegendaryAndHeroicInstallListsPointAtTheGameExecutableFolder()
    {
        var install = Folder("Epic", "SomeGame");
        Touch(Folder("Epic", "SomeGame", "Binaries", "Win64"), "SomeGame.exe");

        var json = $$"""
            {
              "SomeGameId": {
                "title": "Some Game",
                "install_path": "{{install.Replace("\\", "\\\\")}}",
                "executable": "Binaries/Win64/SomeGame.exe"
              }
            }
            """;

        var found = Assert.Single(GameLibraryService.ReadJsonInstallPaths(json, "install_path"));
        Assert.Equal("Some Game", found.Title);
        Assert.Equal(Path.Combine(install, "Binaries", "Win64"), found.Folder);
    }

    [Fact]
    public void OnlyFoldersWithAGameEngineOrGameSdkLookLikeGames()
    {
        var unity = Folder("Unity Game");
        Touch(unity, "UnityPlayer.dll");

        var unreal = Folder("Unreal Game");
        Touch(Folder("Unreal Game", "Project", "Binaries", "Win64"), "Project-Win64-Shipping.exe");

        var steamworks = Folder("Steamworks Game");
        Touch(Folder("Steamworks Game", "bin", "x64"), "steam_api64.dll");

        var app = Folder("Photo Editor");
        Touch(app, "PhotoEditor.exe");
        Touch(app, "Qt5Core.dll");

        Assert.True(GameLibraryService.LooksLikeGame(unity));
        Assert.True(GameLibraryService.LooksLikeGame(unreal));
        Assert.True(GameLibraryService.LooksLikeGame(steamworks));
        Assert.False(GameLibraryService.LooksLikeGame(app));
    }

    [Fact]
    public void ProgramFilesListsGamesButNotOrdinaryApps()
    {
        var programFiles = Folder("Program Files");

        var game = Folder("Program Files", "Studio", "Shooter");
        Touch(game, "Shooter.exe");
        Touch(game, "steam_api64.dll");

        var app = Folder("Program Files", "Photo Editor");
        Touch(app, "PhotoEditor.exe");

        var system = Folder("Program Files", "Microsoft Office");
        Touch(system, "WINWORD.exe");
        Touch(system, "UnityPlayer.dll");

        var scan = _library.Scan(new GameLibraryRoots { SearchFolders = new[] { programFiles } });

        var only = Assert.Single(scan.Games);
        Assert.Equal("Shooter", only.DisplayName);
        Assert.Equal(GameLibraryService.OtherLauncher, only.LauncherName);
    }

    [Fact]
    public void AGamesFolderFindsGamesOneFolderDeeper()
    {
        var games = Folder("Games");
        Touch(Folder("Games", "Raid", "Raid"), "Raid.exe");
        Touch(Folder("Games", "Racer"), "Racer.exe");
        Folder("Games", "_CommonRedist");

        var scan = _library.Scan(new GameLibraryRoots
        {
            GameParentFolders = new[] { (GameLibraryService.OtherLauncher, games) }
        });

        Assert.Equal(new[] { "Racer", "Raid" }, scan.Games.Select(g => g.DisplayName));
    }

    [Fact]
    public void AGameFoundByALauncherAndByWindowsIsListedOnceUnderTheLauncher()
    {
        var steam = Folder("Steam");
        var common = Folder("Steam", "steamapps", "common");
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_1.acf"),
            "\"AppState\" { \"name\" \"Big RPG\" \"installdir\" \"BigRPG\" }");
        var game = Folder("Steam", "steamapps", "common", "BigRPG");
        Touch(game, "launcher-helper.exe");
        var bin = Folder("Steam", "steamapps", "common", "BigRPG", "bin", "x64");
        Touch(bin, "BigRPG.exe", 8192);

        var scan = _library.Scan(new GameLibraryRoots
        {
            SteamRoot = steam,
            OtherFolders = new[] { new GameCandidate(GameLibraryService.OtherLauncher, bin, "BigRPG.exe") }
        });

        var only = Assert.Single(scan.Games);
        Assert.Equal("Steam", only.LauncherName);
        Assert.Equal("Big RPG", only.DisplayName);
        Assert.True(Directory.Exists(common));
    }

    [Fact]
    public async Task ReleaseBuildsOnlyLookForFiveM()
    {
        var scan = await _library.ScanMachineAsync(fiveMOnly: true);

        Assert.All(scan.Games, game => Assert.Equal(GameKind.FiveM, game.Location.Kind));
        Assert.All(scan.Launchers, launcher => Assert.Equal("FiveM", launcher.Name));
    }
}
