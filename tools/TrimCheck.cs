using System.Buffers.Binary;
using System.IO.Compression;
using Mono.Cecil;

const string pluginFileName = "AchievementsBooster.dll";

bool smokeTest = args.Length > 0 && args[0] == "--smoke";
if (smokeTest) {
  args = args[1..];
}

if (args.Length == 0 || (smokeTest && (args.Length > 2 || !args[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))) {
  Console.Error.WriteLine("Usage: dotnet run --project tools/TrimCheck.csproj -- <plugin.zip|plugin.dll> [<ASF-variant.zip> ...]");
  Console.Error.WriteLine("       dotnet run --project tools/TrimCheck.csproj -- --smoke <plugin.zip> [<ASF-win-x64.zip>]");
  return 2;
}

if (smokeTest && (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)) {
  Console.Error.WriteLine("The runtime smoke test requires Windows x64.");
  return 2;
}

byte[] pluginBytes;
Version referencedAsfVersion;
Version pluginVersion;
try {
  pluginBytes = Path.GetExtension(args[0]).Equals(".zip", StringComparison.OrdinalIgnoreCase)
    ? ReadArchiveEntry(args[0], pluginFileName)
    : File.ReadAllBytes(args[0]);
  using MemoryStream pluginStream = new(pluginBytes, writable: false);
  using ModuleDefinition plugin = ModuleDefinition.ReadModule(pluginStream);
  pluginVersion = plugin.Assembly.Name.Version;
  referencedAsfVersion = plugin.AssemblyReferences.FirstOrDefault(reference => reference.Name == "ArchiSteamFarm")?.Version
    ?? throw new InvalidDataException("The plugin does not reference ArchiSteamFarm.");
}
catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException or OverflowException) {
  Console.Error.WriteLine($"Could not read the plugin: {exception.Message}");
  return 2;
}

bool downloadAsf = args.Length == 1;
string[] asfPackages = downloadAsf
  ? (smokeTest ? ["ASF-win-x64.zip"] : ["ASF-win-x64.zip", "ASF-linux-x64.zip"])
  : args[1..];
using HttpClient? client = downloadAsf ? new HttpClient() : null;

int exitCode = 0;
foreach (string asfPackage in asfPackages) {
  string asfPath = asfPackage;
  try {
    if (client != null) {
      asfPath = await GetAsfPackage(client, referencedAsfVersion, asfPackage);
    }

    byte[] bundle = smokeTest
      ? ReadArchiveEntry(asfPath, "ArchiSteamFarm.exe")
      : ReadArchiveEntry(asfPath, "ArchiSteamFarm.exe", "ArchiSteamFarm");
    using AsfBundle assemblies = new(bundle);
    Version asfVersion = assemblies.AsfVersion;
    if (downloadAsf ? referencedAsfVersion != asfVersion : referencedAsfVersion.Major != asfVersion.Major) {
      throw new InvalidDataException($"The plugin references ASF {referencedAsfVersion}, but the package contains ASF {asfVersion}.");
    }

    if (smokeTest) {
      return await TrimSmokeTest.Run(bundle, args[0], pluginBytes, pluginVersion, GetProjectDirectory()) ? 0 : 1;
    }

    using MemoryStream pluginStream = new(pluginBytes, writable: false);
    using ModuleDefinition plugin = ModuleDefinition.ReadModule(pluginStream, new ReaderParameters { AssemblyResolver = assemblies });
    if (!Audit(plugin, Path.GetFileName(asfPath))) {
      exitCode = Math.Max(exitCode, 1);
    }
  }
  catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException or OverflowException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception) {
    Console.Error.WriteLine($"Could not check {asfPath}: {exception.Message}");
    exitCode = 2;
  }
}
return exitCode;

