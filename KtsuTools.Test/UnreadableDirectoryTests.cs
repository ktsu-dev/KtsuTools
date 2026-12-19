// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Collections.Generic;
using System.IO;
using KtsuTools.Packages;
using KtsuTools.Repo;
using KtsuTools.Sync;

/// <summary>
/// A directory the scan cannot read, such as a Docker volume owned by another user, must be stepped
/// over rather than lose every sibling the recursive scans would have found (#230).
/// </summary>
[TestClass]
public class UnreadableDirectoryTests
{
	private string root = string.Empty;

	[TestInitialize]
	public void CreateWorkspace()
	{
		root = Path.Combine(Path.GetTempPath(), $"ktsu_unreadable_{Guid.NewGuid():N}");
		Directory.CreateDirectory(Path.Combine(root, "RepoA"));
		Directory.CreateDirectory(Path.Combine(root, "RepoB", "src"));
		File.WriteAllText(Path.Combine(root, "RepoA", "RepoA.sln"), string.Empty);
		File.WriteAllText(Path.Combine(root, "RepoA", "RepoA.csproj"), "<Project />");
		File.WriteAllText(Path.Combine(root, "RepoA", "shared.txt"), "a");
		File.WriteAllText(Path.Combine(root, "RepoB", "RepoB.sln"), string.Empty);
		File.WriteAllText(Path.Combine(root, "RepoB", "src", "RepoB.csproj"), "<Project />");
		File.WriteAllText(Path.Combine(root, "RepoB", "shared.txt"), "b");

		string locked = Path.Combine(root, "RepoB", "docker", "pgdata");
		Directory.CreateDirectory(locked);
		File.WriteAllText(Path.Combine(locked, "hidden.csproj"), "<Project />");

		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The test locks a directory with Unix file modes.");
			return;
		}

		File.SetUnixFileMode(locked, UnixFileMode.None);

		if (CanList(locked))
		{
			Assert.Inconclusive("This process can read a mode-000 directory (it runs as root), so nothing is unreadable.");
		}
	}

	[TestCleanup]
	public void DeleteWorkspace()
	{
		string locked = Path.Combine(root, "RepoB", "docker", "pgdata");
		if (!OperatingSystem.IsWindows() && Directory.Exists(locked))
		{
			File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		if (Directory.Exists(root))
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void DiscoverSolutionFilesStillFindsSiblingSolutions()
	{
		List<string> solutions = RepoService.DiscoverSolutionFiles(root);

		CollectionAssert.AreEqual(
			new[] { Path.Combine(root, "RepoA", "RepoA.sln"), Path.Combine(root, "RepoB", "RepoB.sln") },
			solutions.ToArray());
	}

	[TestMethod]
	public void ProjectFilesFindStillFindsSiblingProjects()
	{
		List<string> projects = ProjectFiles.Find(root);

		CollectionAssert.AreEquivalent(
			new[] { Path.Combine(root, "RepoA", "RepoA.csproj"), Path.Combine(root, "RepoB", "src", "RepoB.csproj") },
			projects.ToArray());
	}

	[TestMethod]
	public void FindMatchingFilesStillFindsSiblingCandidates()
	{
		IReadOnlyList<string> matches = SyncService.FindMatchingFiles([root], ["shared.txt"], []);

		CollectionAssert.AreEquivalent(
			new[] { Path.Combine(root, "RepoA", "shared.txt"), Path.Combine(root, "RepoB", "shared.txt") },
			matches.ToArray());
	}

	private static bool CanList(string directory)
	{
		try
		{
			_ = Directory.GetFileSystemEntries(directory);
			return true;
		}
		catch (UnauthorizedAccessException)
		{
			return false;
		}
	}
}
