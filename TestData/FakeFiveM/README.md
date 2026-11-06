# FakeFiveM test fixture

Development-only stand-in for a real FiveM installation. Debug builds default to
`FakeFiveM\FiveM.app` so testing never writes into `%LOCALAPPDATA%\FiveM`.

```text
FiveM.app\
  CitizenFX.ini                                  marker that passes FiveM validation
  plugins\
    dxgi.dll                                     pre-existing controlled file
    ReShade.ini                                  pre-existing controlled file
    ReShadePreset.ini                            pre-existing controlled file
    nvngx_dlss.dll                               pre-existing controlled file
    my_custom_fivem_plugin.dll                   unrelated, must always survive
    reshade-shaders\Shaders\MyCustomShader.fx    unrelated, must always survive
```

The controlled files contain `TEST ORIGINAL FILE` so a restore is easy to verify by
eye. The two unrelated files must survive install, repair, rollback and restore.

Use **Advanced → Debug test panel** in a Debug build to select this folder, open it,
or reset it back to the state above.

Release builds never use this folder.
