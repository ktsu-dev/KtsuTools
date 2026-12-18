// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Commands;

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using ktsu.Semantics.Paths;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>
/// The directory every <c>dedup</c> verb works on. The verbs share one settings type so the
/// option is declared, and enforced as required, in one place.
/// </summary>
public class DedupSettings : CommandSettings
{
	[CommandOption("-p|--path <PATH>", isRequired: true)]
	[Description("Directory to scan for duplicates")]
	public required string Path { get; init; }

	/// <summary>
	/// Resolves <see cref="Path"/> and prints the verb's heading, or reports a path that is missing
	/// or names a file, in which case the verb should exit 1 rather than scan nothing.
	/// </summary>
	/// <param name="verb">The verb's name for the heading, such as <c>scan</c>.</param>
	/// <param name="directory">The resolved directory, when it exists.</param>
	/// <returns><see langword="true"/> when the directory exists.</returns>
	internal bool TryStart(string verb, [NotNullWhen(true)] out AbsoluteDirectoryPath? directory)
	{
		directory = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(System.IO.Path.GetFullPath(Path));
		if (!ExistingDirectory.ExistsOrReport(directory.ToString()))
		{
			directory = null;
			return false;
		}

		AnsiConsole.MarkupLine($"[bold]Dedup {verb.EscapeMarkup()}[/] - {directory.ToString().EscapeMarkup()}");
		return true;
	}
}
