// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Packages;

using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using KtsuTools.Core.Services;

/// <summary>
/// Resolves a <c>--path</c> given to a <c>packages</c> verb to the <c>.csproj</c> files it names.
/// </summary>
internal static partial class ProjectFiles
{
	/// <summary>
	/// Whether <paramref name="path"/> names a solution file, <c>.sln</c> or <c>.slnx</c>.
	/// </summary>
	internal static bool IsSolution(string path) =>
		path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
		|| path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The <c>.csproj</c> files <paramref name="path"/> names: the project itself, the projects a
	/// <c>.sln</c> or <c>.slnx</c> lists, or every project under a directory.
	/// </summary>
	/// <remarks>
	/// A solution's projects are read from the solution rather than from the folder around it, so a
	/// project left out of the solution is left alone. A listed project that is missing on disk is
	/// skipped, as <c>dotnet build</c> would fail on it anyway.
	/// </remarks>
	internal static List<string> Find(string path)
	{
		if (Directory.Exists(path))
		{
			return [.. Directory.EnumerateFiles(path, "*.csproj", RecursiveScan.Options)];
		}

		if (!File.Exists(path))
		{
			return [];
		}

		if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
		{
			return [path];
		}

		if (!IsSolution(path))
		{
			return [];
		}

		string solutionDirectory = Path.GetDirectoryName(path)!;
		IEnumerable<string> listed = path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
			? ReadSlnx(path)
			: ReadSln(path);

		return [.. listed
			.Where(relative => relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
			.Select(relative => Path.GetFullPath(Path.Combine(solutionDirectory, NormalizeSeparators(relative))))
			.Where(File.Exists)
			.Distinct(StringComparer.OrdinalIgnoreCase)];
	}

	/// <summary>
	/// The directory the projects <paramref name="path"/> names are reported relative to, and where a
	/// solution-wide file such as <c>Directory.Packages.props</c> belongs.
	/// </summary>
	internal static string BaseDirectory(string path) =>
		Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;

	private static IEnumerable<string> ReadSln(string path) =>
		File.ReadLines(path)
			.Select(line => SlnProjectRegex().Match(line))
			.Where(match => match.Success)
			.Select(match => match.Groups["path"].Value);

	private static IEnumerable<string> ReadSlnx(string path)
	{
		XDocument document;
		try
		{
			document = XDocument.Load(path);
		}
		catch (XmlException)
		{
			return [];
		}

		return document.Descendants()
			.Where(element => element.Name.LocalName == "Project")
			.Select(element => element.Attribute("Path")?.Value)
			.OfType<string>();
	}

	private static string NormalizeSeparators(string relative) =>
		relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

	[GeneratedRegex("""^\s*Project\("[^"]*"\)\s*=\s*"[^"]*"\s*,\s*"(?<path>[^"]+)"\s*,""")]
	private static partial Regex SlnProjectRegex();
}
