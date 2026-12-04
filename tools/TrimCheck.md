# TrimCheck

Run TrimCheck before publishing an AchievementsBooster release. It checks the plugin’s direct references to types, methods, and fields against the assemblies bundled with each ASF package. A missing reference is reported with an IL call site when available.

## Usage

Install the .NET 11 SDK and build the plugin ZIP. On Windows, run the following from the repository root.

```cmd
tools\TrimCheck.cmd
```

On Linux or macOS, use the shell script. It calls `dotnet` directly and accepts the same arguments and exit codes as the Windows script.

```sh
./tools/TrimCheck.sh
./tools/TrimCheck.sh out/AchievementsBooster.zip "ASF packages/ASF-win-x64.zip" "ASF packages/ASF-linux-x64.zip"
```

The script reads the exact ASF version referenced by `out/AchievementsBooster.zip` and downloads the official `win-x64` and `linux-x64` ZIPs from GitHub. It reuses ZIPs in `tools/TrimCheck/ASF/<version>/` on subsequent runs. Git ignores this cache directory.

For a differently named release asset, pass its path as the only argument to download the matching ASF packages. To use local ASF ZIPs, pass the plugin first and then the ASF packages. Each local package must match the plugin’s ASF major version.

```cmd
tools\TrimCheck.cmd out\AchievementsBooster.zip "C:\ASF\ASF-win-x64.zip" "C:\ASF\ASF-linux-x64.zip"
```

You can also run the checker directly and specify both the plugin and ASF packages.

```sh
dotnet run --project tools/TrimCheck.csproj -- out/AchievementsBooster.zip ASF-win-x64.zip ASF-linux-x64.zip
```

For a v6 release asset, use the v6 plugin ZIP and the corresponding ASF v6 package in a separate invocation.

```sh
dotnet run --project tools/TrimCheck.csproj -- out/AchievementsBooster-V6.zip asf-v6/ASF-win-x64.zip
```

You can also pass a built `AchievementsBooster.dll` as the first argument to check it before packaging.

## Results

| Exit code | Meaning |
| --- | --- |
| `0` | All supplied ASF packages passed. |
| `1` | At least one package is missing a referenced API. |
| `2` | The arguments are invalid, a download failed, or an input could not be checked. |

## Runtime smoke test

On Windows x64, run this after building the plugin ZIP.

```cmd
tools\TrimSmokeTest.cmd
```

The runner uses `out/AchievementsBooster.zip` and the matching official `ASF-win-x64.zip` from the TrimCheck cache or GitHub. To test another build, pass the plugin ZIP first and an optional ASF `win-x64` ZIP second.

```cmd
tools\TrimSmokeTest.cmd out\AchievementsBooster.zip "C:\ASF\ASF-win-x64.zip"
```

The runner builds a probe against the ASF submodule and starts the bundled ASF executable with an isolated configuration. It checks plugin loading, playing-session callbacks, user stats parsing and updates, and achievement RPC response handling using synthetic packets. IPC and updates are disabled, and the test instance has no bot accounts.

`TRIM-SMOKE PASS` means all probe checks passed. On failure the runner prints the error and keeps the temporary directory for inspection. This complements the metadata check by exercising selected paths in the shipped runtime.
