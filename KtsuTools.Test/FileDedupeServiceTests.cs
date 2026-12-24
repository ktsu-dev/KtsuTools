// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.IO;
using System.Linq;
using ktsu.Semantics.Paths;
using KtsuTools.FileDedupe;

[TestClass]
public class FileDedupeServiceTests
{
	[TestMethod]
	public async Task PlanAsyncMissingDirectoryReturnsEmptyPlan()
	{
		FileDedupeService service = new();
		string missing = Path.Combine(Path.GetTempPath(), $"ktsu_dedup_missing_{Guid.NewGuid():N}");
		AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(missing);
		DedupePlan plan = await service.PlanAsync(path).ConfigureAwait(false);
		Assert.AreEqual(0, plan.Groups.Count);
		Assert.AreEqual(0, plan.Removals.Count);
	}

	[TestMethod]
	public async Task PlanAsyncGroupsByContentAndPicksShortestFilenameAsKeeper()
	{
		string root = Path.Combine(Path.GetTempPath(), $"ktsu_dedup_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			string shortName = Path.Combine(root, "a.txt");
			string mediumName = Path.Combine(root, "aaa.txt");
			string longName = Path.Combine(root, "aaaaa.txt");
			string unique = Path.Combine(root, "b.txt");

			await File.WriteAllTextAsync(shortName, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(mediumName, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(longName, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(unique, "different").ConfigureAwait(false);

			FileDedupeService service = new();
			AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root);
			DedupePlan plan = await service.PlanAsync(path).ConfigureAwait(false);

			Assert.AreEqual(1, plan.Groups.Count, "Only the three duplicates form a group; the unique file is excluded.");
			DuplicateGroup group = plan.Groups[0];
			Assert.AreEqual(3, group.Files.Count);
			Assert.AreEqual(shortName, plan.Keepers.Single(), "Keeper is the shortest filename.");
			CollectionAssert.AreEquivalent(new[] { mediumName, longName }, plan.Removals.ToArray());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task PlanAsyncReadsNoFileWhoseLengthNoOtherFileShares()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_sizes_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			for (int i = 1; i <= 20; i++)
			{
				await File.WriteAllTextAsync(Path.Join(root, $"f{i}.bin"), new string('x', i)).ConfigureAwait(false);
			}

			FileDedupeService service = new();
			DedupePlan plan = await service.PlanAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false);

			Assert.AreEqual(20, plan.FilesScanned);
			Assert.AreEqual(0, plan.FilesHashed, "Files of different lengths cannot be duplicates, so none needs hashing.");
			Assert.AreEqual(0, plan.Groups.Count);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task PlanAsyncHashesOnlyTheFilesThatShareALength()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_samesize_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			await File.WriteAllTextAsync(Path.Join(root, "a.txt"), "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Join(root, "b.txt"), "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Join(root, "c.txt"), "diff").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Join(root, "d.txt"), "longer content").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Join(root, "empty.txt"), string.Empty).ConfigureAwait(false);

			FileDedupeService service = new();
			DedupePlan plan = await service.PlanAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false);

			Assert.AreEqual(5, plan.FilesScanned);
			Assert.AreEqual(3, plan.FilesHashed, "Only the three 4-byte files share a length; the longer and the empty file are never read.");
			Assert.AreEqual(1, plan.Groups.Count);
			Assert.AreEqual(4, plan.Groups[0].FileSize);
			CollectionAssert.AreEquivalent(new[] { Path.Join(root, "a.txt"), Path.Join(root, "b.txt") }, plan.Groups[0].Files.ToArray());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void TryGetLengthReportsAFileThatVanishedSinceTheScanAsUnreadable()
	{
		string missing = Path.Join(Path.GetTempPath(), $"ktsu_dedup_gone_{Guid.NewGuid():N}.bin");

		Assert.AreEqual(-1, FileDedupeService.TryGetLength(missing), "A file deleted mid-scan is left out rather than failing the scan.");
	}

