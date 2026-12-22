// Copyright (c) 2023-2026 ktsu-dev contributors

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ktsu.KtsuTools.Test")]
// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace KtsuTools.Packages;

using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ktsu.Semantics.Paths;
using KtsuTools.Core.Services.Process;
using NuGet.Versioning;
using Spectre.Console;

/// <summary>
/// Service for updating .NET packages and migrating to Central Package Management.
/// </summary>
public class PackagesService
{
	private const string VersionAttribute = "Version";

	/// <summary>The only <c>--source</c> the update looks versions up from: nuget.org.</summary>
	public const string NuGetSource = "nuget";

	private readonly IProcessService processService;
	private readonly HttpClient httpClient;
	private static readonly HttpClient SharedHttpClient = new();

	/// <summary>
	/// Initializes a new instance of the <see cref="PackagesService"/> class.
	/// </summary>
	/// <param name="processService">Runs the external processes the service needs.</param>
	public PackagesService(IProcessService processService)
		: this(processService, SharedHttpClient)
	{
	}

	/// <summary>
	/// Initializes a new instance of the <see cref="PackagesService"/> class that looks package
	/// versions up through <paramref name="httpClient"/>.
	/// </summary>
	/// <param name="processService">Runs the external processes the service needs.</param>
	/// <param name="httpClient">The client the nuget.org version lookups are sent through.</param>
	internal PackagesService(IProcessService processService, HttpClient httpClient)
	{
		this.processService = processService;
		this.httpClient = httpClient;
	}

