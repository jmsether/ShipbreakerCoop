# assets

`Avatar.bin` is the astronaut that stands in for other players. It is this fork's own model:
`tools/avatar/make_avatar.py` builds it from scratch in Blender (it reads no model file), so it is
covered by the repository's license like the rest of the source. Both build scripts embed it in the mod.

To rebuild it after changing the script (written for Blender 5.3):

```powershell
blender -b --factory-startup --python-exit-code 1 --python tools/avatar/make_avatar.py -- --out assets/Avatar.bin --preview bin/avatar-preview
```

`--preview` also renders `avatar.png`, a sheet of four views to judge the shape by. The tests
(`dotnet run -c Release --project tests/CoreTests`) read the file the way the mod does and check its
size, orientation, material slots and joints. They also bend the model the way the game does and
measure it: the numbers in `src/Players/FigureFit.cs` (how tall the figure is, how far tucked legs
reach) are held against the model, so a changed model that no longer matches them fails the tests.

The original mod's releases embed a different, licensed model. It is not in this fork or its builds.