	[TestMethod]
	public void SummarizeCountsTheFilesThePlansScanFound()
	{
		DedupePlan plan = new([], [], []) { FilesScanned = 7 };

		Assert.AreEqual(7, new FileDedupeService().Summarize(plan).FilesScanned);
	}

	[TestMethod]
	public async Task PlanAsyncIgnoresSingletonGroups()
	{
		string root = Path.Combine(Path.GetTempPath(), $"ktsu_dedup_solo_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			await File.WriteAllTextAsync(Path.Combine(root, "x.txt"), "x").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Combine(root, "y.txt"), "y").ConfigureAwait(false);

			FileDedupeService service = new();
			AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root);
			DedupePlan plan = await service.PlanAsync(path).ConfigureAwait(false);

			Assert.AreEqual(0, plan.Groups.Count);
			Assert.AreEqual(0, plan.WastedBytes);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task DeleteRedundantRemovesAllButTheKeeper()
	{
		string root = Path.Combine(Path.GetTempPath(), $"ktsu_dedup_del_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			string keeper = Path.Combine(root, "a.txt");
			string dup1 = Path.Combine(root, "aaa.txt");
			string dup2 = Path.Combine(root, "aaaaa.txt");
			await File.WriteAllTextAsync(keeper, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(dup1, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(dup2, "same").ConfigureAwait(false);

			FileDedupeService service = new();
			AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root);
			DedupePlan plan = await service.PlanAsync(path).ConfigureAwait(false);

			DedupeDeletion result = service.DeleteRedundant(plan);

			Assert.AreEqual(2, result.Deleted);
			Assert.AreEqual(2, result.Planned);
			Assert.AreEqual(0, result.Failed.Count);
			Assert.IsTrue(File.Exists(keeper));
			Assert.IsFalse(File.Exists(dup1));
			Assert.IsFalse(File.Exists(dup2));
		}
		finally
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}

	[TestMethod]
	public async Task DedupeLeavesEmptyFilesAlone()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_empty_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			string[] empties =
			[
				Path.Join(root, "pkg", "__init__.py"),
				Path.Join(root, "pkg", "a", "__init__.py"),
				Path.Join(root, "pkg", "b", "__init__.py"),
				Path.Join(root, "logs", ".gitkeep"),
			];
			foreach (string empty in empties)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(empty)!);
				await File.WriteAllBytesAsync(empty, []).ConfigureAwait(false);
			}

			string keeper = Path.Join(root, "a.txt");
			string duplicate = Path.Join(root, "aaa.txt");
			await File.WriteAllTextAsync(keeper, "same").ConfigureAwait(false);
			await File.WriteAllTextAsync(duplicate, "same").ConfigureAwait(false);

