// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using ktsu.Semantics.Paths;
using KtsuTools.Core.Services.Process;
using KtsuTools.Packages;
using Moq;

/// <summary>
/// Covers the <c>packages</c> verbs given a <c>.sln</c> or <c>.slnx</c> as <c>--path</c>, which their
/// help documents: the solution's projects are the ones processed, and a file that names no project
/// fails rather than reporting an empty success.
/// </summary>
[TestClass]
public class PackagesSolutionPathTests
{
	private string root = string.Empty;

	[TestInitialize]
	public void CreateWorkspace()
	{
		root = Path.Combine(Path.GetTempPath(), "ktsu-packages-sln-" + Guid.NewGuid().ToString("N"));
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

	private void WriteProject(string name, string package)
	{
		string projectDirectory = Path.Combine(root, "src", name);
		Directory.CreateDirectory(projectDirectory);
		File.WriteAllText(Path.Combine(projectDirectory, name + ".csproj"), $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <ItemGroup>
			    <PackageReference Include="{package}" Version="1.0.0" />
			  </ItemGroup>
			</Project>
			""");
		File.WriteAllText(Path.Combine(projectDirectory, "Program.cs"), $"namespace {name}; internal static class Program {{ }}");
	}

	/// <summary>
	/// Writes a solution listing only <c>Listed</c>, beside a project <c>Unlisted</c> the solution leaves out.
	/// </summary>
	private AbsoluteFilePath WriteSolution(string extension)
	{
		WriteProject("Listed", "Listed.Package");
		WriteProject("Unlisted", "Unlisted.Package");

		string solutionPath = Path.Combine(root, "Sample" + extension);
		File.WriteAllText(solutionPath, extension == ".slnx"
			? """
				<Solution>
				  <Folder Name="/src/">
				    <Project Path="src/Listed/Listed.csproj" />
				  </Folder>
				</Solution>
				"""
			: """

				Microsoft Visual Studio Solution File, Format Version 12.00
				# Visual Studio Version 17
				Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
				EndProject
				Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Listed", "src\Listed\Listed.csproj", "{22222222-2222-2222-2222-222222222222}"
				EndProject
				Global
				EndGlobal
				""");
		return AbsoluteFilePath.Create<AbsoluteFilePath>(solutionPath);
	}

	private static PackagesService BuildService() => new(Mock.Of<IProcessService>());

	[TestMethod]
	[DataRow(".sln")]
	[DataRow(".slnx")]
	public async Task FindUnusedScansTheSolutionsProjects(string extension)
	{
		AbsoluteFilePath solution = WriteSolution(extension);
		int exitCode = -1;

		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await BuildService().FindUnusedAsync(solution).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		StringAssert.Contains(output, "Scanned 1 project(s).", StringComparison.Ordinal);
		StringAssert.Contains(output, "Listed.Package", StringComparison.Ordinal);
		Assert.IsFalse(output.Contains("Unlisted.Package", StringComparison.Ordinal), output);
	}

	[TestMethod]
	[DataRow(".sln")]
	[DataRow(".slnx")]
	public async Task UpdateReadsTheSolutionsProjects(string extension)
	{
		AbsoluteFilePath solution = WriteSolution(extension);
		int exitCode = -1;

		// No HTTP client is reachable here, so the one listed package fails its lookup: the point is
		// that it is the listed project's package that gets looked up, and only that one.
		using FailingHandler handler = new();
		using HttpClient httpClient = new(handler, disposeHandler: false);
		PackagesService service = new(Mock.Of<IProcessService>(), httpClient);
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await service.UpdateAsync(solution, whatIf: true).ConfigureAwait(false)).ConfigureAwait(false);

		StringAssert.Contains(output, "Found 1 project file(s).", StringComparison.Ordinal);
		StringAssert.Contains(output, "Listed.Package could not be checked", StringComparison.Ordinal);
		Assert.IsFalse(output.Contains("Unlisted.Package", StringComparison.Ordinal), output);
		Assert.AreEqual(1, exitCode, output);
	}

	[TestMethod]
	[DataRow(".sln")]
	[DataRow(".slnx")]
	public async Task MigrateCpmMigratesTheSolutionsProjectsBesideTheSolution(string extension)
	{
		AbsoluteFilePath solution = WriteSolution(extension);
		int exitCode = -1;

		string output = await ConsoleCapture.CaptureAsync(async () =>
			exitCode = await BuildService().MigrateToCpmAsync(solution).ConfigureAwait(false)).ConfigureAwait(false);

		Assert.AreEqual(0, exitCode, output);
		string props = await File.ReadAllTextAsync(Path.Combine(root, "Directory.Packages.props")).ConfigureAwait(false);
		StringAssert.Contains(props, "Listed.Package", StringComparison.Ordinal);
		Assert.IsFalse(props.Contains("Unlisted.Package", StringComparison.Ordinal), props);
	}

	[TestMethod]
	public async Task EachVerbFailsOnASolutionWithNoProjects()
	{
		string solutionPath = Path.Combine(root, "Empty.slnx");
		await File.WriteAllTextAsync(solutionPath, "<Solution />").ConfigureAwait(false);
		AbsoluteFilePath solution = AbsoluteFilePath.Create<AbsoluteFilePath>(solutionPath);
		PackagesService service = BuildService();
		int update = -1;
		int findUnused = -1;
		int migrate = -1;

		string output = await ConsoleCapture.CaptureAsync(async () =>
		{
			update = await service.UpdateAsync(solution, whatIf: true).ConfigureAwait(false);
			findUnused = await service.FindUnusedAsync(solution).ConfigureAwait(false);
			migrate = await service.MigrateToCpmAsync(solution).ConfigureAwait(false);
		}).ConfigureAwait(false);

		Assert.AreEqual(1, update, output);
		Assert.AreEqual(1, findUnused, output);
		Assert.AreEqual(1, migrate, output);
		StringAssert.Contains(output, "lists no .csproj project", StringComparison.Ordinal);
	}

	private sealed class FailingHandler : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			throw new HttpRequestException("No such host is known.");
	}
}
