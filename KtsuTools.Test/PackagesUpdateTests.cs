// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Xml.Linq;
using ktsu.Semantics.Paths;
using KtsuTools.Core.Services.Process;
using KtsuTools.Packages;
using Moq;

/// <summary>
/// Covers how <c>packages update</c> decides whether a declared version can be bumped, and what it
/// writes back to the project file when it does.
/// </summary>
[TestClass]
public class PackagesUpdateTests
{
	private string root = string.Empty;

	[TestInitialize]
	public void CreateWorkspace()
	{
		root = Path.Join(Path.GetTempPath(), "ktsu-packages-update-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
	}

	[TestCleanup]
	public void RemoveWorkspace()
	{
		if (Directory.Exists(root))
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow("$(NjVer)")]
	[DataRow("[3.0.0,4.0.0)")]
	[DataRow("4.*")]
	public void IsUpgradeRejectsVersionsThatAreNotConcrete(string declared)
	{
		Assert.IsFalse(PackagesService.IsUpgrade(declared, "99.0.0"), $"'{declared}' is a deliberate declaration, not a pin to bump.");
	}

	[TestMethod]
	public void IsUpgradeMovesAPrereleaseToItsStableRelease()
	{
		Assert.IsTrue(PackagesService.IsUpgrade("1.0.0-beta", "1.0.0"));
		Assert.IsFalse(PackagesService.IsUpgrade("1.0.0", "1.0.0-beta"));
		Assert.IsFalse(PackagesService.IsUpgrade("1.0.0", "1.0.0"));
	}

	[TestMethod]
	public void CompareVersionsOrdersPrereleasesBelowTheirRelease()
	{
		Assert.IsTrue(PackagesService.CompareVersions("1.0.0", "1.0.0-beta") > 0);
		Assert.IsTrue(PackagesService.CompareVersions("1.0.0-beta.2", "1.0.0-beta.10") < 0);
		Assert.IsTrue(PackagesService.CompareVersions("2.0.0", "10.0.0") < 0);
	}

	[TestMethod]
	public async Task UpdateLeavesNonConcreteVersionsAndTheDeclarationAlone()
	{
		string original = string.Join("\r\n",
			"<?xml version=\"1.0\" encoding=\"utf-8\"?>",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Property.Pkg\" Version=\"$(NjVer)\" />",
			"    <PackageReference Include=\"Range.Pkg\" Version=\"[3.0.0,4.0.0)\" />",
			"    <PackageReference Include=\"Float.Pkg\" Version=\"4.*\" />",
			"    <PackageReference Include=\"Pinned.Pkg\" Version=\"12.0.1\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		string projectPath = Path.Join(root, "Sample.csproj");
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		foreach (string package in new[] { "Property.Pkg", "Range.Pkg", "Float.Pkg", "Pinned.Pkg" })
		{
			await PackagesService.UpdatePackageVersionInFileAsync(projectPath, package, "13.0.4", CancellationToken.None).ConfigureAwait(false);
		}

		string updated = await File.ReadAllTextAsync(projectPath).ConfigureAwait(false);
		Assert.AreEqual(original.Replace("Version=\"12.0.1\"", "Version=\"13.0.4\"", StringComparison.Ordinal), updated);
	}

	[TestMethod]
	public void CompareVersionsSortsNonConcreteVersionsBelowConcreteOnes()
	{
		Assert.IsTrue(PackagesService.CompareVersions("1.0.0", "$(NjVer)") > 0);
		Assert.IsTrue(PackagesService.CompareVersions("4.*", "0.0.1") < 0);
		Assert.AreEqual(0, PackagesService.CompareVersions("$(A)", "[1.0,2.0)"));
	}

	[TestMethod]
	public async Task UpdateReportsNonConcreteVersionsAsSkippedAndLeavesThemAlone()
	{
		string original = string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Property.Pkg\" Version=\"$(NjVer)\" />",
			"    <PackageReference Include=\"Float.Pkg\" Version=\"4.*\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		string projectPath = Path.Join(root, "Sample.csproj");
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		PackagesService service = new(Mock.Of<IProcessService>());
		int exitCode = -1;
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await service.UpdateAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode);
		StringAssert.Contains(output, "Property.Pkg $(NjVer) skipped", StringComparison.Ordinal);
		StringAssert.Contains(output, "Float.Pkg 4.* skipped", StringComparison.Ordinal);
		StringAssert.Contains(output, "0 package(s) updated", StringComparison.Ordinal);
		Assert.AreEqual(original, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	private async Task<string> WritePinnedProjectAsync()
	{
		string projectPath = Path.Join(root, "Sample.csproj");
		await File.WriteAllTextAsync(projectPath, string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Pinned.Pkg\" Version=\"12.0.1\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty)).ConfigureAwait(false);
		return projectPath;
	}

	private async Task<(int ExitCode, string Output)> RunUpdateAsync(Func<HttpRequestMessage, HttpResponseMessage> respond, string source = PackagesService.NuGetSource)
	{
		using StubHandler handler = new(respond);
		using HttpClient httpClient = new(handler, disposeHandler: false);
		PackagesService service = new(Mock.Of<IProcessService>(), httpClient);
		int exitCode = -1;
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await service.UpdateAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root), source: source).ConfigureAwait(false)).ConfigureAwait(false);
		return (exitCode, output);
	}

	[TestMethod]
	public async Task UpdateFailsWhenAVersionLookupCannotReachNuGet()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);
		string original = await File.ReadAllTextAsync(projectPath).ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => throw new HttpRequestException("No such host is known.")).ConfigureAwait(false);

		Assert.AreEqual(1, exitCode, output);
		StringAssert.Contains(output, "Pinned.Pkg could not be checked", StringComparison.Ordinal);
		StringAssert.Contains(output, "1 package(s) could not be checked", StringComparison.Ordinal);
		Assert.AreEqual(original, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task UpdateFailsWhenNuGetAnswersWithAnError()
	{
		_ = await WritePinnedProjectAsync().ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)).ConfigureAwait(false);

		Assert.AreEqual(1, exitCode, output);
		StringAssert.Contains(output, "429", StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task UpdateBumpsAPinWhenTheLookupWorks()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
		{
			Content = new StringContent(RegistrationJson("12.0.1", "13.0.4", "14.0.0-beta")),
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "1 package(s) updated", StringComparison.Ordinal);
		StringAssert.Contains(await File.ReadAllTextAsync(projectPath).ConfigureAwait(false), "Version=\"13.0.4\"", StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task UpdateNeverBumpsToAnUnlistedVersion()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);
		List<string> asked = [];

		(int exitCode, string output) = await RunUpdateAsync(request =>
		{
			asked.Add(request.RequestUri!.AbsoluteUri);
			return Versions(RegistrationJson("12.0.1", "13.0.4", "!14.0.0"));
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		string project = await File.ReadAllTextAsync(projectPath).ConfigureAwait(false);
		StringAssert.Contains(project, "Version=\"13.0.4\"", StringComparison.Ordinal, "14.0.0 is unlisted, so 13.0.4 is the newest version the author still offers.");
		Assert.AreEqual("https://api.nuget.org/v3/registration5-gz-semver2/pinned.pkg/index.json", asked.Single());
	}

	[TestMethod]
	public async Task UpdatePicksTheHighestVersionWhateverOrderNuGetListsThemIn()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => Versions(RegistrationJson("13.0.4", "12.0.10", "12.0.2"))).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(await File.ReadAllTextAsync(projectPath).ConfigureAwait(false), "Version=\"13.0.4\"", StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task UpdateFetchesLinkedPagesNewestFirstAndSkipsAPageWithNothingListed()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);
		const string Base = "https://api.nuget.org/v3/registration5-gz-semver2/pinned.pkg/";
		List<string> asked = [];

		(int exitCode, string output) = await RunUpdateAsync(request =>
		{
			string uri = request.RequestUri!.AbsoluteUri;
			asked.Add(uri);
			return uri switch
			{
				Base + "index.json" => Versions($$"""{"count":3,"items":[{"@id":"{{Base}}page/1.json"},{"@id":"{{Base}}page/2.json"},{"@id":"{{Base}}page/3.json"}]}"""),
				Base + "page/3.json" => Versions($$"""{"items":{{RegistrationLeaves("!15.0.0", "!14.0.0")}}}"""),
				Base + "page/2.json" => Versions($$"""{"items":{{RegistrationLeaves("12.0.1", "13.0.4")}}}"""),
				_ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
			};
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(await File.ReadAllTextAsync(projectPath).ConfigureAwait(false), "Version=\"13.0.4\"", StringComparison.Ordinal);
		CollectionAssert.AreEqual(new[] { Base + "index.json", Base + "page/3.json", Base + "page/2.json" }, asked, "Pages hold ascending versions, so the lookup stops at the newest page with a listed version.");
	}

	[TestMethod]
	public async Task UpdateBumpsAVersionDeclaredAsAChildElement()
	{
		string projectPath = Path.Join(root, "Sample.csproj");
		string original = string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Pinned.Pkg\">",
			"      <Version>12.0.1</Version>",
			"    </PackageReference>",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
		{
			Content = new StringContent(RegistrationJson("12.0.1", "13.0.4")),
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "1 package(s) updated", StringComparison.Ordinal);
		Assert.AreEqual(
			original.Replace("<Version>12.0.1</Version>", "<Version>13.0.4</Version>", StringComparison.Ordinal),
			await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task UpdateVersionInFileKeepsWhitespaceAroundAChildElementVersion()
	{
		string projectPath = Path.Join(root, "Sample.csproj");
		string original = string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Pinned.Pkg\">",
			"      <Version> 12.0.1 </Version>",
			"    </PackageReference>",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		bool changed = await PackagesService.UpdatePackageVersionInFileAsync(projectPath, "Pinned.Pkg", "13.0.4", CancellationToken.None).ConfigureAwait(false);

		Assert.IsTrue(changed);
		Assert.AreEqual(
			original.Replace("12.0.1", "13.0.4", StringComparison.Ordinal),
			await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task UpdateVersionInFileReportsNoChangeAndLeavesTheFileAloneWhenNothingIsBumped()
	{
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);
		File.SetLastWriteTimeUtc(projectPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

		bool changed = await PackagesService.UpdatePackageVersionInFileAsync(projectPath, "Other.Pkg", "13.0.4", CancellationToken.None).ConfigureAwait(false);

		Assert.IsFalse(changed);
		Assert.AreEqual(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(projectPath));
	}

	[TestMethod]
	public async Task UpdateFailsWhenTheVersionCannotBeWrittenBack()
	{
		// The project changes under the run between the lookup and the write, so there is nothing
		// left to bump: the run must not report an update the file doesn't hold.
		string projectPath = await WritePinnedProjectAsync().ConfigureAwait(false);
		const string Replaced = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n";

		(int exitCode, string output) = await RunUpdateAsync(_ =>
		{
			File.WriteAllText(projectPath, Replaced);
			return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
			{
				Content = new StringContent(RegistrationJson("12.0.1", "13.0.4")),
			};
		}).ConfigureAwait(false);

		Assert.AreEqual(1, exitCode, output);
		StringAssert.Contains(output, "Pinned.Pkg was not updated", StringComparison.Ordinal);
		StringAssert.Contains(output, "0 package(s) updated", StringComparison.Ordinal);
		StringAssert.Contains(output, "1 package(s) could not be checked or updated", StringComparison.Ordinal);
		Assert.AreEqual(Replaced, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	[DataRow("<PackageReference Include=\"Pinned.Pkg\" Version=\"14.0.0\" />")]
	[DataRow("<PackageReference Include=\"Pinned.Pkg\"><Version>14.0.0</Version></PackageReference>")]
	[DataRow("<PackageReference Include=\"Pinned.Pkg\"><Version>  </Version></PackageReference>")]
	[DataRow("<PackageReference Include=\"Pinned.Pkg\" />")]
	public async Task UpdateVersionInFileLeavesAReferenceWithNothingToBumpAlone(string reference)
	{
		string projectPath = Path.Join(root, "Sample.csproj");
		string original = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    " + reference + "\n  </ItemGroup>\n</Project>\n";
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		bool changed = await PackagesService.UpdatePackageVersionInFileAsync(projectPath, "Pinned.Pkg", "13.0.4", CancellationToken.None).ConfigureAwait(false);

		Assert.IsFalse(changed);
		Assert.AreEqual(original, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	[DataRow("nuget.org")]
	[DataRow("https://api.nuget.org/v3/index.json")]
	public async Task UpdateRefusesAnUnsupportedSource(string source)
	{
		_ = await WritePinnedProjectAsync().ConfigureAwait(false);
		bool asked = false;

		(int exitCode, string output) = await RunUpdateAsync(
			_ =>
			{
				asked = true;
				return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
			},
			source).ConfigureAwait(false);

		Assert.AreEqual(1, exitCode, output);
		StringAssert.Contains(output, "Unsupported package source", StringComparison.Ordinal);
		Assert.IsFalse(asked, "An unsupported source must be refused before any lookup.");
	}

	[TestMethod]
	[DataRow("nuget", true)]
	[DataRow("NuGet", true)]
	[DataRow("nuget.org", false)]
	[DataRow("https://api.nuget.org/v3/index.json", false)]
	public void UpdateCommandValidatesTheSource(string source, bool valid)
	{
		KtsuTools.Commands.PackagesUpdateCommand.Settings settings = new() { Path = root, Source = source };

		Assert.AreEqual(valid, settings.Validate().Successful);
	}

	private async Task<(string PropsPath, string ProjectPath, string ProjectOriginal)> WriteCpmLayoutAsync(string centralVersion = "12.0.1")
	{
		string propsPath = Path.Join(root, "Directory.Packages.props");
		await File.WriteAllTextAsync(propsPath, string.Join("\n",
			"<?xml version=\"1.0\" encoding=\"utf-8\"?>",
			"<Project>",
			"  <PropertyGroup>",
			"    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>",
			"  </PropertyGroup>",
			"  <ItemGroup>",
			"    <!-- pinned for the whole repository -->",
			"    <PackageVersion Include=\"Central.Pkg\" Version=\"" + centralVersion + "\" />",
			"    <PackageVersion Include=\"Unused.Pkg\" Version=\"1.0.0\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty)).ConfigureAwait(false);

		string projectDirectory = Path.Join(root, "src", "App");
		Directory.CreateDirectory(projectDirectory);
		string projectPath = Path.Join(projectDirectory, "App.csproj");
		string projectOriginal = string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Central.Pkg\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		await File.WriteAllTextAsync(projectPath, projectOriginal).ConfigureAwait(false);
		return (propsPath, projectPath, projectOriginal);
	}

	private static HttpResponseMessage Versions(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };

	/// <summary>
	/// A nuget.org registration index with one inlined page holding <paramref name="versions"/>. A version
	/// written with a leading <c>!</c> is unlisted.
	/// </summary>
	private static string RegistrationJson(params string[] versions) =>
		$$$"""{"count":1,"items":[{"count":{{{versions.Length}}},"items":{{{RegistrationLeaves(versions)}}}}]}""";

	/// <summary>
	/// A JSON array of registration leaves for <paramref name="versions"/>. A version written with a
	/// leading <c>!</c> is unlisted.
	/// </summary>
	private static string RegistrationLeaves(params string[] versions) =>
		"[" + string.Join(",", versions.Select(version => version.StartsWith('!')
			? $$$"""{"catalogEntry":{"version":"{{{version[1..]}}}","listed":false}}"""
			: $$$"""{"catalogEntry":{"version":"{{{version}}}"}}""")) + "]";

	[TestMethod]
	public async Task UpdateBumpsAnOutdatedCentralPackageVersionAndLeavesTheProjectAlone()
	{
		(string propsPath, string projectPath, string projectOriginal) = await WriteCpmLayoutAsync().ConfigureAwait(false);
		string propsOriginal = await File.ReadAllTextAsync(propsPath).ConfigureAwait(false);
		List<string> asked = [];

		(int exitCode, string output) = await RunUpdateAsync(request =>
		{
			asked.Add(request.RequestUri!.AbsolutePath);
			return Versions(RegistrationJson("12.0.1", "13.0.4"));
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "1 package(s) updated", StringComparison.Ordinal);
		StringAssert.Contains(output, "Directory.Packages.props", StringComparison.Ordinal);
		Assert.AreEqual(
			propsOriginal.Replace("Version=\"12.0.1\"", "Version=\"13.0.4\"", StringComparison.Ordinal),
			await File.ReadAllTextAsync(propsPath).ConfigureAwait(false),
			"Only the referenced central version moves; comments, properties and unreferenced entries stay as written.");
		Assert.AreEqual(projectOriginal, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
		Assert.AreEqual(1, asked.Count, "Only the referenced package is looked up: " + string.Join(", ", asked));
	}

	[TestMethod]
	public async Task UpdateWhatIfListsAPendingCentralUpdateWithoutWritingIt()
	{
		(string propsPath, string projectPath, string projectOriginal) = await WriteCpmLayoutAsync().ConfigureAwait(false);
		string propsOriginal = await File.ReadAllTextAsync(propsPath).ConfigureAwait(false);

		using StubHandler handler = new(_ => Versions(RegistrationJson("12.0.1", "13.0.4")));
		using HttpClient httpClient = new(handler, disposeHandler: false);
		PackagesService service = new(Mock.Of<IProcessService>(), httpClient);
		int exitCode = -1;
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await service.UpdateAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root), whatIf: true).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "Central.Pkg", StringComparison.Ordinal);
		StringAssert.Contains(output, "13.0.4", StringComparison.Ordinal);
		Assert.AreEqual(propsOriginal, await File.ReadAllTextAsync(propsPath).ConfigureAwait(false));
		Assert.AreEqual(projectOriginal, await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task UpdateLooksACentralPackageUpOnceForEveryProjectThatReferencesIt()
	{
		(string propsPath, _, _) = await WriteCpmLayoutAsync().ConfigureAwait(false);
		string otherDirectory = Path.Join(root, "src", "Other");
		Directory.CreateDirectory(otherDirectory);
		await File.WriteAllTextAsync(Path.Join(otherDirectory, "Other.csproj"),
			"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"central.pkg\" />\n  </ItemGroup>\n</Project>\n").ConfigureAwait(false);
		int asked = 0;

		(int exitCode, string output) = await RunUpdateAsync(_ =>
		{
			asked++;
			return Versions(RegistrationJson("13.0.4"));
		}).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		Assert.AreEqual(1, asked);
		StringAssert.Contains(output, "1 package(s) updated", StringComparison.Ordinal);
		StringAssert.Contains(await File.ReadAllTextAsync(propsPath).ConfigureAwait(false), "Include=\"Central.Pkg\" Version=\"13.0.4\"", StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task UpdateLeavesACentralVersionThatIsAPropertyAlone()
	{
		(string propsPath, _, _) = await WriteCpmLayoutAsync("$(CentralVer)").ConfigureAwait(false);
		string propsOriginal = await File.ReadAllTextAsync(propsPath).ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => Versions(RegistrationJson("13.0.4"))).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "Central.Pkg $(CentralVer) skipped", StringComparison.Ordinal);
		Assert.AreEqual(propsOriginal, await File.ReadAllTextAsync(propsPath).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task UpdateBumpsAVersionOverrideInTheProject()
	{
		(string propsPath, string projectPath, _) = await WriteCpmLayoutAsync().ConfigureAwait(false);
		string propsOriginal = await File.ReadAllTextAsync(propsPath).ConfigureAwait(false);
		string projectOriginal = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Central.Pkg\" VersionOverride=\"11.0.0\" />\n  </ItemGroup>\n</Project>\n";
		await File.WriteAllTextAsync(projectPath, projectOriginal).ConfigureAwait(false);

		(int exitCode, string output) = await RunUpdateAsync(_ => Versions(RegistrationJson("11.0.0", "13.0.4"))).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "1 package(s) updated", StringComparison.Ordinal);
		Assert.AreEqual(
			projectOriginal.Replace("VersionOverride=\"11.0.0\"", "VersionOverride=\"13.0.4\"", StringComparison.Ordinal),
			await File.ReadAllTextAsync(projectPath).ConfigureAwait(false));
		Assert.AreEqual(propsOriginal, await File.ReadAllTextAsync(propsPath).ConfigureAwait(false), "The override is the project's own version; the central one is not this project's to move.");
	}

	[TestMethod]
	public void FindCentralPackagesFileTakesTheNearestPropsAtOrAboveTheProject()
	{
		string nested = Path.Join(root, "a", "b");
		Directory.CreateDirectory(nested);
		File.WriteAllText(Path.Join(root, "Directory.Packages.props"), "<Project />");
		Assert.AreEqual(Path.Join(root, "Directory.Packages.props"), PackagesService.FindCentralPackagesFile(Path.Join(nested, "B.csproj")));

		File.WriteAllText(Path.Join(root, "a", "Directory.Packages.props"), "<Project />");
		Assert.AreEqual(Path.Join(root, "a", "Directory.Packages.props"), PackagesService.FindCentralPackagesFile(Path.Join(nested, "B.csproj")));
	}

	private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(respond(request));
	}

	[TestMethod]
	public async Task MigrateToCpmKeepsACentralVersionThatIsAProperty()
	{
		string propsPath = Path.Join(root, "Directory.Packages.props");
		await File.WriteAllTextAsync(propsPath, string.Join("\n",
			"<?xml version=\"1.0\" encoding=\"utf-8\"?>",
			"<Project>",
			"  <ItemGroup>",
			"    <PackageVersion Include=\"Central.Pkg\" Version=\"$(CentralVer)\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty)).ConfigureAwait(false);

		string projectDirectory = Path.Join(root, "App");
		Directory.CreateDirectory(projectDirectory);
		await File.WriteAllTextAsync(Path.Join(projectDirectory, "App.csproj"), string.Join("\n",
			"<Project Sdk=\"Microsoft.NET.Sdk\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Central.Pkg\" Version=\"2.0.0\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty)).ConfigureAwait(false);

		PackagesService service = new(Mock.Of<IProcessService>());
		await ConsoleCapture.CaptureAsync(() => service.MigrateToCpmAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root))).ConfigureAwait(false);

		string props = await File.ReadAllTextAsync(propsPath).ConfigureAwait(false);
		Assert.AreEqual(
			"$(CentralVer)",
			XDocument.Parse(props).Descendants("PackageVersion").Single().Attribute("Version")?.Value,
			"A concrete project version must not overwrite a central property indirection.");
		Assert.IsTrue(props.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Project>", StringComparison.Ordinal), "The declaration is kept, with no blank line added after it.");
	}

	[TestMethod]
	public async Task UpdateRewritesAReferenceInTheMsBuild2003Namespace()
	{
		string original = string.Join("\n",
			"<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">",
			"  <ItemGroup>",
			"    <PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.1\" />",
			"  </ItemGroup>",
			"</Project>",
			string.Empty);
		string projectPath = Path.Join(root, "Legacy.csproj");
		await File.WriteAllTextAsync(projectPath, original).ConfigureAwait(false);

		await PackagesService.UpdatePackageVersionInFileAsync(projectPath, "Newtonsoft.Json", "13.0.4", CancellationToken.None).ConfigureAwait(false);

		string updated = await File.ReadAllTextAsync(projectPath).ConfigureAwait(false);
		Assert.AreEqual(original.Replace("Version=\"12.0.1\"", "Version=\"13.0.4\"", StringComparison.Ordinal), updated);
	}
}
