namespace Preflight.Cli.Tests;

using System.Text.Json;
using System.Text.RegularExpressions;
using Preflight.TestSupport;
using static Preflight.TestSupport.RepositoryLayout;

/// <summary>
/// Guards the context manifest that lets the suite be run a subsystem at a
/// time: no context claims something that is not there, and nothing that is
/// there goes unclaimed.
/// </summary>
/// <remarks>
/// <para>
/// Running a narrow slice of a suite is a convenience with one failure mode,
/// and it is the worst one this repository knows: a run that reports success
/// over tests it never executed. That happens the moment the manifest drifts
/// from the tree — a new folder of rules nobody declared, a namespace renamed
/// with the declaration left behind — and it happens silently, because a filter
/// that matches less than it should still exits zero.
/// </para>
/// <para>
/// So the manifest is not documentation. Every claim in it is asserted here
/// against what git says the repository actually tracks, in both directions:
/// a declaration with nothing behind it fails, and a source file or test
/// namespace no context names fails. The second direction is the one that
/// matters, and it is why a new subsystem cannot be born without somebody
/// deciding which context it belongs to.
/// </para>
/// <para>
/// Source files are read as text rather than reflected over, for the same
/// reason the published-tree guard does: a test in this project can only
/// reflect over assemblies this project references, and it references one of
/// the four test projects. Text is the only view that covers all four, and it
/// covers them from a single process that does not have to be built against
/// any of them.
/// </para>
/// <para>
/// It lives here because this is where the other repository-wide guards
/// already are, and a test project for one file would be worse than the mild
/// awkwardness of it sitting in the command line's tests.
/// </para>
/// </remarks>
public sealed class TestContextsTests
{
    /// <summary>
    /// Two contexts never share a name, and every name is spelled the one way
    /// the runner accepts.
    /// </summary>
    /// <remarks>
    /// Lower case with hyphens, because the name is typed at a prompt and a
    /// name whose capitalisation has to be remembered is a name people get
    /// wrong once and then stop using. A duplicate is worse than a style
    /// problem: the runner takes the first match, so the second context would
    /// exist in the file and never run.
    /// </remarks>
    [Fact]
    public void ContextNames_AreUniqueAndSpelledTheOneWay()
    {
        var names = Contexts.Select(context => context.Name).ToList();

        names.ShouldBeUnique();

        names.Where(name => !ContextName.IsMatch(name)).ShouldBeEmpty(
            "a context name is typed at a prompt: lower case, digits and hyphens.");
    }

    /// <summary>
    /// Every context says what it covers, in a sentence.
    /// </summary>
    /// <remarks>
    /// The one line somebody reads when deciding which context their change
    /// belongs to. A context with an empty one is a context that gets guessed
    /// at, and a wrong guess here is a narrower run than the change needed.
    /// </remarks>
    [Fact]
    public void EveryContext_SaysWhatItCovers() =>
        Contexts.Where(context => string.IsNullOrWhiteSpace(context.Covers))
            .Select(context => context.Name)
            .ShouldBeEmpty("a context nobody can read is a context nobody picks correctly.");

    /// <summary>
    /// Every namespace a context claims resolves to one of the declared test
    /// projects.
    /// </summary>
    /// <remarks>
    /// The runner resolves a namespace to a project by longest matching prefix
    /// and throws when none matches. That throw would arrive as a failed run
    /// for whoever typed the context name; here it arrives as a failed test for
    /// whoever edited the manifest.
    /// </remarks>
    [Fact]
    public void EveryDeclaredNamespace_BelongsToADeclaredProject() =>
        Contexts
            .SelectMany(context => context.Namespaces.Select(name => (context.Name, Namespace: name)))
            .Where(entry => ProjectDirectoryOf(entry.Namespace) is null)
            .Select(entry => $"{entry.Name}: {entry.Namespace}")
            .ShouldBeEmpty("no declared test project owns this namespace.");

    /// <summary>
    /// Every namespace a context claims holds at least one test.
    /// </summary>
    /// <remarks>
    /// A declaration left behind by a rename is not harmless. The runner passes
    /// it to the filter, the filter matches nothing, and the project exits with
    /// the zero-tests code — so the symptom is a whole context refusing to run
    /// with an exit code that reads as an instrumentation fault. Failing here
    /// names the stale line instead.
    /// </remarks>
    [Fact]
    public void EveryDeclaredNamespace_HoldsAtLeastOneTest() =>
        Contexts
            .SelectMany(context => context.Namespaces.Select(name => (context.Name, Namespace: name)))
            .Where(entry => !NamespacesWithTests.Value.Contains(entry.Namespace))
            .Select(entry => $"{entry.Name}: {entry.Namespace}")
            .ShouldBeEmpty("this namespace declares no test, so the filter would match nothing.");

