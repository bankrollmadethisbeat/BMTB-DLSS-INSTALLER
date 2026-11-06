using System.Runtime.CompilerServices;
using System.Windows;

// Lets the safety tests drive the installer's failure injection without exposing it
// publicly or shipping test-only code paths in the UI.
[assembly: InternalsVisibleTo("BMTB.FiveMDLSSInstaller.Tests")]

[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,
    ResourceDictionaryLocation.SourceAssembly)]
