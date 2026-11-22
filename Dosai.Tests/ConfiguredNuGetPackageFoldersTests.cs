using Depscan;
using Xunit;

namespace Depscan.Tests;

/// <summary>
///     The net4x reference assemblies are looked for in the packages folders NuGet is configured
///     with, the set PR #137 already defined for the <c>packageFolders</c> trust check:
///     <c>NUGET_PACKAGES</c>, <c>NUGET_FALLBACK_PACKAGES</c>, the default global folder and the
///     user-level NuGet.Config. A NuGet.config inside the scanned tree stays out of it.
/// </summary>
public class ConfiguredNuGetPackageFoldersTests
{
    private sealed class TempDir : IDisposable
    {
        public TempDir() => Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dosai-nugetfolders-" + Guid.NewGuid().ToString("N"));

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Write(string directory, string name, string content)
    {
        Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static void WriteNet48Package(string packagesFolder) =>
        Write(System.IO.Path.Combine(packagesFolder, "microsoft.netframework.referenceassemblies.net48", "1.0.3", "build", ".NETFramework", "v4.8"), "stub.dll", "directory shape only");

    private static void WriteUserConfig(string userProfile, string globalPackagesFolder) =>
        Write(System.IO.Path.Combine(userProfile, ".nuget", "NuGet"), "NuGet.Config", $"""
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="{globalPackagesFolder}" />
  </config>
</configuration>
""");

    private static (string Directory, string Version)? ResolveNet48(IEnumerable<string> roots) =>
        FrameworkReferences.ResolveNetFrameworkReferenceAssemblies(
            "microsoft.netframework.referenceassemblies.net48",
            new FrameworkPreprocessorDefines.FrameworkVersion(4, 8, 0),
            roots);

    [Fact]
    public void NuGetPackageRoots_FindThePackageInTheGlobalPackagesFolderTheUserConfigNames()
    {
        using var home = new TempDir();
        using var shared = new TempDir();
        WriteNet48Package(shared.Path);
        WriteUserConfig(home.Path, shared.Path);

        var pack = ResolveNet48(FrameworkReferences.NuGetPackageRootsFrom(null, null, home.Path));

        Assert.NotNull(pack);
        Assert.StartsWith(shared.Path, pack!.Value.Directory, StringComparison.Ordinal);
    }

    [Fact]
    public void NuGetPackageRoots_FindThePackageInAFallbackFolderTheEnvironmentNames()
    {
        using var home = new TempDir();
        using var primary = new TempDir();
        using var fallback = new TempDir();
        Directory.CreateDirectory(primary.Path);
        WriteNet48Package(fallback.Path);

        var pack = ResolveNet48(FrameworkReferences.NuGetPackageRootsFrom(primary.Path, fallback.Path, home.Path));

        Assert.NotNull(pack);
        Assert.StartsWith(fallback.Path, pack!.Value.Directory, StringComparison.Ordinal);
    }

    [Fact]
    public void NuGetPackageRoots_ResolveARelativeGlobalPackagesFolderAgainstTheConfigDirectory()
    {
        using var home = new TempDir();
        var configDirectory = System.IO.Path.Combine(home.Path, ".nuget", "NuGet");
        WriteNet48Package(System.IO.Path.Combine(configDirectory, "packages"));
        WriteUserConfig(home.Path, "packages");

        var pack = ResolveNet48(FrameworkReferences.NuGetPackageRootsFrom(null, null, home.Path));

        Assert.NotNull(pack);
        Assert.StartsWith(System.IO.Path.Combine(configDirectory, "packages"), pack!.Value.Directory, StringComparison.Ordinal);
    }

    [Fact]
    public void Net48Tree_IsNotGivenAPackagesFolderANuGetConfigInsideTheTreeNames()
    {
        using var fixture = new TempDir();
        using var insideTree = new TempDir();
        using var emptyCache = new TempDir();
        WriteNet48Package(insideTree.Path);
        Write(fixture.Path, "App.csproj", """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
  </PropertyGroup>
</Project>
""");
        Write(fixture.Path, "Probe.cs", "public static class Probe { public static void Run() => System.Console.WriteLine(\"probe\"); }");
        Write(fixture.Path, "NuGet.config", $"""
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="{insideTree.Path}" />
  </config>
</configuration>
""");
        Directory.CreateDirectory(emptyCache.Path);

        using (FrameworkReferences.OverrideNuGetRootForTesting(emptyCache.Path))
        {
            var tree = FrameworkReferences.ForTree(fixture.Path);

            Assert.Equal(FrameworkReferences.Current.References, tree.References);
            Assert.NotNull(tree.Diagnostic);
            Assert.Contains("were found in the NuGet cache", tree.Diagnostic, StringComparison.Ordinal);
        }
    }
}