    /// <summary>
    /// Every namespace that holds a test is claimed by at least one context.
    /// </summary>
    /// <remarks>
    /// This is the direction that keeps the mechanism honest. A folder of tests
    /// no context names is a folder that never runs except in the full suite,
    /// and the person who added it is precisely the person who would have run a
    /// narrow one. Nothing else in the repository can notice: the full run
    /// still executes it and still passes.
    /// </remarks>
    [Fact]
    public void EveryTestNamespace_IsClaimedByAContext()
    {
        var claimed = Contexts.SelectMany(context => context.Namespaces).ToHashSet(StringComparer.Ordinal);

        NamespacesWithTests.Value
            .Where(name => !claimed.Contains(name))
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty("every test namespace belongs to a context, or it only ever runs in the full suite.");
    }

    /// <summary>
    /// Every source file is claimed by at least one context.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What makes picking a context from a changed file possible at all. An
    /// unclaimed file means the runner is asked which tests a change needs and
    /// honestly cannot say — and the useful answer to that is a failing test
    /// naming the file, not a narrow run that happened to miss it.
    /// </para>
    /// <para>
    /// Only C# files. A project file, a props file or a build script changes the
    /// terms for every project at once, so no single context is the right
    /// answer for one and claiming it somewhere would be arbitrary. Those are
    /// what the full suite is for.
    /// </para>
    /// </remarks>
    [Fact]
    public void EverySourceFile_IsClaimedByAContext() =>
        SourceFiles.Value
            .Where(path => !Contexts.Any(context => Claims(context, path)))
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty("declare which context covers this file, or the narrow run cannot know.");

    /// <summary>
    /// Every source prefix a context declares matches something that exists.
    /// </summary>
    /// <remarks>
    /// The mirror of the test above, and it catches the rename that the test
    /// above cannot: a folder moved with its old path left in the manifest
    /// still leaves every file claimed by the new declaration, so only the dead
    /// prefix is evidence that the file was ever moved. A dead prefix is also
    /// how a context slowly stops covering the thing its name promises.
    /// </remarks>
    [Fact]
    public void EveryDeclaredSourcePrefix_MatchesSomething() =>
        Contexts
            .SelectMany(context => context.Sources.Select(prefix => (context.Name, Prefix: prefix)))
            .Where(entry => !SourceFiles.Value.Any(path => path.StartsWith(entry.Prefix, StringComparison.Ordinal)))
            .Select(entry => $"{entry.Name}: {entry.Prefix}")
            .ShouldBeEmpty("nothing tracked lives under this prefix.");

    /// <summary>
    /// The behaviour project is run by name, and no context tries to filter it
    /// by namespace.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The scenario classes are generated at build time from the feature
    /// titles, by a name-mangling rule that belongs to the generator rather
    /// than to this repository. So they cannot be named in the manifest without
    /// reimplementing somebody else's algorithm, and a namespace filter is not
    /// available for them: the manifest runs that project whole, through a flag
    /// rather than a namespace list.
    /// </para>
    /// <para>
    /// The trap this closes is in the runner. It visits every project a context
    /// names and then runs the behaviour project separately if the flag is set,
    /// skipping it in the first pass so that a context asking for both does not
    /// run it twice. A namespace declared inside that project would therefore be
    /// skipped and never filtered for — tests silently dropped, which is the
    /// one outcome this whole file exists to prevent.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheBehaviourProject_IsRunByNameAndNeverFiltered()
    {
        Declared.Value.Projects.ShouldContainKey(BehaviourProject);

        Contexts.ShouldContain(
            context => context.Name == "specs" && context.Specs,
            "one context runs the scenarios on their own, and it is the one named for them.");

        Contexts
            .SelectMany(context => context.Namespaces.Select(name => (context.Name, Namespace: name)))
            .Where(entry => ProjectDirectoryOf(entry.Namespace) == Declared.Value.Projects[BehaviourProject])
            .Select(entry => $"{entry.Name}: {entry.Namespace}")
            .ShouldBeEmpty("the scenarios are run whole through the flag, never by namespace.");
    }

    /// <summary>
    /// The one project whose tests are generated rather than written.
    /// </summary>
    private const string BehaviourProject = "Preflight.Specs";

    /// <summary>
    /// The manifest, relative to the repository root.
    /// </summary>
    private const string ManifestPath = "tests/test-contexts.json";

    private static IReadOnlyList<DeclaredContext> Contexts => Declared.Value.Contexts;

    private static readonly Regex ContextName =
        new("^[a-z][a-z0-9-]*$", RegexOptions.None, TimeSpan.FromSeconds(5));

    /// <remarks>
    /// Matches a file-scoped declaration and a block-scoped one alike, because
    /// this repository has both and the difference is not the point. Anchored to
    /// the start of a line so that the word inside a documentation sentence is
    /// not mistaken for a declaration.
    /// </remarks>
    private static readonly Regex NamespaceDeclaration =
        new(@"^namespace\s+([A-Za-z_][\w.]*)", RegexOptions.Multiline, TimeSpan.FromSeconds(5));