static async Task<string> GetAsfPackage(HttpClient client, Version asfVersion, string packageName) {
  string cacheDirectory = Path.Combine(GetProjectDirectory(), "TrimCheck", "ASF", asfVersion.ToString());
  string cachedPath = Path.Combine(cacheDirectory, packageName);
  if (File.Exists(cachedPath)) {
    Console.WriteLine($"Using cached {cachedPath}");
    return cachedPath;
  }

  Directory.CreateDirectory(cacheDirectory);
  Uri downloadUri = new($"https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/{asfVersion}/{packageName}");
  Console.WriteLine($"Downloading ASF {asfVersion} {packageName} from GitHub...");
  string temporaryPath = cachedPath + $".{Guid.NewGuid():N}.tmp";
  try {
    using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
    await using (Stream source = await client.GetStreamAsync(downloadUri, timeout.Token))
    await using (FileStream destination = File.Open(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
      await source.CopyToAsync(destination, timeout.Token);
    }

    try {
      File.Move(temporaryPath, cachedPath);
    }
    catch (IOException) when (File.Exists(cachedPath)) {
      // Another check already cached this release asset.
    }
  }
  finally {
    File.Delete(temporaryPath);
  }
  return cachedPath;
}

static string GetProjectDirectory() => AppContext.GetData("TrimCheck.ProjectDirectory") as string
  ?? throw new InvalidDataException("TrimCheck's project directory is not configured.");

static byte[] ReadArchiveEntry(string path, params string[] entryNames) {
  using ZipArchive archive = ZipFile.OpenRead(path);
  foreach (string name in entryNames) {
    if (archive.GetEntry(name) is ZipArchiveEntry entry) {
      using Stream input = entry.Open();
      using MemoryStream output = new(checked((int) entry.Length));
      input.CopyTo(output);
      return output.ToArray();
    }
  }

  throw new InvalidDataException($"{path} must contain {string.Join(" or ", entryNames)} at the archive root.");
}

static bool Audit(ModuleDefinition plugin, string asfName) {
  MemberReference[] references = plugin.GetTypeReferences().Cast<MemberReference>()
    .Concat(plugin.GetMemberReferences())
    .ToArray();
  Dictionary<MetadataToken, MemberReference> unresolved = references
    .Where(reference => !Resolves(reference))
    .ToDictionary(reference => reference.MetadataToken);

  Dictionary<MetadataToken, string> callSites = new();
  if (unresolved.Count > 0) {
    foreach (MethodDefinition method in plugin.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody)) {
      foreach (Mono.Cecil.Cil.Instruction instruction in method.Body.Instructions) {
        MemberReference? reference = instruction.Operand is MethodSpecification genericMethod
          ? genericMethod.ElementMethod
          : instruction.Operand as MemberReference;
        if (reference != null && unresolved.ContainsKey(reference.MetadataToken)) {
          callSites.TryAdd(reference.MetadataToken, $"{method.DeclaringType.FullName}.{method.Name} (IL_{instruction.Offset:X4})");
        }
      }
    }
  }

  // C# emits legacy Code Access Security metadata that modern .NET ignores.
  MemberReference[] missing = unresolved.Values
    .Where(reference => callSites.ContainsKey(reference.MetadataToken) || !IsLegacySecurityMetadata(reference))
    .ToArray();

  Console.WriteLine($"{asfName}: checked {references.Length} references from {plugin.Assembly.Name.Name} {plugin.Assembly.Name.Version}.");
  foreach (MemberReference reference in missing) {
    Console.WriteLine($"  Missing {reference.FullName}");
    if (callSites.TryGetValue(reference.MetadataToken, out string? caller)) {
      Console.WriteLine($"    Used by {caller}");
    }
  }
  Console.WriteLine(missing.Length == 0 ? "  PASS" : $"  FAIL ({missing.Length} unresolved references)");
  return missing.Length == 0;
}

static bool Resolves(MemberReference reference) {
  // The CLR supplies methods such as Get and Set for multidimensional arrays.
  if (reference.DeclaringType is ArrayType && reference is MethodReference) {
    return true;
  }

  try {
    return reference.Resolve() != null;
  }
  catch (AssemblyResolutionException) {
    return false;
  }
}

static bool IsLegacySecurityMetadata(MemberReference reference) => reference.FullName is
  "System.Security.Permissions.SecurityAction" or
  "System.Security.Permissions.SecurityPermissionAttribute" or
  "System.Void System.Security.Permissions.SecurityPermissionAttribute::.ctor(System.Security.Permissions.SecurityAction)";

sealed class AsfBundle : IAssemblyResolver {
  // AppHost stores the manifest offset immediately before this bundle marker.
  private static readonly byte[] BundleMarker = Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE");