	/// <summary>
	/// Whether <paramref name="source"/> names a package source the update can look versions up from.
	/// </summary>
	/// <param name="source">The <c>--source</c> value.</param>
	/// <returns>True for <c>nuget</c>, in any letter case.</returns>
	public static bool IsSupportedSource(string? source) =>
		string.Equals(source, NuGetSource, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The outcome of looking a package's latest version up: either the lookup worked, and found
	/// <see cref="Version"/> (null when no version qualifies), or it failed for <see cref="Error"/>.
	/// </summary>
	private readonly record struct VersionLookup(string? Version, string? Error)
	{
		public static VersionLookup Found(string? version) => new(version, null);

		public static VersionLookup Failed(string error) => new(null, error);
	}

	/// <summary>
	/// Updates NuGet packages in all .csproj files under the specified directory.
	/// </summary>
	public Task<int> UpdateAsync(AbsoluteDirectoryPath path, bool whatIf = false, bool includePrerelease = false, string source = "nuget", CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return UpdateInternalAsync(path.ToString(), whatIf, includePrerelease, source, ct);
	}

	/// <summary>
	/// Updates NuGet packages in a single .csproj file.
	/// </summary>
	public Task<int> UpdateAsync(AbsoluteFilePath path, bool whatIf = false, bool includePrerelease = false, string source = "nuget", CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return UpdateInternalAsync(path.ToString(), whatIf, includePrerelease, source, ct);
	}

	private async Task<int> UpdateInternalAsync(string fullPath, bool whatIf, bool includePrerelease, string source, CancellationToken ct)
	{
		_ = processService;

		if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
		{
			AnsiConsole.MarkupLine($"[red]Error: Path '{fullPath.EscapeMarkup()}' does not exist.[/]");
			return 1;
		}

		if (!IsSupportedSource(source))
		{
			AnsiConsole.MarkupLine($"[red]Error: Unsupported package source '{source.EscapeMarkup()}'. Only '{NuGetSource}' (nuget.org) is supported.[/]");
			return 1;
		}

		List<string> projectFiles = FindProjectFiles(fullPath);

		if (projectFiles.Count == 0)
		{
			return ReportNoProjects(fullPath);
		}

		AnsiConsole.MarkupLine($"[blue]Found {projectFiles.Count} project file(s).[/]");

		if (whatIf)
		{
			AnsiConsole.MarkupLine("[yellow]Running in what-if mode. No changes will be made.[/]");
		}

		(int updatedCount, int failedCount) = await AnsiConsole.Progress()
			.AutoClear(false)
			.HideCompleted(false)
			.StartAsync(async progressContext =>
			{
				ProgressTask task = progressContext.AddTask("[green]Updating packages[/]", maxValue: projectFiles.Count);
				int updatedTotal = 0;
				int failedTotal = 0;

				foreach (string projectFile in projectFiles)
				{
					ct.ThrowIfCancellationRequested();
					string relativePath = Path.GetRelativePath(ProjectFiles.BaseDirectory(fullPath), projectFile);
					(int updated, int failed) = await UpdateProjectPackagesAsync(projectFile, relativePath, whatIf, includePrerelease, ct).ConfigureAwait(false);
					updatedTotal += updated;
					failedTotal += failed;
					task.Increment(1);
				}

				return (updatedTotal, failedTotal);
			}).ConfigureAwait(false);

		AnsiConsole.MarkupLine($"[green]Done. {updatedCount} package(s) updated across {projectFiles.Count} project(s).[/]");

		// A failed lookup isn't "already latest": the package was never checked, so the run didn't do
		// what it was asked to and mustn't pass in CI as if it had.
		if (failedCount > 0)
		{
			AnsiConsole.MarkupLine($"[red]{failedCount} package(s) could not be checked or updated.[/]");
			return 1;
		}

		return 0;
	}

	/// <summary>
	/// Reports <c>PackageReference</c>s that the declaring project's source never refers to.
	/// </summary>
	public Task<int> FindUnusedAsync(AbsoluteDirectoryPath path, bool showBuildTimeOnly = false, CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return FindUnusedInternalAsync(path.ToString(), showBuildTimeOnly, ct);
	}

	/// <summary>
	/// Reports <c>PackageReference</c>s that a single project's source never refers to.
	/// </summary>
	public Task<int> FindUnusedAsync(AbsoluteFilePath path, bool showBuildTimeOnly = false, CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return FindUnusedInternalAsync(path.ToString(), showBuildTimeOnly, ct);
	}

	private Task<int> FindUnusedInternalAsync(string fullPath, bool showBuildTimeOnly, CancellationToken ct)
	{
		_ = processService;
		ct.ThrowIfCancellationRequested();

		if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
		{
			AnsiConsole.MarkupLine($"[red]Error: Path '{fullPath.EscapeMarkup()}' does not exist.[/]");
			return Task.FromResult(1);
		}

		UnusedPackageReport report = UnusedPackageAnalyzer.Analyze(fullPath);

		if (report.ProjectsScanned == 0)
		{
			return Task.FromResult(ReportNoProjects(fullPath));
		}

		RenderUnusedReport(report, fullPath, showBuildTimeOnly);
		return Task.FromResult(0);
	}

	private static void RenderUnusedReport(UnusedPackageReport report, string fullPath, bool showBuildTimeOnly)
	{
		AnsiConsole.MarkupLine($"[blue]Scanned {report.ProjectsScanned} project(s).[/]");

		List<PackageFinding> unused = [.. report.Unused];

		if (unused.Count == 0)
		{
			AnsiConsole.MarkupLine("[green]No unused package references found.[/]");
		}
		else
		{
			Table table = new();
			table.AddColumn("Project");
			table.AddColumn("Package");
			table.Border = TableBorder.Rounded;

			foreach (PackageFinding finding in unused.OrderBy(f => f.ProjectPath, StringComparer.OrdinalIgnoreCase)
				.ThenBy(f => f.PackageId, StringComparer.OrdinalIgnoreCase))
			{
				table.AddRow(DisplayPath(finding.ProjectPath, fullPath).EscapeMarkup(), finding.PackageId.EscapeMarkup());
			}

			AnsiConsole.Write(table);
			AnsiConsole.MarkupLine($"[yellow]{unused.Count} package reference(s) appear unused.[/]");
		}

		if (report.OrphanedPackageVersions.Count > 0)
		{
			AnsiConsole.MarkupLine($"[yellow]{report.OrphanedPackageVersions.Count} PackageVersion entry(s) in Directory.Packages.props are not referenced by any project:[/]");

			foreach (string packageId in report.OrphanedPackageVersions)
			{
				AnsiConsole.MarkupLine($"  {packageId.EscapeMarkup()}");
			}
		}

		if (report.OrphanCheckSkipped)
		{
			AnsiConsole.MarkupLine("[grey]Directory.Packages.props was not checked for unused PackageVersion entries: other projects may use them. Scan the repository's folder to check it.[/]");
		}

		if (showBuildTimeOnly)
		{
			RenderBuildTimeOnly(report, fullPath);
		}

		AnsiConsole.MarkupLine("[grey]Reported only. Removing a reference stays a human decision.[/]");
	}

	private static void RenderBuildTimeOnly(UnusedPackageReport report, string fullPath)
	{
		List<PackageFinding> buildTime = [.. report.BuildTimeOnly];

		if (buildTime.Count == 0)
		{
			return;
		}

		Table table = new();
		table.AddColumn("Project");
		table.AddColumn("Package");
		table.AddColumn("Held back because");
		table.Border = TableBorder.Rounded;

		foreach (PackageFinding finding in buildTime.OrderBy(f => f.ProjectPath, StringComparer.OrdinalIgnoreCase)
			.ThenBy(f => f.PackageId, StringComparer.OrdinalIgnoreCase))
		{
			table.AddRow(
				DisplayPath(finding.ProjectPath, fullPath).EscapeMarkup(),
				finding.PackageId.EscapeMarkup(),
				finding.Reason.EscapeMarkup());
		}

		AnsiConsole.Write(table);
	}

	private static string DisplayPath(string projectPath, string fullPath) =>
		Path.GetRelativePath(ProjectFiles.BaseDirectory(fullPath), projectPath);

	/// <summary>
	/// Reports that <paramref name="fullPath"/> named no projects. A directory with none is a workspace
	/// with nothing to do, so it succeeds; a file that names none, such as an empty solution or a file
	/// that is neither a project nor a solution, is a mistyped <c>--path</c> and fails.
	/// </summary>
	private static int ReportNoProjects(string fullPath)
	{
		if (Directory.Exists(fullPath))
		{
			AnsiConsole.MarkupLine("[yellow]No .csproj files found.[/]");
			return 0;
		}

		string reason = ProjectFiles.IsSolution(fullPath)
			? "lists no .csproj project that exists on disk"
			: "is not a .csproj project or a .sln/.slnx solution";
		AnsiConsole.MarkupLine($"[red]Error: '{fullPath.EscapeMarkup()}' {reason}.[/]");
		return 1;
	}

	/// <summary>
	/// Migrates projects to Central Package Management.
	/// </summary>
	public Task<int> MigrateToCpmAsync(AbsoluteDirectoryPath path, CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return MigrateToCpmInternalAsync(path.ToString(), ct);
	}

	/// <summary>
	/// Migrates a single project, or the projects a <c>.sln</c>/<c>.slnx</c> lists, to Central Package
	/// Management, writing <c>Directory.Packages.props</c> next to the file.
	/// </summary>
	public Task<int> MigrateToCpmAsync(AbsoluteFilePath path, CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return MigrateToCpmInternalAsync(path.ToString(), ct);
	}

	private async Task<int> MigrateToCpmInternalAsync(string fullPath, CancellationToken ct)
	{
		_ = processService;

		if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
		{
			AnsiConsole.MarkupLine($"[red]Error: Path '{fullPath.EscapeMarkup()}' does not exist.[/]");
			return 1;
		}

		List<string> projectFiles = FindProjectFiles(fullPath);

		if (projectFiles.Count == 0)
		{
			return ReportNoProjects(fullPath);
		}

		string propsPath = Path.Combine(ProjectFiles.BaseDirectory(fullPath), "Directory.Packages.props");

		if (File.Exists(propsPath))
		{
			AnsiConsole.MarkupLine("[yellow]Directory.Packages.props already exists. Merging.[/]");
		}

		AnsiConsole.MarkupLine($"[blue]Migrating {projectFiles.Count} project(s) to CPM...[/]");

		// NuGet package IDs are case-insensitive: two spellings of one ID must become one PackageVersion,
		// or restore reports NU1506 and the winner depends on item order.
		Dictionary<string, string> allPackages = new(StringComparer.OrdinalIgnoreCase);

		await AnsiConsole.Progress()
			.AutoClear(false)
			.HideCompleted(false)
			.StartAsync(async progressContext =>
			{
				ProgressTask collectTask = progressContext.AddTask("[green]Collecting package references[/]", maxValue: projectFiles.Count);

				foreach (string projectFile in projectFiles)
				{
					ct.ThrowIfCancellationRequested();
					Dictionary<string, string> packages = await GetPackageReferencesAsync(projectFile, ct).ConfigureAwait(false);

					foreach ((string packageName, string version) in packages)
					{
						if (!allPackages.TryGetValue(packageName, out string? existingVersion) || CompareVersions(version, existingVersion) > 0)
						{
							allPackages[packageName] = version;
						}
					}

					collectTask.Increment(1);
				}

				ProgressTask createTask = progressContext.AddTask("[green]Writing Directory.Packages.props[/]", maxValue: 1);
				if (File.Exists(propsPath))
				{
					await MergePackagesPropsAsync(propsPath, allPackages, ct).ConfigureAwait(false);
				}
				else
				{
					await CreatePackagesPropsAsync(propsPath, allPackages, ct).ConfigureAwait(false);
				}

				createTask.Increment(1);

				ProgressTask removeTask = progressContext.AddTask("[green]Removing versions from project files[/]", maxValue: projectFiles.Count);

				foreach (string projectFile in projectFiles)
				{
					ct.ThrowIfCancellationRequested();
					await RemoveVersionsFromProjectAsync(projectFile, ct).ConfigureAwait(false);
					removeTask.Increment(1);
				}
			}).ConfigureAwait(false);

		AnsiConsole.MarkupLine($"[green]Done. Migrated {allPackages.Count} package(s) to CPM.[/]");

		Table table = new();
		table.AddColumn("Package");
		table.AddColumn(VersionAttribute);
		table.Border = TableBorder.Rounded;

		foreach ((string packageName, string version) in allPackages.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
		{
			table.AddRow(packageName.EscapeMarkup(), version.EscapeMarkup());
		}

		AnsiConsole.Write(table);
		return 0;
	}

	private async Task<(int Updated, int Failed)> UpdateProjectPackagesAsync(string projectFile, string relativePath, bool whatIf, bool includePrerelease, CancellationToken ct)
	{
		Dictionary<string, string> packages = await GetPackageReferencesAsync(projectFile, ct).ConfigureAwait(false);

		if (packages.Count == 0)
		{
			return (0, 0);
		}

		int updatedCount = 0;
		int failedCount = 0;

		foreach ((string packageName, string currentVersion) in packages)
		{
			ct.ThrowIfCancellationRequested();

			if (!NuGetVersion.TryParse(currentVersion, out _))
			{
				// A property, a range or a floating version is a deliberate declaration, not a pin to bump.
				AnsiConsole.MarkupLine($"  [grey]{relativePath.EscapeMarkup()}: {packageName.EscapeMarkup()} {currentVersion.EscapeMarkup()} skipped (not a concrete version)[/]");
				continue;
			}

			VersionLookup lookup = await GetLatestVersionAsync(packageName, includePrerelease, ct).ConfigureAwait(false);

			if (lookup.Error is not null)
			{
				AnsiConsole.MarkupLine($"  [yellow]{relativePath.EscapeMarkup()}: {packageName.EscapeMarkup()} could not be checked: {lookup.Error.EscapeMarkup()}[/]");
				failedCount++;
				continue;
			}

			string? latestVersion = lookup.Version;

			if (latestVersion is null || !IsUpgrade(currentVersion, latestVersion))
			{
				continue;
			}

			AnsiConsole.MarkupLine($"  [blue]{relativePath.EscapeMarkup()}[/]: {packageName.EscapeMarkup()} [red]{currentVersion.EscapeMarkup()}[/] -> [green]{latestVersion.EscapeMarkup()}[/]");

			// Count the bump only once it is on disk: reporting an update the file doesn't hold would let
			// an unattended run believe a version moved when it didn't.
			if (!whatIf && !await UpdatePackageVersionInFileAsync(projectFile, packageName, latestVersion, ct).ConfigureAwait(false))
			{
				AnsiConsole.MarkupLine($"  [red]{relativePath.EscapeMarkup()}: {packageName.EscapeMarkup()} was not updated: its version could not be written[/]");
				failedCount++;
				continue;
			}

			updatedCount++;
		}

		return (updatedCount, failedCount);
	}

	private static async Task<Dictionary<string, string>> GetPackageReferencesAsync(string projectFile, CancellationToken ct)
	{
		Dictionary<string, string> packages = [];

		try
		{
			string content = await File.ReadAllTextAsync(projectFile, ct).ConfigureAwait(false);
			XDocument doc = XDocument.Parse(content);
			IEnumerable<XElement> packageRefs = ProjectXml.PackageReferences(doc);

			foreach (XElement packageRef in packageRefs)
			{
				string? name = packageRef.Attribute("Include")?.Value;
				string? version = ReadVersion(packageRef);

				if (name is not null && version is not null)
				{
					packages[name] = version;
				}
			}
		}
		catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
		{
			AnsiConsole.MarkupLine($"[yellow]Warning: Could not read {Path.GetFileName(projectFile).EscapeMarkup()}: {ex.Message.EscapeMarkup()}[/]");
		}

		return packages;
	}

	/// <summary>
	/// Sets <paramref name="newVersion"/> on every reference to <paramref name="packageName"/> whose
	/// current version is a concrete, older version. Properties, ranges and floating versions are left
	/// alone, and the XML declaration and line endings are written back as they were. The version is
	/// changed where it is declared: the <c>Version</c> attribute or a <c>&lt;Version&gt;</c> child
	/// element.
	/// </summary>
	/// <returns><see langword="true"/> when at least one reference was changed and the file was written.</returns>
	internal static async Task<bool> UpdatePackageVersionInFileAsync(string projectFile, string packageName, string newVersion, CancellationToken ct)
	{
		try
		{
			(string content, Encoding encoding) = await ReadWithEncodingAsync(projectFile, ct).ConfigureAwait(false);
			XDocument doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
			IEnumerable<XElement> packageRefs = ProjectXml.PackageReferences(doc);
			bool changed = false;

			foreach (XElement packageRef in packageRefs)
			{
				if (string.Equals(packageRef.Attribute("Include")?.Value, packageName, StringComparison.OrdinalIgnoreCase))
				{
					changed |= SetVersionIfUpgrade(packageRef, newVersion);
				}
			}

			if (!changed)
			{
				return false;
			}

			await File.WriteAllTextAsync(projectFile, SerializeLikeOriginal(doc, content), encoding, ct).ConfigureAwait(false);
			return true;
		}
		catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
		{
			AnsiConsole.MarkupLine($"[red]Error updating {Path.GetFileName(projectFile).EscapeMarkup()}: {ex.Message.EscapeMarkup()}[/]");
			return false;
		}
	}

	/// <summary>
	/// Sets <paramref name="newVersion"/> on one <c>PackageReference</c> when its declared version is
	/// a concrete, older one, keeping any whitespace around a <c>&lt;Version&gt;</c> element's text.
	/// </summary>
	private static bool SetVersionIfUpgrade(XElement packageRef, string newVersion)
	{
		XAttribute? attribute = packageRef.Attribute(VersionAttribute);
		if (attribute is not null)
		{
			if (!IsUpgrade(attribute.Value, newVersion))
			{
				return false;
			}

			attribute.Value = newVersion;
			return true;
		}

		XElement? element = packageRef.Element(packageRef.Name.Namespace + VersionAttribute);
		if (element is null)
		{
			return false;
		}

		string declared = element.Value;
		string currentVersion = declared.Trim();
		if (currentVersion.Length == 0 || !IsUpgrade(currentVersion, newVersion))
		{
			return false;
		}

		element.Value = declared.Replace(currentVersion, newVersion, StringComparison.Ordinal);
		return true;
	}

	private async Task<VersionLookup> GetLatestVersionAsync(string packageName, bool includePrerelease, CancellationToken ct)
	{
		try
		{
			string url = $"https://api.nuget.org/v3-flatcontainer/{packageName.ToLowerInvariant()}/index.json";
			using HttpResponseMessage response = await httpClient.GetAsync(new Uri(url), ct).ConfigureAwait(false);

			if (!response.IsSuccessStatusCode)
			{
				return VersionLookup.Failed($"nuget.org answered {(int)response.StatusCode} {response.ReasonPhrase}");
			}

			string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
			using JsonDocument doc = JsonDocument.Parse(json);

			if (!doc.RootElement.TryGetProperty("versions", out JsonElement versionsElement))
			{
				return VersionLookup.Failed("nuget.org's answer has no version list");
			}

			string? latestVersion = null;

			foreach (JsonElement versionElement in versionsElement.EnumerateArray())
			{
				string? version = versionElement.GetString();
				if (version is null)
				{
					continue;
				}

				bool isPrerelease = version.Contains('-', StringComparison.Ordinal);
				if (!includePrerelease && isPrerelease)
				{
					continue;
				}

				latestVersion = version;
			}

			return VersionLookup.Found(latestVersion);
		}
		catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
			|| (ex is TaskCanceledException && !ct.IsCancellationRequested))
		{
			return VersionLookup.Failed(ex.Message);
		}
	}

	private static async Task CreatePackagesPropsAsync(string propsPath, Dictionary<string, string> packages, CancellationToken ct)
	{
		XDocument doc = new(
			new XElement("Project",
				new XElement("PropertyGroup",
					new XElement("ManagePackageVersionsCentrally", "true")),
				new XElement("ItemGroup",
					packages.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
						.Select(kvp => new XElement("PackageVersion",
							new XAttribute("Include", kvp.Key),
							new XAttribute(VersionAttribute, kvp.Value))))));

		await File.WriteAllTextAsync(propsPath, doc.ToString(), ct).ConfigureAwait(false);
	}

	/// <summary>
	/// Adds the collected versions to an existing Directory.Packages.props without disturbing anything
	/// already in it.
	/// </summary>
	/// <remarks>
	/// An entry that is already managed centrally keeps its version unless a project asked for a higher
	/// one. Everything else in the file, such as comments, properties, GlobalPackageReference items and
	/// conditional ItemGroups, is left exactly as it was. New entries go into the first unconditional
	/// ItemGroup that already holds PackageVersion items, or into a new ItemGroup when there is none.
	/// </remarks>
	private static async Task MergePackagesPropsAsync(string propsPath, Dictionary<string, string> packages, CancellationToken ct)
	{
		(string content, Encoding encoding) = await ReadWithEncodingAsync(propsPath, ct).ConfigureAwait(false);
		XDocument doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
		XElement project = doc.Root ?? throw new InvalidDataException($"{propsPath} has no root element.");
		XNamespace ns = project.Name.Namespace;

		List<XElement> existing = [.. project.Descendants(ns + "PackageVersion")];
		XElement? itemGroup = existing
			.Select(e => e.Parent)
			.FirstOrDefault(parent => parent is not null && parent.Name == ns + "ItemGroup" && parent.Attribute("Condition") is null);

		foreach ((string packageName, string version) in packages.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
		{
			List<XElement> matches = [.. existing.Where(e => string.Equals(e.Attribute("Include")?.Value, packageName, StringComparison.OrdinalIgnoreCase))];

			if (matches.Count > 0)
			{
				foreach (XElement match in matches)
				{
					string? currentVersion = match.Attribute(VersionAttribute)?.Value;
					if (currentVersion is not null && IsUpgrade(currentVersion, version))
					{
						match.SetAttributeValue(VersionAttribute, version);
					}
				}

				continue;
			}

			XElement entry = new(ns + "PackageVersion",
				new XAttribute("Include", packageName),
				new XAttribute(VersionAttribute, version));

			if (itemGroup is null)
			{
				itemGroup = new XElement(ns + "ItemGroup");
				AppendIndented(project, itemGroup);
			}

			AppendIndented(itemGroup, entry);
			existing.Add(entry);
		}

		await File.WriteAllTextAsync(propsPath, SerializeLikeOriginal(doc, content), encoding, ct).ConfigureAwait(false);
	}

	/// <summary>
	/// Reads a file along with the encoding to write it back in, so a rewrite keeps the byte order
	/// mark it had, or the lack of one. Visual Studio writes csproj and props files with a BOM, which
	/// <c>File.ReadAllTextAsync</c> hides and a default <c>File.WriteAllTextAsync</c> drops.
	/// </summary>
	private static async Task<(string Content, Encoding Encoding)> ReadWithEncodingAsync(string path, CancellationToken ct)
	{
		// Without a byte order mark the reader keeps this BOM-less UTF-8, so the file stays without one.
		using StreamReader reader = new(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
		string content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
		return (content, reader.CurrentEncoding);
	}

	/// <summary>
	/// Writes a whitespace-preserving document back out with the XML declaration and the line endings
	/// of the text it was parsed from.
	/// </summary>
	private static string SerializeLikeOriginal(XDocument doc, string originalContent)
	{
		// ToString drops the declaration. The whitespace that followed it is still a node of the
		// document, so only add a line break when there is none.
		string declaration = doc.Declaration is null
			? string.Empty
			: doc.Declaration + (doc.FirstNode is XText ? string.Empty : "\n");
		string text = declaration + doc.ToString(SaveOptions.DisableFormatting);

		// Parsing normalizes line endings to \n and ToString writes Environment.NewLine, so put back
		// the ones the file was written with.
		return text.ReplaceLineEndings(originalContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
	}

	/// <summary>
	/// Appends an element on its own line, copying the indentation already used around the parent so
	/// a whitespace-preserving document stays readable.
	/// </summary>
	private static void AppendIndented(XElement parent, XElement child)
	{
		string parentIndent = parent.PreviousNode is XText { Value: string before } && string.IsNullOrWhiteSpace(before)
			? before
			: "\n";
		XElement? lastSibling = parent.Elements().LastOrDefault();

		if (lastSibling is not null)
		{
			string separator = lastSibling.PreviousNode is XText { Value: string text } && string.IsNullOrWhiteSpace(text)
				? text
				: parentIndent + "  ";
			lastSibling.AddAfterSelf(new XText(separator), child);
			return;
		}

		if (parent.LastNode is XText { Value: string closing } trailing && string.IsNullOrWhiteSpace(closing))
		{
			trailing.Remove();
		}

		parent.Add(new XText(parentIndent + "  "), child, new XText(parentIndent));
	}

	/// <summary>
	/// The version a <c>PackageReference</c> asks for, from its <c>Version</c> attribute or, when it has
	/// none, from a <c>&lt;Version&gt;</c> child element.
	/// </summary>
	private static string? ReadVersion(XElement packageRef) =>
		packageRef.Attribute(VersionAttribute)?.Value
		?? packageRef.Element(packageRef.Name.Namespace + VersionAttribute)?.Value.Trim();

	/// <summary>
	/// Removes the version from every <c>PackageReference</c>, whether it is an attribute or a
	/// <c>&lt;Version&gt;</c> child element, and writes the project back with its declaration, line
	/// endings and byte order mark as they were, so the diff shows only the removed versions.
	/// </summary>
	private static async Task RemoveVersionsFromProjectAsync(string projectFile, CancellationToken ct)
	{
		try
		{
			(string content, Encoding encoding) = await ReadWithEncodingAsync(projectFile, ct).ConfigureAwait(false);
			XDocument doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
			List<XElement> packageRefs = [.. ProjectXml.PackageReferences(doc)];

			foreach (XElement packageRef in packageRefs)
			{
				packageRef.Attribute(VersionAttribute)?.Remove();

				foreach (XElement versionElement in packageRef.Elements(packageRef.Name.Namespace + VersionAttribute).ToList())
				{
					if (versionElement.PreviousNode is XText { Value: string before } indent && string.IsNullOrWhiteSpace(before))
					{
						indent.Remove();
					}

					versionElement.Remove();
				}

				// A reference whose only child was its version is left holding just the whitespace that
				// closed it, so collapse it to a self-closing element like the attribute form.
				if (!packageRef.HasElements && packageRef.Nodes().All(n => n is XText { Value: string text } && string.IsNullOrWhiteSpace(text)))
				{
					packageRef.RemoveNodes();
				}
			}

			await File.WriteAllTextAsync(projectFile, SerializeLikeOriginal(doc, content), encoding, ct).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
		{
			AnsiConsole.MarkupLine($"[yellow]Warning: Could not update {Path.GetFileName(projectFile).EscapeMarkup()}: {ex.Message.EscapeMarkup()}[/]");
		}
	}

	private static List<string> FindProjectFiles(string path) => ProjectFiles.Find(path);

	/// <summary>
	/// Compares two versions by NuGet's SemVer rules, prerelease labels included. A version that is not
	/// concrete, such as <c>$(Property)</c>, a range or <c>4.*</c>, sorts below any concrete one and
	/// equal to another non-concrete one, so it never displaces a real version.
	/// </summary>
	internal static int CompareVersions(string version1, string version2)
	{
		bool parsed1 = NuGetVersion.TryParse(version1, out NuGetVersion? v1);
		bool parsed2 = NuGetVersion.TryParse(version2, out NuGetVersion? v2);

		return (parsed1, parsed2) switch
		{
			(true, true) => v1!.CompareTo(v2),
			(true, false) => 1,
			(false, true) => -1,
			_ => 0,
		};
	}

	/// <summary>
	/// Whether moving from <paramref name="currentVersion"/> to <paramref name="latestVersion"/> is an
	/// upgrade. Only a concrete current version can be upgraded.
	/// </summary>
	internal static bool IsUpgrade(string currentVersion, string latestVersion) =>
		NuGetVersion.TryParse(currentVersion, out NuGetVersion? current) &&
		NuGetVersion.TryParse(latestVersion, out NuGetVersion? latest) &&
		latest > current;
}