    /// <remarks>
    /// The attribute spellings xUnit accepts for a test, matched on the opening
    /// bracket so that <c>FactAttribute</c> written out in full counts too. A
    /// file holding only fixtures, step definitions or helpers matches neither,
    /// which is how a namespace with no tests of its own stays out of the set a
    /// context has to claim.
    /// </remarks>
    private static readonly Regex TestAttribute =
        new(@"\[\s*(Fact|Theory)", RegexOptions.None, TimeSpan.FromSeconds(5));

    private static readonly Lazy<ContextManifest> Declared = new(ReadManifest);

    /// <summary>
    /// Every namespace under <c>tests/</c> that declares at least one test.
    /// </summary>
    private static readonly Lazy<IReadOnlySet<string>> NamespacesWithTests = new(() =>
        TrackedCSharpFilesUnder("tests/")
            .Where(file => TestAttribute.IsMatch(file.Text))
            .Select(file => NamespaceDeclaration.Match(file.Text))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>
    /// Every tracked C# file that is production code or a sample.
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> SourceFiles = new(() =>
    [
        .. from path in TrackedTree.Paths()
           where path.EndsWith(".cs", StringComparison.Ordinal)
           where path.StartsWith("src/", StringComparison.Ordinal)
               || path.StartsWith("samples/", StringComparison.Ordinal)
           select path,
    ]);

    /// <summary>
    /// Whether <paramref name="context"/> claims <paramref name="path"/>,
    /// through any of its source prefixes.
    /// </summary>
    private static bool Claims(DeclaredContext context, string path) =>
        context.Sources.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>
    /// The project directory owning <paramref name="namespaceName"/>, by
    /// longest matching prefix, or <see langword="null"/> when none does.
    /// </summary>
    /// <remarks>
    /// The same resolution the runner performs, written twice on purpose: the
    /// runner has to do it to build a command line, and this has to do it to
    /// assert the manifest is resolvable at all. A shared implementation would
    /// mean the assertion and the thing asserted agreeing by construction,
    /// which is an assertion that cannot fail.
    /// </remarks>
    private static string? ProjectDirectoryOf(string namespaceName)
    {
        var longest = string.Empty;
        string? directory = null;

        foreach (var (project, folder) in Declared.Value.Projects)
        {
            var owns = namespaceName == project
                || namespaceName.StartsWith(project + ".", StringComparison.Ordinal);

            if (owns && project.Length > longest.Length)
            {
                longest = project;
                directory = folder;
            }
        }

        return directory;
    }

    private static IReadOnlyList<(string Path, string Text)> TrackedCSharpFilesUnder(string prefix) =>
    [
        .. from path in TrackedTree.Paths()
           where path.StartsWith(prefix, StringComparison.Ordinal)
           where path.EndsWith(".cs", StringComparison.Ordinal)
           let absolute = PathFromRoot(path)
           where File.Exists(absolute)
           select (path, File.ReadAllText(absolute)),
    ];

    private static ContextManifest ReadManifest()
    {
        var text = File.ReadAllText(PathFromRoot(ManifestPath));

        return JsonSerializer.Deserialize<ContextManifest>(text, ManifestFormat)
            ?? throw new InvalidOperationException($"'{ManifestPath}' parsed to nothing.");
    }

    /// <remarks>
    /// Case-insensitive so the manifest can be written the way every other
    /// configuration file in this repository is, in camel case, without each
    /// member needing an attribute here to say so. The explanatory member the
    /// manifest carries for its readers is simply not mapped, and unmapped
    /// members are ignored by default.
    /// </remarks>
    private static readonly JsonSerializerOptions ManifestFormat =
        new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The context manifest, as it is written on disk.
    /// </summary>
    /// <param name="Projects">
    /// Test project name to its directory, relative to the repository root.
    /// </param>
    /// <param name="Contexts">The declared contexts, in the order they are listed.</param>
    /// <remarks>
    /// Nested, and the only two types in this repository that are: they are the
    /// shape of one file read by one test class, and a type of their own in a
    /// file of its own would suggest somebody else may want them.
    /// </remarks>
    internal sealed record ContextManifest(
        Dictionary<string, string> Projects,
        IReadOnlyList<DeclaredContext> Contexts);

    /// <summary>
    /// One declared context.
    /// </summary>
    /// <param name="Name">What is typed to run it.</param>
    /// <param name="Covers">The one line a person reads when choosing a context.</param>
    /// <param name="Sources">
    /// Path prefixes, relative to the repository root, whose files this context
    /// is the suite for.
    /// </param>
    /// <param name="Namespaces">The test namespaces it runs.</param>
    /// <param name="Specs">
    /// Whether it also runs the behaviour project whole. That project's tests
    /// are generated from feature titles, so they cannot be named by namespace
    /// here.
    /// </param>
    internal sealed record DeclaredContext(
        string Name,
        string Covers,
        IReadOnlyList<string> Sources,
        IReadOnlyList<string> Namespaces,
        bool Specs);
}
