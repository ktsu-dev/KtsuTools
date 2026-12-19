// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Core.Services;

using System.IO;

/// <summary>
/// The options for a recursive file scan of a workspace.
/// </summary>
/// <remarks>
/// <see cref="SearchOption.AllDirectories"/> throws as soon as it meets a directory it cannot read,
/// such as a Docker volume owned by another user, which loses every result the scan would have found.
/// These options match what <see cref="SearchOption.AllDirectories"/> matches, but step over the
/// unreadable directory instead.
/// </remarks>
public static class RecursiveScan
{
	/// <summary>
	/// Fresh options that recurse into every subdirectory, skip the ones that cannot be read, and
	/// otherwise match the files <see cref="SearchOption.AllDirectories"/> would.
	/// </summary>
	public static EnumerationOptions Options => new()
	{
		RecurseSubdirectories = true,
		IgnoreInaccessible = true,
		AttributesToSkip = 0,
		MatchType = MatchType.Win32,
	};
}
