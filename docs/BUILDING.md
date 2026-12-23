# Building OpenZ 1.7 from source

The repository snapshot predates 1.7. To open the current project in Unity, get all eight `OpenZ_1.7_source_partN.zip` files from the [1.7 release](https://github.com/playopenz/OpenZ/releases/tag/v1.7). GitHub’s automatic source archives omit the game assets.

## Set up the project

1. Compare each ZIP’s SHA-256 with the release checksums. Extract the eight independent ZIPs into the same empty destination. They assemble one `OpenZ_1.7_source` folder.
2. Move that folder into a dedicated working directory and name it `projects/unity/OpenZ`. The `Assets`, `Packages`, `ProjectSettings`, `StartupMovies` and `RecorderKit` directories belong together inside `OpenZ`.
3. Supply the original campaign references separately. The included project instructions in `OpenZ_1.7_source/README.md` describe the map and planet files. Put `refs/zod_engine` beside `projects` in the working directory. The campaign check stops the build when the files are missing or differ from the expected layouts.
4. Open `projects/unity/OpenZ` in Unity Hub with Unity 6000.3.27f2 and the target platform’s build support. Let Unity resolve the packages, including Universal Render Pipeline 17.3.0, and finish importing the assets.
5. Open `Assets/OpenZ/Scenes/MainMenu.unity`. Run **OpenZ > Campaign > Verify layouts against original maps** before building.

## Build a desktop player

* **Windows x64** uses IL2CPP Release. Install Windows Build Support (IL2CPP), the Visual Studio C++ build tools and the Windows SDK. Choose **OpenZ > Release > Build final exe**.
* **Linux x86-64** uses IL2CPP Release. Install Linux Build Support (IL2CPP) and its native toolchain. Under **OpenZ > Linux experimental**, switch to Linux and build the Linux test app.
* **Mac universal** uses Mono for the 1.7 experimental build. Install Mac Build Support. Under **OpenZ > Mac 1.7 Universal Mono**, switch to macOS and build the universal app. Verify it on Intel and Apple silicon and complete signing on a Mac before distribution.

The player build leaves the launcher as a separate step. See `UnixLauncher/README.md` and `MacLauncher/README.md` in the assembled source package. Windows launcher source and private signing credentials are excluded.

[Back to the main page](../README.md)
