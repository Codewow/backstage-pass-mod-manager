# Hello Backstage (example mod)

A minimal, working template: config entries, an injected MonoBehaviour with an IMGUI window, two safe hooks,
and a Backstage menu entry. Read [../../docs/modding-guide.md](../../docs/modding-guide.md) first.

```
copy ..\..\local.props.example ..\..\local.props     (set GameDir, once per repo)
dotnet build src -c Release
powershell -File ..\..\tools\pack-mod.ps1 -Manifest backstage-mod.json -Plugin src\bin\Release\net6.0\HelloBackstage.dll -Out dist
```

Drop `dist\example.hellobackstage-0.1.0.zip` into the game's `Mods` folder and start the game. Press F11, or
open Backstage → Hello Backstage. Change the id, GUID, names and namespace before you publish your own mod.
