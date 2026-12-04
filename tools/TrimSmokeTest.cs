using System.Diagnostics;
using System.IO.Compression;

internal static class TrimSmokeTest {
  internal static async Task<bool> Run(byte[] bundle, string pluginZip, byte[] pluginBytes, Version pluginVersion, string projectDirectory) {
    DirectoryInfo workDirectory = Directory.CreateTempSubdirectory("AchievementsBooster-smoke-");
    bool passed = false;

    try {
      string probeProject = Path.Combine(projectDirectory, "TrimCheck", "Probe", "TrimSmokeProbe.csproj");
      string probeOutput = Path.Combine(workDirectory.FullName, "probe-build");
      ProcessStartInfo build = new("dotnet") { WorkingDirectory = projectDirectory, UseShellExecute = false };
      foreach (string argument in new[] { "build", probeProject, "-c", "Release", "-o", probeOutput, "--nologo" }) {
        build.ArgumentList.Add(argument);
      }
      using Process probeBuild = Process.Start(build) ?? throw new IOException("Could not build the smoke probe.");
      await probeBuild.WaitForExitAsync();
      if (probeBuild.ExitCode != 0) {
        Console.Error.WriteLine("SMOKE FAIL: The probe could not be built.");
        return false;
      }

      string executable = Path.Combine(workDirectory.FullName, "ArchiSteamFarm.exe");
      File.WriteAllBytes(executable, bundle);
      string configDirectory = Directory.CreateDirectory(Path.Combine(workDirectory.FullName, "config")).FullName;
      File.WriteAllText(Path.Combine(configDirectory, "ASF.json"), """{"IPC":false,"UpdateChannel":0,"PluginsUpdateMode":0,"CurrentCulture":"en-US"}""");

      string pluginDirectory = Path.Combine(workDirectory.FullName, "plugins", "AchievementsBooster");
      ZipFile.ExtractToDirectory(pluginZip, pluginDirectory);
      if (!File.ReadAllBytes(Path.Combine(pluginDirectory, "AchievementsBooster.dll")).AsSpan().SequenceEqual(pluginBytes)) {
        throw new InvalidDataException("The plugin ZIP changed while preparing the smoke test.");
      }
      string probeDirectory = Directory.CreateDirectory(Path.Combine(workDirectory.FullName, "plugins", "TrimSmokeProbe")).FullName;
      File.Copy(Path.Combine(probeOutput, "TrimSmokeProbe.dll"), Path.Combine(probeDirectory, "TrimSmokeProbe.dll"));

      passed = await RunAsf(executable, workDirectory.FullName, pluginVersion);
      return passed;
    }
    finally {
      if (passed) {
        workDirectory.Delete(recursive: true);
      }
      else {
        Console.Error.WriteLine($"Smoke test files: {workDirectory.FullName}");
      }
    }
  }

  private static async Task<bool> RunAsf(string executable, string directory, Version pluginVersion) {
    ProcessStartInfo start = new(executable) {
      WorkingDirectory = directory,
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      RedirectStandardInput = true
    };
    foreach (string key in start.Environment.Keys.Where(key => key.StartsWith("ASF_", StringComparison.OrdinalIgnoreCase)).ToArray()) {
      start.Environment.Remove(key);
    }
    foreach (string argument in new[] { "--path", directory, "--no-restart", "--no-config-watch", "--no-config-migrate" }) {
      start.ArgumentList.Add(argument);
    }

    using Process process = new() { StartInfo = start };
    TaskCompletionSource<bool> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool expectedVersionLoaded = false;
    bool pluginLoaded = false;
    process.OutputDataReceived += (_, output) => {
      if (output.Data is not string line) {
        return;
      }

      Console.WriteLine(line);
      if (line.Contains($"Loading AchievementsBooster V{pluginVersion}...", StringComparison.Ordinal)) {
        expectedVersionLoaded = true;
      }
      if (line.Contains("AchievementsBooster has been loaded successfully!", StringComparison.Ordinal)) {
        pluginLoaded = true;
      }
      if (line == "TRIM-SMOKE PASS") {
        result.TrySetResult(expectedVersionLoaded && pluginLoaded);
      }
      if (line.StartsWith("TRIM-SMOKE FAIL", StringComparison.Ordinal)) {
        result.TrySetResult(false);
      }
    };
    process.ErrorDataReceived += (_, output) => {
      if (output.Data != null) {
        Console.Error.WriteLine(output.Data);
      }
    };

    process.Start();
    try {
      process.BeginOutputReadLine();
      process.BeginErrorReadLine();
      Task exited = process.WaitForExitAsync();
      await Task.WhenAny(result.Task, exited).WaitAsync(TimeSpan.FromSeconds(45));
      if (result.Task.IsCompletedSuccessfully && await result.Task) {
        return true;
      }

      if (!expectedVersionLoaded || !pluginLoaded) {
        Console.Error.WriteLine("SMOKE FAIL: ASF did not load the expected AchievementsBooster version.");
      }
      else if (!result.Task.IsCompleted) {
        Console.Error.WriteLine("SMOKE FAIL: ASF exited before the probe completed.");
      }
      return false;
    }
    catch (TimeoutException) {
      Console.Error.WriteLine("SMOKE FAIL: ASF did not complete the probe within 45 seconds.");
      return false;
    }
    finally {
      try {
        if (!process.HasExited) {
          process.Kill(entireProcessTree: true);
        }
      }
      catch (InvalidOperationException) when (process.HasExited) {
        // ASF exited between the status check and the kill request.
      }
      await process.WaitForExitAsync();
    }
  }
}
