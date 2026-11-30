using System.Text.RegularExpressions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// The account pages' buttons, read from their Razor sources.
/// </summary>
/// <remarks>
/// MudStaticButton is a form's submit button for statically rendered pages. Given an Href it ignores it and still
/// renders a submit button, so a link written with it is a button that does nothing outside a form. A link is a
/// MudButton with an Href, as AcceptInvite's is.
/// </remarks>
[TestClass]
public class StaticButtonTests
{
    // The whole opening tag, across lines; a quoted value may hold a '>', as a lambda does.
    private static readonly Regex StaticButtonTag = new("<MudStaticButton\\b(?:[^>\"]|\"[^\"]*\")*>", RegexOptions.Compiled);

    private static readonly Regex HrefAttribute = new("\\sHref\\s*=", RegexOptions.Compiled);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    // Why: the button after enrolling an authenticator was a MudStaticButton with an Href, so an administrator's first
    // sign-in stopped on the recovery codes with a Continue that did nothing, and no build or test said so.
    [TestMethod]
    public void AStaticButtonIsNeverGivenAnHref()
    {
        var components = Path.Combine(RepositoryRoot(), "src", "Identity", "Lembos.Identity.Server", "Components");

        var links = Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .SelectMany(file => StaticButtonTag.Matches(File.ReadAllText(file))
                .Where(tag => HrefAttribute.IsMatch(tag.Value))
                .Select(_ => Path.GetRelativePath(components, file)))
            .ToList();

        Assert.IsEmpty(links, $"A MudStaticButton with an Href renders a submit button, not a link. Use MudButton in: {string.Join(", ", links)}");
    }

    // Why: a pattern that matched no tag would pass the test above for every file, whatever they held.
    [TestMethod]
    public void TheSourcesHoldStaticButtons()
    {
        var components = Path.Combine(RepositoryRoot(), "src", "Identity", "Lembos.Identity.Server", "Components");

        var tags = Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .Sum(file => StaticButtonTag.Matches(File.ReadAllText(file)).Count);

        Assert.IsGreaterThan(5, tags, "The pattern finds too few MudStaticButton tags; it no longer reads them.");
    }
}