  private readonly byte[] Bundle;
  private readonly Dictionary<string, BundleEntry> Entries = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, AssemblyDefinition> Loaded = new(StringComparer.OrdinalIgnoreCase);

  internal AsfBundle(byte[] bundle) {
    Bundle = bundle;
    int marker = bundle.AsSpan().IndexOf(BundleMarker);
    if (marker < sizeof(long)) {
      throw new InvalidDataException("Use an official self-contained ASF variant ZIP such as ASF-linux-x64.zip.");
    }

    long manifestOffset = BinaryPrimitives.ReadInt64LittleEndian(bundle.AsSpan(marker - sizeof(long), sizeof(long)));
    if (manifestOffset <= 0 || manifestOffset >= bundle.Length) {
      throw new InvalidDataException("The .NET single-file bundle manifest is missing or invalid.");
    }

    using MemoryStream input = new(bundle, writable: false);
    using BinaryReader reader = new(input);
    input.Position = manifestOffset;
    uint major = reader.ReadUInt32();
    uint minor = reader.ReadUInt32();
    if (major != 6 || minor != 0) {
      throw new InvalidDataException($"Unsupported .NET single-file bundle format {major}.{minor}.");
    }

    int count = reader.ReadInt32();
    _ = reader.ReadString(); // Bundle ID
    input.Position += 5 * sizeof(long); // Two offset/size pairs and the header flags
    for (int i = 0; i < count; i++) {
      long offset = reader.ReadInt64();
      long size = reader.ReadInt64();
      long compressedSize = reader.ReadInt64();
      byte type = reader.ReadByte();
      string path = reader.ReadString();

      const byte assemblyEntry = 1;
      if (type != assemblyEntry || path.Contains('/') || path.Contains('\\') || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) {
        continue;
      }

      long storedSize = compressedSize == 0 ? size : compressedSize;
      if (offset < 0 || size <= 0 || size > int.MaxValue || storedSize <= 0 || offset > bundle.Length - storedSize) {
        throw new InvalidDataException($"Invalid bundle entry for {path}.");
      }
      Entries.Add(Path.GetFileNameWithoutExtension(path), new BundleEntry((int) offset, (int) size, (int) storedSize, compressedSize != 0));
    }

    if (!Entries.ContainsKey("ArchiSteamFarm") || !Entries.ContainsKey("System.Private.CoreLib")) {
      throw new InvalidDataException("The bundle must contain both ASF and its .NET runtime assemblies.");
    }
  }

  public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);

  internal Version AsfVersion => LoadAssembly("ArchiSteamFarm", Entries["ArchiSteamFarm"]).Name.Version;

  public AssemblyDefinition Resolve(AssemblyNameReference name) {
    if (!Entries.TryGetValue(name.Name, out BundleEntry entry)) {
      throw new AssemblyResolutionException(name);
    }

    AssemblyDefinition assembly = LoadAssembly(name.Name, entry);
    if (assembly.Name.Version < name.Version || !assembly.Name.PublicKeyToken.AsSpan().SequenceEqual(name.PublicKeyToken)) {
      throw new AssemblyResolutionException(name);
    }
    return assembly;
  }

  private AssemblyDefinition LoadAssembly(string name, BundleEntry entry) {
    if (!Loaded.TryGetValue(name, out AssemblyDefinition? assembly)) {
      assembly = AssemblyDefinition.ReadAssembly(OpenEntry(entry), new ReaderParameters { AssemblyResolver = this });
      Loaded.Add(name, assembly);
    }
    return assembly;
  }

  private MemoryStream OpenEntry(BundleEntry entry) {
    MemoryStream input = new(Bundle, entry.Offset, entry.StoredSize, writable: false);
    if (!entry.IsCompressed) {
      return input;
    }

    using DeflateStream deflate = new(input, CompressionMode.Decompress);
    byte[] data = new byte[entry.Size];
    deflate.ReadExactly(data);
    if (deflate.ReadByte() != -1) {
      throw new InvalidDataException("The decompressed assembly is larger than its bundle entry.");
    }
    return new MemoryStream(data, writable: false);
  }

  public void Dispose() {
    foreach (AssemblyDefinition assembly in Loaded.Values) {
      assembly.Dispose();
    }
  }

  private readonly record struct BundleEntry(int Offset, int Size, int StoredSize, bool IsCompressed);
}
