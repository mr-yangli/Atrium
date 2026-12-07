using System.Xml.Linq;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Pins the release metadata to a single source of truth. Every one of these failures looks harmless in a
/// diff and shows up on the gallery instead: a package version that has no CHANGELOG section, or a release
/// notes field that was copy-pasted from the previous version and now describes the wrong build.
/// </summary>
public sealed class MotteReleaseConsistencyTests
{
    private static readonly DirectoryInfo RepoRoot = FindRepoRoot();

    [Fact]
    public void ChangelogTopSectionMatchesTheDeclaredVersion()
    {
        var version = PropsVersion();
        var changelog = Path.Combine(RepoRoot.FullName, "CHANGELOG.md");
        Assert.True(File.Exists(changelog), $"{changelog} is missing; the gallery reads its release notes from it.");

        var top = File.ReadAllLines(changelog)
            .Select(static line => line.StartsWith("## ", StringComparison.Ordinal) ? line[3..].Trim() : null)
            .FirstOrDefault(static name => name is not null);

        Assert.NotNull(top);
        Assert.True(
            string.Equals(top, version, StringComparison.Ordinal),
            $"Directory.Build.props declares {version} but the newest CHANGELOG section is '{top}'; a release "
            + "without its own section ships notes describing the previous one.");
    }

    [Fact]
    public void ReleaseNotesReferenceTheVersionPropertyInsteadOfALiteral()
    {
        var notes = PropsValue("PackageReleaseNotes");
        Assert.False(string.IsNullOrWhiteSpace(notes), "Packages would ship without a Release Notes column.");
        Assert.Contains("$(Version)", notes, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheRootPropsDeclaresTheVersion()
    {
        foreach (var project in Directory.GetFiles(Path.Combine(RepoRoot.FullName, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(project);
            Assert.False(
                text.Contains("<Version>", StringComparison.Ordinal),
                $"{Path.GetFileName(project)} sets its own <Version>; the family ships one version and the root"
                + " props is the only place it belongs.");
        }
    }

    private static string PropsVersion() => PropsValue("Version");

    private static string PropsValue(string name)
    {
        var path = Path.Combine(RepoRoot.FullName, "Directory.Build.props");
        foreach (var element in XDocument.Load(path).Descendants("PropertyGroup").SelectMany(static g => g.Elements()))
        {
            if (string.Equals(element.Name.LocalName, name, StringComparison.Ordinal))
            {
                return element.Value.Trim();
            }
        }

        throw new InvalidOperationException($"Directory.Build.props has no <{name}>.");
    }

    private static DirectoryInfo FindRepoRoot()
    {
        // Anchoring on the props file would stop at tests/Directory.Build.props, which imports the root one.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Motte.slnx")))
        {
            dir = dir.Parent;
        }

        return dir ?? throw new InvalidOperationException(
            $"No Motte.slnx above {AppContext.BaseDirectory}; release metadata cannot be checked.");
    }
}