			FileDedupeService service = new();
			AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root);
			DedupePlan plan = await service.PlanAsync(path).ConfigureAwait(false);

			Assert.AreEqual(1, plan.Groups.Count, "Only the real duplicate pair forms a group; empty files share no content.");
			Assert.AreEqual(duplicate, plan.Removals.Single());

			Assert.AreEqual(1, service.DeleteRedundant(plan).Deleted);
			Assert.IsTrue(File.Exists(keeper));
			Assert.IsFalse(File.Exists(duplicate));
			foreach (string empty in empties)
			{
				Assert.IsTrue(File.Exists(empty), $"{empty} must survive dedupe.");
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task DedupeKeepsAFileThatASymlinkPointsAt()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_filelink_{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			string photo = Path.Join(root, "photo.jpg");
			string link = Path.Join(root, "p");
			await File.WriteAllTextAsync(photo, "pixels").ConfigureAwait(false);
			File.CreateSymbolicLink(link, "photo.jpg");

			FileDedupeService service = new();
			DedupePlan plan = await service.PlanAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false);
			service.DeleteRedundant(plan);

			Assert.AreEqual(0, plan.Removals.Count, "A link and the file it points at are one file, not two copies.");
			Assert.IsTrue(File.Exists(photo), "The only real copy must survive.");
			Assert.AreEqual("pixels", await File.ReadAllTextAsync(link).ConfigureAwait(false), "The link must still resolve.");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task DedupeDoesNotReachAFileTwiceThroughADirectorySymlink()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_dirlink_{Guid.NewGuid():N}");
		string sub = Path.Join(root, "sub");
		string other = Path.Join(root, "other");
		Directory.CreateDirectory(sub);
		Directory.CreateDirectory(other);
		try
		{
			string report = Path.Join(sub, "report.pdf");
			await File.WriteAllTextAsync(report, "pages").ConfigureAwait(false);
			Directory.CreateSymbolicLink(Path.Join(other, "s"), Path.Join("..", "sub"));

			FileDedupeService service = new();
			DedupePlan plan = await service.PlanAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false);
			service.DeleteRedundant(plan);

			Assert.AreEqual(0, plan.Removals.Count, "The same file seen through a directory link is not a duplicate.");
			Assert.IsTrue(File.Exists(report), "The only real copy must survive.");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(".git")]
	[DataRow(".svn")]
	[DataRow(".hg")]
	[DataRow(".bzr")]
	public async Task DedupeLeavesVersionControlMetadataAlone(string metadata)
	{
		// Every branch ref pointing at the same commit has the same content, so walking into .git
		// deleted branches and reflogs (#222).
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_vcs_{Guid.NewGuid():N}");
		string heads = Path.Join(root, metadata, "refs", "heads");
		Directory.CreateDirectory(heads);
		try
		{
			string[] refs = [Path.Join(heads, "main"), Path.Join(heads, "feature"), Path.Join(heads, "release")];
			foreach (string branch in refs)
			{
				await File.WriteAllTextAsync(branch, "0123456789abcdef0123456789abcdef01234567\n").ConfigureAwait(false);
			}

			string keeper = Path.Join(root, "a.txt");
			string copy = Path.Join(root, "copy-of-a.txt");
			await File.WriteAllTextAsync(keeper, "a real duplicate").ConfigureAwait(false);
			await File.WriteAllTextAsync(copy, "a real duplicate").ConfigureAwait(false);

			FileDedupeService service = new();
			DedupePlan plan = await service.PlanAsync(AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root)).ConfigureAwait(false);
			service.DeleteRedundant(plan);

			CollectionAssert.AreEqual(new[] { copy }, plan.Removals.ToArray(), "Only the duplicate outside the metadata is removed.");
			Assert.IsTrue(File.Exists(keeper));
			Assert.IsFalse(File.Exists(copy));
			foreach (string branch in refs)
			{
				Assert.IsTrue(File.Exists(branch), $"{branch} was deleted.");
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void EnumerateRegularFilesSkipsAGitPointerFileButNotLookAlikes()
	{
		string root = Path.Join(Path.GetTempPath(), $"ktsu_dedup_vcs_names_{Guid.NewGuid():N}");
		Directory.CreateDirectory(Path.Join(root, "worktree"));
		Directory.CreateDirectory(Path.Join(root, ".github"));
		Directory.CreateDirectory(Path.Join(root, "mirror.git"));
		try
		{
			// A worktree's or submodule's .git is a file naming its real git directory; deleting it
			// detaches the checkout, so it is never a candidate.
			File.WriteAllText(Path.Join(root, "worktree", ".git"), "gitdir: /elsewhere/.git/worktrees/w\n");
			string[] expected =
			[
				Path.Join(root, ".github", "ci.yml"),
				Path.Join(root, "mirror.git", "HEAD"),
				Path.Join(root, ".gitignore"),
			];
			foreach (string file in expected)
			{
				File.WriteAllText(file, "content\n");
			}

			CollectionAssert.AreEquivalent(expected, FileDedupeService.EnumerateRegularFiles(root).ToArray());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}
}
