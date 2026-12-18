// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Commands;

using System.IO;
using KtsuTools.Core.UI;

/// <summary>
/// The check the <c>dedup</c> and <c>markdown</c> verbs make on <c>--path</c> before they scan it.
/// A path that is missing, or names a file, is a caller error, so the verb reports it and exits 1
/// rather than scanning nothing and reporting success.
/// </summary>
internal static class ExistingDirectory
{
	/// <summary>
	/// Reports <paramref name="fullPath"/> when it is not an existing directory.
	/// </summary>
	/// <param name="fullPath">The absolute path given as <c>--path</c>.</param>
	/// <returns><see langword="true"/> when the directory exists.</returns>
	public static bool ExistsOrReport(string fullPath)
	{
		if (Directory.Exists(fullPath))
		{
			return true;
		}

		ErrorDisplay.ShowError(File.Exists(fullPath)
			? $"'{fullPath}' is a file. --path takes a directory."
			: $"Directory '{fullPath}' does not exist.");
		return false;
	}
}
