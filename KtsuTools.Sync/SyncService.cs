// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Sync;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Extensions;
using ktsu.GitIntegration;
using ktsu.Semantics.Paths;

using KtsuTools.Core.Services;
using KtsuTools.Core.Services.GitHub;
using KtsuTools.Core.Services.Process;

using Spectre.Console;

/// <summary>
/// Service that synchronizes file contents across multiple repositories.
/// </summary>
/// <param name="processService">Runs git and gh.</param>
/// <param name="gitHubService">The GitHub API, used to open pull requests when the gh CLI is absent. Optional, because a sync that does not ask for pull requests never reaches it.</param>
public class SyncService(IProcessService processService, IGitHubService? gitHubService = null)
{
	private readonly IProcessService processService = processService;
	private readonly IGitHubService? gitHubService = gitHubService;

	// Windows paths differ only in case, so two spellings of one directory are the same root there
	// and two different roots everywhere else.
	private static readonly StringComparer PathComparer =
		OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	private static readonly StringComparison PathComparison =
		OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	/// <summary>
	/// Records where a repository was before sync moved it onto the sync branch, so the original
	/// checkout can be restored and the sync's own commits can be told apart from what was there.
	/// </summary>
	/// <param name="RepoRoot">Working directory of the repository that was switched.</param>
	/// <param name="OriginalBranch">The branch to return to, or a commit sha when HEAD was detached.</param>
	/// <param name="OriginalTipSha">The tip the sync branch was based on.</param>
	internal sealed record BranchSwitch(string RepoRoot, string OriginalBranch, string OriginalTipSha);

	/// <summary>
	/// Runs the sync operation for the specified path and filename.
	/// </summary>
	/// <param name="path">The root path to scan recursively.</param>
	/// <param name="filename">The filename pattern to scan for.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public Task<int> RunAsync(AbsoluteDirectoryPath path, string filename, CancellationToken ct = default) =>
		RunAsync(path, [filename], autoPush: false, ct);

	/// <summary>
	/// Runs the sync operation for the specified path and one or more filename patterns.
	/// </summary>
	/// <param name="path">The root path to scan recursively.</param>
	/// <param name="filenames">One or more filename patterns to scan for.</param>
	/// <param name="autoPush">When true, repos whose unpushed commits are all authored by KtsuTools are pushed without prompting.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public Task<int> RunAsync(AbsoluteDirectoryPath path, IReadOnlyList<string> filenames, bool autoPush, CancellationToken ct = default) =>
		RunAsync(path, filenames, autoPush, branch: string.Empty, ct);

	/// <summary>
	/// Runs the sync operation for the specified path and one or more filename patterns.
	/// </summary>
	/// <param name="path">The root path to scan recursively.</param>
	/// <param name="filenames">One or more filename patterns to scan for.</param>
	/// <param name="autoPush">When true, repos whose unpushed commits are all authored by KtsuTools are pushed without prompting.</param>
	/// <param name="branch">When non-empty, commits land on a branch of this name in each repo, created if missing and reused if it already exists, and the original checkout is restored afterwards.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public Task<int> RunAsync(AbsoluteDirectoryPath path, IReadOnlyList<string> filenames, bool autoPush, string branch, CancellationToken ct = default) =>
		RunAsync(path, filenames, autoPush, branch, openPullRequest: false, ct);

	/// <summary>
	/// Runs the sync operation for the specified path and one or more filename patterns.
	/// </summary>
	/// <param name="path">The root path to scan recursively.</param>
	/// <param name="filenames">One or more filename patterns to scan for.</param>
	/// <param name="autoPush">When true, repos whose unpushed commits are all authored by KtsuTools are pushed without prompting.</param>
	/// <param name="branch">When non-empty, commits land on a branch of this name in each repo, created if missing and reused if it already exists, and the original checkout is restored afterwards.</param>
	/// <param name="openPullRequest">When true, a pull request is opened in each repo whose sync branch was pushed. Requires <paramref name="branch"/>, since there is nothing to open a pull request from otherwise.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public Task<int> RunAsync(AbsoluteDirectoryPath path, IReadOnlyList<string> filenames, bool autoPush, string branch, bool openPullRequest, CancellationToken ct = default)
	{
		Ensure.NotNull(path);
		return RunAsync([path.ToString()], filenames, autoPush, branch, exclusions: [], openPullRequest, ct);
	}

	/// <summary>
	/// Runs the sync operation over one or more roots, each either a workspace to walk or a single
	/// repository, skipping anything under an excluded directory.
	/// </summary>
	/// <param name="roots">The directories to scan recursively. Overlapping roots are scanned once.</param>
	/// <param name="filenames">One or more filename patterns to scan for.</param>
	/// <param name="autoPush">When true, repos whose unpushed commits are all authored by KtsuTools are pushed without prompting.</param>
	/// <param name="branch">When non-empty, commits land on a branch of this name in each repo, created if missing and reused if it already exists, and the original checkout is restored afterwards.</param>
	/// <param name="exclusions">Directory names, or paths, whose contents are left out of the scan.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public Task<int> RunAsync(
		IReadOnlyList<string> roots,
		IReadOnlyList<string> filenames,
		bool autoPush,
		string branch,
		IReadOnlyList<string> exclusions,
		CancellationToken ct = default) =>
		RunAsync(roots, filenames, autoPush, branch, exclusions, openPullRequest: false, ct);

	/// <summary>
	/// Runs the sync operation over one or more roots, each either a workspace to walk or a single
	/// repository, skipping anything under an excluded directory.
	/// </summary>
	/// <param name="roots">The directories to scan recursively. Overlapping roots are scanned once.</param>
	/// <param name="filenames">One or more filename patterns to scan for.</param>
	/// <param name="autoPush">When true, repos whose unpushed commits are all authored by KtsuTools are pushed without prompting.</param>
	/// <param name="branch">When non-empty, commits land on a branch of this name in each repo, created if missing and reused if it already exists, and the original checkout is restored afterwards.</param>
	/// <param name="exclusions">Directory names, or paths, whose contents are left out of the scan.</param>
	/// <param name="openPullRequest">When true, a pull request is opened in each repo whose sync branch was pushed. Requires <paramref name="branch"/>, since there is nothing to open a pull request from otherwise.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	public async Task<int> RunAsync(
		IReadOnlyList<string> roots,
		IReadOnlyList<string> filenames,
		bool autoPush,
		string branch,
		IReadOnlyList<string> exclusions,
		bool openPullRequest,
		CancellationToken ct = default)
	{
		Ensure.NotNull(roots);
		ct.ThrowIfCancellationRequested();

		string branchName = branch?.Trim() ?? string.Empty;

		// Checked before the scan rather than after it, so an unusable flag combination is reported
		// without first walking the workspace and prompting through every difference.
		if (openPullRequest && string.IsNullOrEmpty(branchName))
		{
			AnsiConsole.MarkupLine("[red]--pr requires --branch: there is nothing to open a pull request from when sync commits onto the checked-out branch.[/]");
			return 1;
		}

		List<string> scanRoots = [.. roots
			.Where(r => !string.IsNullOrWhiteSpace(r))
			.Select(NormalizeRoot)
			.Distinct(PathComparer)];

		if (scanRoots.Count == 0)
		{
			AnsiConsole.MarkupLine("[red]No paths to scan.[/]");
			return 1;
		}

		if (scanRoots.Find(r => !Directory.Exists(r)) is string missing)
		{
			AnsiConsole.MarkupLine($"[red]Path does not exist: {missing.EscapeMarkup()}[/]");
			return 1;
		}

		List<string> patterns = [.. filenames
			.Select(f => f?.Trim() ?? string.Empty)
			.Where(f => !string.IsNullOrEmpty(f))
			.Distinct(StringComparer.Ordinal)];

		if (patterns.Count == 0)
		{
			AnsiConsole.MarkupLine("[red]No filename patterns provided.[/]");
			return 1;
		}

		IReadOnlyList<string> exclusionList = NormalizeExclusions(exclusions);

		AnsiConsole.MarkupLine($"[bold]Scanning for:[/] {string.Join(", ", patterns).EscapeMarkup()}");
		AnsiConsole.MarkupLine($"[bold]In:[/] {string.Join(", ", scanRoots).EscapeMarkup()}");
		if (exclusionList.Count > 0)
		{
			AnsiConsole.MarkupLine($"[bold]Excluding:[/] {string.Join(", ", exclusionList).EscapeMarkup()}");
		}

		AnsiConsole.WriteLine();

		Collection<string> fileEnumeration = [.. FindMatchingFiles(scanRoots, patterns, exclusionList)];

		IEnumerable<string> uniqueFilenames = fileEnumeration.Select(Path.GetFileName).Distinct()!;
		AnsiConsole.MarkupLine($"[bold]Found matches:[/] {string.Join(", ", uniqueFilenames).EscapeMarkup()}");

		HashSet<string> commitDirectories = [];
		List<string> writtenFiles = [];
		List<SyncedFile> syncedFiles = [];

		foreach (string uniqueFilename in uniqueFilenames)
		{
			ct.ThrowIfCancellationRequested();
			SyncedFile? synced = await ProcessUniqueFilenameAsync(uniqueFilename, fileEnumeration, scanRoots, commitDirectories, writtenFiles, ct).ConfigureAwait(false);
			if (synced is not null)
			{
				syncedFiles.Add(synced);
			}
		}

		IReadOnlyList<BranchSwitch> branchSwitches =
			await CommitChangedFilesAsync(writtenFiles, branchName).ConfigureAwait(false);

		PushResult push = PushResult.None;
		try
		{
			push = await PushToRemoteAsync(commitDirectories, autoPush, branchName, branchSwitches, ct).ConfigureAwait(false);
		}
		finally
		{
			await RestoreBranchesAsync(branchSwitches).ConfigureAwait(false);
		}

		// Opened after the branches are restored, since it only reads the remote and the working
		// tree should be back where the user left it regardless of how the pull requests go.
		int failedPullRequests = 0;
		if (openPullRequest)
		{
			failedPullRequests = await OpenPullRequestsAsync(push.Pushed, branchName, branchSwitches, syncedFiles, ct).ConfigureAwait(false);
		}

		// A repository whose sync commit sits beside someone else's unpushed commit is never offered
		// for pushing, by design. Saying nothing about it left the commit stranded, possibly on a
		// branch the user has just been switched off, while the run reported success.
		ReportHeldBack(push.HeldBack);

		// Unattended runs (--auto-push, saved configs) rely on the exit code, so a push or pull
		// request that failed, or a commit --auto-push left local, must not be reported as success
		// after the commits were made.
		if (autoPush && push.HeldBack.Count > 0)
		{
			return 1;
		}

		if (push.Failed.Count > 0 || failedPullRequests > 0)
		{
			AnsiConsole.WriteLine();
			if (push.Failed.Count > 0)
			{
				AnsiConsole.MarkupLine($"[red]Failed to push {push.Failed.Count} repo(s); their commits are still local:[/]");
				foreach (string failed in push.Failed)
				{
					AnsiConsole.MarkupLine($"  [red]{failed.EscapeMarkup()}[/]");
				}
			}

			if (failedPullRequests > 0)
			{
				AnsiConsole.MarkupLine($"[red]Failed to open {failedPullRequests} pull request(s).[/]");
			}

			return 1;
		}

		return 0;
	}

	/// <summary>
	/// A repository holding a commit the sync made that it did not push, because commits by other
	/// authors are unpushed beside it.
	/// </summary>
	/// <param name="RepoRoot">The repository's working directory.</param>
	/// <param name="OtherAuthors">The other authors of its unpushed commits, without duplicates.</param>
	internal sealed record HeldBackRepo(string RepoRoot, IReadOnlyList<string> OtherAuthors);

	/// <summary>
	/// Decides whether a repository's unpushed commits may be pushed without asking, which is when
	/// the sync wrote every one of them, and records it in <paramref name="heldBack"/> when the sync
	/// wrote some of them but not all.
	/// </summary>
	/// <param name="repoRoot">The repository's working directory.</param>
	/// <param name="authors">The author of each unpushed commit.</param>
	/// <param name="heldBack">Receives the repository when it holds a sync commit it cannot push, if given.</param>
	/// <returns>Whether the repository can be pushed.</returns>
	internal static bool ClassifyUnpushedAuthors(string repoRoot, IReadOnlyList<string> authors, ICollection<HeldBackRepo>? heldBack)
	{
		Ensure.NotNull(authors);

		if (authors.Count == 0 || !authors.Contains(SyncGit.CommitAuthorName, StringComparer.Ordinal))
		{
			// The sync made no commit here, so there is nothing of its own to push or to report.
			return false;
		}

		List<string> others = [.. authors.Where(author => author != SyncGit.CommitAuthorName).Distinct(StringComparer.Ordinal)];
		if (others.Count == 0)
		{
			return true;
		}

		heldBack?.Add(new HeldBackRepo(repoRoot, others));
		return false;
	}

	/// <summary>
	/// Lists the repositories whose sync commits were left unpushed, and why.
	/// </summary>
	/// <param name="heldBack">The repositories held back.</param>
	internal static void ReportHeldBack(IReadOnlyCollection<HeldBackRepo> heldBack)
	{
		Ensure.NotNull(heldBack);

		if (heldBack.Count == 0)
		{
			return;
		}

		AnsiConsole.WriteLine();
		AnsiConsole.MarkupLine($"[yellow]Did not push {heldBack.Count} repo(s) holding a KtsuTools commit; it is still local:[/]");
		foreach (HeldBackRepo repo in heldBack)
		{
			string authors = string.Join(", ", repo.OtherAuthors);
			AnsiConsole.MarkupLine($"  [yellow]{repo.RepoRoot.EscapeMarkup()}[/] has unpushed commits not authored by {SyncGit.CommitAuthorName} ({authors.EscapeMarkup()})");
		}
	}

	/// <summary>
	/// The repositories a push phase pushed, and those it tried to push and could not.
	/// </summary>
	/// <param name="Pushed">Working directories of the repositories that were pushed.</param>
	/// <param name="Failed">Working directories of the repositories whose pull or push failed.</param>
	/// <param name="HeldBack">The repositories holding a sync commit that were not offered for pushing, because other authors' commits are unpushed beside it.</param>
	internal sealed record PushResult(IReadOnlyList<string> Pushed, IReadOnlyList<string> Failed, IReadOnlyList<HeldBackRepo> HeldBack)
	{
		/// <summary>Gets the result of a push phase that pushed nothing.</summary>
		public static PushResult None { get; } = new([], [], []);
	}

	/// <summary>
	/// Opens a pull request for each repository whose sync branch was pushed.
	/// </summary>
	/// <param name="pushedRepoRoots">Working directories of the repositories that were pushed.</param>
	/// <param name="branchName">The sync branch.</param>
	/// <param name="branchSwitches">The recorded switches, which carry the branch each repo was on before the sync.</param>
	/// <param name="syncedFiles">The files the sync copied.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The number of repositories in which a pull request could not be opened.</returns>
	internal async Task<int> OpenPullRequestsAsync(
		IReadOnlyList<string> pushedRepoRoots,
		string branchName,
		IReadOnlyList<BranchSwitch> branchSwitches,
		IReadOnlyList<SyncedFile> syncedFiles,
		CancellationToken ct)
	{
		if (pushedRepoRoots.Count == 0)
		{
			return 0;
		}

		if (gitHubService is null)
		{
			AnsiConsole.MarkupLine("[yellow]Skipping pull requests: no GitHub service is available.[/]");
			return 0;
		}

		foreach (BranchSwitch branchSwitch in branchSwitches.Where(s => IsSyncBranch(s, branchName)))
		{
			AnsiConsole.MarkupLine($"[yellow]Already on {branchName.EscapeMarkup()} before the sync, so there is no base branch to open a pull request against:[/] {branchSwitch.RepoRoot.EscapeMarkup()}");
		}

		Dictionary<string, string> baseBranchByRepoRoot = BaseBranchesFor(branchSwitches, branchName);

		SyncPullRequestOpener opener = new(processService, gitHubService);
		return await opener.OpenAsync(pushedRepoRoots, branchName, baseBranchByRepoRoot, syncedFiles, ct).ConfigureAwait(false);
	}

	/// <summary>
	/// Maps each repository to the branch it was on before the sync, which is what a pull request
	/// from the sync branch targets. A detached HEAD is recorded as a sha rather than a branch and
	/// is left out, since a pull request cannot target a commit. So is a repository that was already
	/// on the sync branch, since a pull request from a branch into itself is rejected.
	/// </summary>
	/// <param name="branchSwitches">The switches recorded when the sync branch was checked out.</param>
	/// <param name="branchName">The sync branch the pull requests are opened from.</param>
	/// <returns>The base branch for each repository root.</returns>
	internal static Dictionary<string, string> BaseBranchesFor(IReadOnlyList<BranchSwitch> branchSwitches, string branchName)
	{
		Dictionary<string, string> baseBranches = new(StringComparer.Ordinal);

		foreach (BranchSwitch branchSwitch in branchSwitches
			.Where(s => !string.Equals(s.OriginalBranch, s.OriginalTipSha, StringComparison.Ordinal))
			.Where(s => !IsSyncBranch(s, branchName)))
		{
			baseBranches[branchSwitch.RepoRoot] = branchSwitch.OriginalBranch;
		}

		return baseBranches;
	}

	private static bool IsSyncBranch(BranchSwitch branchSwitch, string branchName) =>
		string.Equals(branchSwitch.OriginalBranch, branchName, StringComparison.Ordinal);

	/// <summary>
	/// Resolves the directories to scan from a workspace path, explicit repository paths, and a file
	/// listing repository paths, in that order and without duplicates.
	/// </summary>
	/// <param name="path">The workspace to walk, or empty when only explicit repositories are given.</param>
	/// <param name="repos">Explicit repository paths, each of which may also be a comma-separated list.</param>
	/// <param name="repoListFile">A file listing repository paths, or empty when there is none.</param>
	/// <returns>The absolute roots to scan, in the order they were supplied.</returns>
	public static IReadOnlyList<string> ResolveRoots(string? path, IEnumerable<string>? repos, string? repoListFile) =>
		ResolveRoots(path, repos, string.IsNullOrWhiteSpace(repoListFile) ? [] : ReadRepoList(repoListFile));

	/// <summary>
	/// Resolves the directories to scan from a workspace path, explicit repository paths, and the
	/// repositories a list file has already been read into, in that order and without duplicates.
	/// </summary>
	/// <param name="path">The workspace to walk, or empty when only explicit repositories are given.</param>
	/// <param name="repos">Explicit repository paths, each of which may also be a comma-separated list.</param>
	/// <param name="listedRepos">The repository paths read from a list file, as <see cref="TryReadRepoList"/> returns them.</param>
	/// <returns>The absolute roots to scan, in the order they were supplied.</returns>
	public static IReadOnlyList<string> ResolveRoots(string? path, IEnumerable<string>? repos, IReadOnlyList<string> listedRepos)
	{
		Ensure.NotNull(listedRepos);
		List<string> roots = [];

		if (!string.IsNullOrWhiteSpace(path))
		{
			roots.Add(path);
		}

		if (repos is not null)
		{
			roots.AddRange(repos
				.Where(r => r is not null)
				.SelectMany(r => r.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
		}

		roots.AddRange(listedRepos);

		return [.. roots
			.Where(r => !string.IsNullOrWhiteSpace(r))
			.Select(NormalizeRoot)
			.Distinct(PathComparer)];
	}

	/// <summary>
	/// Reads repository paths from a list file, one per line, ignoring blank lines and # comments.
	/// A relative entry resolves against the list file's own directory, so a list can travel with the
	/// checkout it describes rather than depending on where the tool was run from.
	/// </summary>
	/// <param name="repoListFile">Path of the file to read.</param>
	/// <returns>The absolute repository paths the file names.</returns>
	public static IReadOnlyList<string> ReadRepoList(string repoListFile)
	{
		string fullPath = Path.GetFullPath(repoListFile);
		string baseDirectory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();

		return [.. File.ReadLines(fullPath)
			.Select(line => line.Trim())
			.Where(line => line.Length > 0 && !line.StartsWith('#'))
			.Select(line => Path.GetFullPath(line, baseDirectory))];
	}

	/// <summary>
	/// Reads a <c>--repo-list</c> file, turning the ways it can fail to name anything into a message
	/// rather than an exception: a file that is missing, one that cannot be read, and one that holds
	/// only blank lines and comments.
	/// </summary>
	/// <param name="repoListFile">Path of the file to read.</param>
	/// <param name="repos">The absolute repository paths the file names, or empty when it names none.</param>
	/// <param name="error">Why the file names no repositories, or <see langword="null"/> when it names some.</param>
	/// <returns><see langword="true"/> when the file was read and names at least one repository.</returns>
	public static bool TryReadRepoList(string repoListFile, out IReadOnlyList<string> repos, [NotNullWhen(false)] out string? error)
	{
		Ensure.NotNull(repoListFile);
		string fullPath = Path.GetFullPath(repoListFile);
		repos = [];

		if (!File.Exists(fullPath))
		{
			error = Directory.Exists(fullPath)
				? $"Repo list is a directory, not a file: {fullPath}"
				: $"Repo list not found: {fullPath}";
			return false;
		}

		try
		{
			repos = ReadRepoList(fullPath);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			error = $"Repo list unreadable: {fullPath} ({exception.Message})";
			return false;
		}

		if (repos.Count == 0)
		{
			error = $"Repo list names no repositories: {fullPath}";
			return false;
		}

		error = null;
		return true;
	}

	/// <summary>
	/// Splits comma-separated exclusions apart and drops the blanks and duplicates.
	/// </summary>
	/// <param name="exclusions">The exclusions as supplied on the command line.</param>
	/// <returns>The distinct exclusion entries.</returns>
	internal static IReadOnlyList<string> NormalizeExclusions(IEnumerable<string>? exclusions) =>
		exclusions is null
			? []
			: [.. exclusions
				.Where(e => e is not null)
				.SelectMany(e => e.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				.Where(e => !string.IsNullOrWhiteSpace(e))
				.Distinct(PathComparer)];

	/// <summary>
	/// Whether a matched file sits under an excluded directory. An exclusion naming a path excludes
	/// that directory alone; one naming a bare directory excludes every directory of that name.
	/// </summary>
	/// <remarks>
	/// A bare name is matched only against the directories between the scan root and the file, so a
	/// folder of that name above the workspace (<c>/x/build/workspace</c> with <c>--exclude build</c>)
	/// doesn't exclude everything in it.
	/// </remarks>
	/// <param name="filePath">Absolute path of the matched file.</param>
	/// <param name="root">The scan root the file was found under.</param>
	/// <param name="exclusions">The normalized exclusion entries.</param>
	/// <returns>True when the file is excluded.</returns>
	internal static bool IsExcluded(string filePath, string root, IReadOnlyList<string> exclusions)
	{
		Ensure.NotNull(root);
		Ensure.NotNull(exclusions);

		if (exclusions.Count == 0)
		{
			return false;
		}

		string fullPath = Path.GetFullPath(filePath);
		string[] directorySegments = DirectorySegmentsBelow(NormalizeRoot(root), fullPath);

		foreach (string trimmed in exclusions.Select(Path.TrimEndingDirectorySeparator))
		{
			bool excluded = HasDirectorySeparator(trimmed)
				? fullPath.StartsWith(NormalizeRoot(trimmed) + Path.DirectorySeparatorChar, PathComparison)
				: Array.Exists(directorySegments, segment => string.Equals(segment, trimmed, PathComparison));

			if (excluded)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Every file matching any pattern under any root, skipping exclusions and nested repositories,
	/// with each file reported once however many roots reach it.
	/// </summary>
	/// <param name="roots">The absolute directories to scan recursively.</param>
	/// <param name="patterns">The filename patterns to match.</param>
	/// <param name="exclusions">The normalized exclusion entries.</param>
	/// <returns>Absolute paths of the matched files, in scan order.</returns>
	internal static IReadOnlyList<string> FindMatchingFiles(
		IReadOnlyList<string> roots,
		IReadOnlyList<string> patterns,
		IReadOnlyList<string> exclusions)
	{
		Ensure.NotNull(roots);
		Ensure.NotNull(patterns);

		// Distinct keeps the first occurrence of a file two roots both reach, which is what the
		// scan order means, and does the deduplication without a running set to mutate.
		return
		[
			.. EnumerateCandidates(roots, patterns)
				.Where(candidate => IsScannable(candidate.File, candidate.Root, exclusions))
				.Select(candidate => candidate.File)
				.Distinct(PathComparer)
		];
	}

	/// <summary>
	/// Every file under any root matching any pattern, in scan order, including the duplicates that
	/// overlapping roots and overlapping patterns produce.
	/// </summary>
	/// <param name="roots">The absolute directories to scan recursively.</param>
	/// <param name="patterns">The filename patterns to match.</param>
	/// <returns>Absolute paths of the matched files, each with the root it was found under.</returns>
	private static IEnumerable<(string File, string Root)> EnumerateCandidates(IReadOnlyList<string> roots, IReadOnlyList<string> patterns)
	{
		foreach (string root in roots)
		{
			foreach (string pattern in patterns)
			{
				foreach (string file in Directory.EnumerateFiles(root, pattern, RecursiveScan.Options))
				{
					yield return (file, root);
				}
			}
		}
	}

	/// <summary>
	/// Whether a matched file is one the sync should take, which excludes anything under an excluded
	/// directory and anything inside a repository nested in another repository.
	/// </summary>
	/// <param name="file">Absolute path of the matched file.</param>
	/// <param name="root">The scan root the file was found under.</param>
	/// <param name="exclusions">The normalized exclusion entries.</param>
	/// <returns>True when the file belongs in the scan.</returns>
	private static bool IsScannable(string file, string root, IReadOnlyList<string> exclusions) =>
		!IsExcluded(file, root, exclusions)
		&& !IsRepoNested(AbsoluteFilePath.Create<AbsoluteFilePath>(file).AbsoluteDirectoryPath, root);

	/// <summary>
	/// The form of a matched directory to show. It stays relative while a single workspace is being
	/// scanned, and becomes absolute once several roots could produce the same relative path.
	/// </summary>
	/// <param name="directory">Absolute path of the directory to show.</param>
	/// <param name="roots">The roots being scanned.</param>
	/// <returns>The path to display.</returns>
	internal static string DisplayPath(string directory, IReadOnlyList<string> roots)
	{
		Ensure.NotNull(roots);

		if (roots.Count != 1)
		{
			return directory;
		}

		string root = roots[0];

		if (string.Equals(directory, root, PathComparison))
		{
			string name = Path.GetFileName(root);
			return name.Length > 0 ? name : root;
		}

		string prefix = root + Path.DirectorySeparatorChar;
		return directory.StartsWith(prefix, PathComparison)
			? directory[prefix.Length..]
			: directory;
	}

	private static string NormalizeRoot(string root) =>
		Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

	private static bool HasDirectorySeparator(string value) =>
		value.Contains(Path.DirectorySeparatorChar) || value.Contains(Path.AltDirectorySeparatorChar);

	private static string[] DirectorySegmentsBelow(string root, string filePath)
	{
		string? directory = Path.GetDirectoryName(filePath);
		if (string.IsNullOrEmpty(directory))
		{
			return [];
		}

		string relative = Path.GetRelativePath(root, directory);
		return relative == "."
			? []
			: relative.Split(
				[Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
				StringSplitOptions.RemoveEmptyEntries);
	}

	private static async Task<SyncedFile?> ProcessUniqueFilenameAsync(
		string uniqueFilename,
		Collection<string> fileEnumeration,
		IReadOnlyList<string> roots,
		HashSet<string> commitDirectories,
		List<string> writtenFiles,
		CancellationToken ct)
	{
		IEnumerable<string> fileMatches = fileEnumeration.Where(f => Path.GetFileName(f) == uniqueFilename);
		Dictionary<string, Collection<string>> results = [];

		using SHA256 sha256 = SHA256.Create();

		foreach (string file in fileMatches)
		{
			ct.ThrowIfCancellationRequested();
			using FileStream fileStream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
			fileStream.Position = 0;
			byte[] hash = await sha256.ComputeHashAsync(fileStream, ct).ConfigureAwait(false);
			string hashStr = HashToString(hash);
			if (!results.TryGetValue(hashStr, out Collection<string>? result))
			{
				result = [];
				results.Add(hashStr, result);
			}

			result.Add(Path.GetDirectoryName(file) ?? string.Empty);
		}

		IEnumerable<string> allDirectories = results.SelectMany(r => r.Value);
		commitDirectories.UnionWith(allDirectories);

		if (results.Count > 1)
		{
			return await HandleMultipleHashGroupsAsync(results, uniqueFilename, roots, writtenFiles, ct).ConfigureAwait(false);
		}

		if (results.Count == 1)
		{
			AnsiConsole.MarkupLine($"[green]All files in sync for:[/] {uniqueFilename.EscapeMarkup()}");
		}

		return null;
	}

	private static async Task<SyncedFile?> HandleMultipleHashGroupsAsync(
		Dictionary<string, Collection<string>> results,
		string uniqueFilename,
		IReadOnlyList<string> roots,
		List<string> writtenFiles,
		CancellationToken ct)
	{
		Dictionary<string, DateTime> oldestModificationDates = CalculateOldestModificationDates(results, uniqueFilename);

		// Sort by oldest modification date (most recent first)
		Dictionary<string, Collection<string>> sortedResults = results
			.OrderByDescending(r => oldestModificationDates[r.Key])
			.ToDictionary(r => r.Key, r => r.Value);

		DisplayHashGroupsTable(sortedResults, uniqueFilename, oldestModificationDates, roots);

		string syncHash = PromptForSyncHash(sortedResults);

		return string.IsNullOrWhiteSpace(syncHash)
			? null
			: await SyncFilesToHashAsync(syncHash, sortedResults, uniqueFilename, roots, writtenFiles, ct).ConfigureAwait(false);
	}

	internal static Dictionary<string, DateTime> CalculateOldestModificationDates(
		Dictionary<string, Collection<string>> results,
		string uniqueFilename)
	{
		// Reduce the name to a bare file name rather than trusting the caller, and join instead of
		// combining: Path.Combine returns a rooted second argument on its own, discarding the
		// directory, where Path.Join always keeps both.
		string fileName = Path.GetFileName(uniqueFilename);

		Dictionary<string, DateTime> oldestModificationDates = [];
		foreach ((string hash, Collection<string> directories) in results)
		{
			DateTime oldestModified = directories
				.Min(dir => new FileInfo(Path.Join(dir, fileName)).LastWriteTime);

			oldestModificationDates[hash] = oldestModified;
		}

		return oldestModificationDates;
	}

	internal static void DisplayHashGroupsTable(
		Dictionary<string, Collection<string>> results,
		string uniqueFilename,
		Dictionary<string, DateTime> oldestModificationDates,
		IReadOnlyList<string> roots)
	{
		AnsiConsole.WriteLine();
		AnsiConsole.MarkupLine($"[bold yellow]Differences found for:[/] {uniqueFilename.EscapeMarkup()}");
		AnsiConsole.WriteLine();

		foreach ((string hash, Collection<string> directories) in results)
		{
			Table table = new()
			{
				Title = new TableTitle($"[bold]{hash.EscapeMarkup()}[/] ({oldestModificationDates[hash].ToString("g", CultureInfo.CurrentCulture).EscapeMarkup()})"),
			};
			table.AddColumn("Directory");
			table.Border(TableBorder.Rounded);

			foreach (string dir in directories)
			{
				table.AddRow(DisplayPath(dir, roots).EscapeMarkup());
			}

			AnsiConsole.Write(table);
			AnsiConsole.WriteLine();
		}
	}

	private static string PromptForSyncHash(Dictionary<string, Collection<string>> results)
	{
		List<string> choices = [.. results.Keys, "(skip)"];

		string selection = AnsiConsole.Prompt(
			new SelectionPrompt<string>()
				.Title("[bold]Select a hash to sync all files to:[/]")
				.PageSize(10)
				.AddChoices(choices));

		return selection == "(skip)" ? string.Empty : selection;
	}

	private static async Task<SyncedFile?> SyncFilesToHashAsync(
		string syncHash,
		Dictionary<string, Collection<string>> results,
		string uniqueFilename,
		IReadOnlyList<string> roots,
		List<string> writtenFiles,
		CancellationToken ct)
	{
		Collection<string> destinationDirectories = results
			.Where(r => r.Key != syncHash)
			.SelectMany(r => r.Value)
			.ToCollection();

		if (!results.TryGetValue(syncHash, out Collection<string>? sourceDirectories))
		{
			AnsiConsole.MarkupLine("[red]Hash not found in results.[/]");
			await Task.CompletedTask.ConfigureAwait(false);
			return null;
		}

		string sourceDir = sourceDirectories[0];

		// Reduce the name to a bare file name, and join rather than combine. Path.Combine returns a
		// rooted second argument on its own, which here would make source and destination the same
		// path and copy the file over itself; Path.Join always keeps the directory.
		string fileName = Path.GetFileName(uniqueFilename);
		string sourceFile = Path.Join(sourceDir, fileName);

		AnsiConsole.MarkupLine("[bold]Planned copies:[/]");
		foreach (string dir in destinationDirectories)
		{
			string destinationFile = Path.Join(DisplayPath(dir, roots), fileName);
			AnsiConsole.MarkupLine($"  [blue]{DisplayPath(sourceDir, roots).EscapeMarkup()}[/] -> [yellow]{destinationFile.EscapeMarkup()}[/]");
		}

		AnsiConsole.WriteLine();

		bool confirmed = await AnsiConsole.ConfirmAsync("Proceed with sync?", defaultValue: false, ct).ConfigureAwait(false);

		if (!confirmed)
		{
			return null;
		}

		AnsiConsole.WriteLine();
		foreach (string dir in destinationDirectories)
		{
			ct.ThrowIfCancellationRequested();
			string destinationFile = Path.Join(dir, fileName);
			AnsiConsole.MarkupLine($"[green]Copying:[/] {DisplayPath(sourceDir, roots).EscapeMarkup()} -> {DisplayPath(dir, roots).EscapeMarkup()}");
			File.Copy(sourceFile, destinationFile, overwrite: true);

			// Recorded as each copy lands, so a copy that throws partway leaves only what was
			// actually overwritten to be committed.
			writtenFiles.Add(destinationFile);
		}

		return new SyncedFile(fileName, syncHash, sourceDir);
	}

	private static async Task<IReadOnlyList<BranchSwitch>> CommitChangedFilesAsync(
		IReadOnlyList<string> writtenFiles,
		string branchName)
	{
		AnsiConsole.WriteLine();

		// Only what the sync overwrote is committed. Every other scanned copy, in a group the user
		// skipped or one already in sync, is left alone, since it may hold the user's own edit.
		Collection<string> commitFiles = await SyncGit.FindChangedFilesAsync(writtenFiles).ConfigureAwait(false);

		if (commitFiles.Count == 0)
		{
			return [];
		}

		AnsiConsole.WriteLine();
		bool confirmed = await AnsiConsole.ConfirmAsync("Commit changed files?", defaultValue: false).ConfigureAwait(false);

		if (!confirmed)
		{
			return [];
		}

		AnsiConsole.WriteLine();
		return await CommitFilesAsync(commitFiles, branchName).ConfigureAwait(false);
	}

	/// <summary>
	/// Commits the changed files, onto the sync branch in each repository when one is named.
	/// </summary>
	/// <param name="commitFiles">Absolute paths of the files to commit.</param>
	/// <param name="branchName">The sync branch, or empty to commit onto whatever is checked out.</param>
	/// <returns>The switches to undo once pushing is done, empty when committing in place.</returns>
	internal static async Task<IReadOnlyList<BranchSwitch>> CommitFilesAsync(IReadOnlyList<string> commitFiles, string branchName)
	{
		Ensure.NotNull(commitFiles);

		IReadOnlyList<BranchSwitch> branchSwitches = [];
		IEnumerable<string> toCommit = commitFiles;

		if (!string.IsNullOrEmpty(branchName))
		{
			branchSwitches = await SwitchReposToBranchAsync(commitFiles, branchName).ConfigureAwait(false);

			// A repo that could not be switched keeps its checked-out branch, which is exactly what
			// --branch exists to avoid, so its files are left uncommitted rather than landing there.
			HashSet<string> switched = new(branchSwitches.Select(s => s.RepoRoot), StringComparer.Ordinal);

			List<string> switchedFiles = [];
			foreach (string filePath in commitFiles)
			{
				if (await SyncGit.RepoRootForAsync(filePath).ConfigureAwait(false) is string root && switched.Contains(root))
				{
					switchedFiles.Add(filePath);
				}
			}

			toCommit = switchedFiles;
		}

		foreach (string filePath in toCommit)
		{
			await SyncGit.CommitFileAsync(filePath).ConfigureAwait(false);
		}

		return branchSwitches;
	}

	internal static async Task<IReadOnlyList<BranchSwitch>> SwitchReposToBranchAsync(IEnumerable<string> commitFiles, string branchName)
	{
		List<BranchSwitch> branchSwitches = [];
		List<(string File, string? Root)> fileRoots = [];
		foreach (string filePath in commitFiles)
		{
			fileRoots.Add((filePath, await SyncGit.RepoRootForAsync(filePath).ConfigureAwait(false)));
		}

		foreach (string repoRoot in await SyncGit.RepoRootsForAsync(fileRoots.Select(f => f.File)).ConfigureAwait(false))
		{
			List<string> repoFiles = [.. fileRoots
				.Where(f => string.Equals(f.Root, repoRoot, StringComparison.Ordinal))
				.Select(f => f.File)];

			BranchSwitch? branchSwitch;
			try
			{
				branchSwitch = await SyncGit.SwitchToSyncBranchAsync(repoRoot, branchName, repoFiles).ConfigureAwait(false);
			}
			catch (GitException ex)
			{
				AnsiConsole.MarkupLine($"[red]Could not check out {branchName.EscapeMarkup()} in:[/] {repoRoot.EscapeMarkup()}");
				AnsiConsole.MarkupLine($"[red]{ex.Message.EscapeMarkup()}[/]");
				continue;
			}

			if (branchSwitch is null)
			{
				AnsiConsole.MarkupLine($"[yellow]Skipping (no commits to branch from):[/] {repoRoot.EscapeMarkup()}");
				continue;
			}

			AnsiConsole.MarkupLine($"[green]On branch[/] {branchName.EscapeMarkup()} [green]in:[/] {repoRoot.EscapeMarkup()}");
			branchSwitches.Add(branchSwitch);
		}

		return branchSwitches;
	}

	/// <summary>
	/// Returns each repository to the branch it was on before the sync branch was checked out.
	/// </summary>
	/// <param name="branchSwitches">The switches recorded by <see cref="SyncGit.SwitchToSyncBranchAsync"/>.</param>
	/// <returns>A task that completes once every checkout has been restored.</returns>
	internal static async Task RestoreBranchesAsync(IReadOnlyList<BranchSwitch> branchSwitches)
	{
		Ensure.NotNull(branchSwitches);

		foreach (BranchSwitch branchSwitch in branchSwitches)
		{
			try
			{
				await SyncGit.RestoreBranchAsync(branchSwitch).ConfigureAwait(false);
			}
			catch (GitException ex)
			{
				AnsiConsole.MarkupLine($"[red]Could not restore {branchSwitch.OriginalBranch.EscapeMarkup()} in:[/] {branchSwitch.RepoRoot.EscapeMarkup()}");
				AnsiConsole.MarkupLine($"[red]{ex.Message.EscapeMarkup()}[/]");
			}
		}
	}

	/// <summary>
	/// Builds the git push arguments, which must set the upstream when sync created the branch
	/// locally and the remote has never seen it.
	/// </summary>
	/// <param name="branchName">The sync branch, or empty when committing in place.</param>
	/// <returns>The arguments to pass to git.</returns>
	internal static string BuildPushArguments(string branchName) =>
		string.IsNullOrEmpty(branchName)
			? "push"
			: $"push --set-upstream origin {branchName}";

	internal async Task<PushResult> PushToRemoteAsync(
		HashSet<string> commitDirectories,
		bool autoPush,
		string branchName,
		IReadOnlyList<BranchSwitch> branchSwitches,
		CancellationToken ct)
	{
		List<HeldBackRepo> heldBack = [];

		// A branch sync just created has no upstream, so AheadBy is zero and the tracking-based
		// check would never find anything to push; the recorded base tip answers it instead.
		Collection<string> pushDirectories = string.IsNullOrEmpty(branchName)
			? await SyncGit.FindPushableDirectoriesAsync(commitDirectories, heldBack).ConfigureAwait(false)
			: await FindPushableBranchDirectoriesAsync(branchSwitches, heldBack).ConfigureAwait(false);

		if (pushDirectories.Count == 0)
		{
			return new PushResult([], [], heldBack);
		}

		AnsiConsole.WriteLine();
		bool confirmed;
		if (autoPush)
		{
			AnsiConsole.MarkupLine("[dim]--auto-push enabled; all unpushed commits are by KtsuTools, pushing without prompting.[/]");
			confirmed = true;
		}
		else
		{
			confirmed = await AnsiConsole.ConfirmAsync("Push changes to remote?", defaultValue: false, cancellationToken: ct).ConfigureAwait(false);
		}

		if (!confirmed)
		{
			return new PushResult([], [], heldBack);
		}

		AnsiConsole.WriteLine();
		List<string> pushed = [];
		List<string> failed = [];
		foreach (string dir in pushDirectories)
		{
			ct.ThrowIfCancellationRequested();
			if (await PushDirectoryAsync(dir, branchName, ct).ConfigureAwait(false))
			{
				pushed.Add(dir);
			}
			else
			{
				failed.Add(dir);
			}
		}

		return new PushResult(pushed, failed, heldBack);
	}

	internal static async Task<Collection<string>> FindPushableBranchDirectoriesAsync(
		IReadOnlyList<BranchSwitch> branchSwitches,
		ICollection<HeldBackRepo>? heldBack = null)
	{
		Ensure.NotNull(branchSwitches);

		Collection<string> pushDirectories = [];

		foreach (BranchSwitch branchSwitch in branchSwitches)
		{
			IReadOnlyList<string> authors =
				await SyncGit.CommitAuthorsSinceBaseAsync(branchSwitch.RepoRoot, branchSwitch.OriginalTipSha).ConfigureAwait(false);

			if (ClassifyUnpushedAuthors(branchSwitch.RepoRoot, authors, heldBack))
			{
				pushDirectories.Add(branchSwitch.RepoRoot);
				AnsiConsole.MarkupLine($"[cyan]{branchSwitch.RepoRoot.EscapeMarkup()}[/] can be pushed automatically");
			}
		}

		return pushDirectories;
	}

	internal async Task<bool> PushDirectoryAsync(string repoRoot, string branchName, CancellationToken ct)
	{
		AnsiConsole.MarkupLine($"[green]Pushing:[/] {repoRoot.EscapeMarkup()}");

		// Pulling only makes sense for a branch that tracks a remote one. A sync branch may not
		// exist on the remote at all, and `git pull` there fails for want of tracking information.
		if (string.IsNullOrEmpty(branchName))
		{
			AnsiConsole.MarkupLine("[dim]Pulling remote changes...[/]");
			ProcessResult pull = await processService.RunAsync("git", "pull", repoRoot, ct).ConfigureAwait(false);
			if (pull.ExitCode != 0)
			{
				string pullMessage = pull.Errors.Count > 0 ? string.Join('\n', pull.Errors) : string.Join('\n', pull.Output);
				AnsiConsole.MarkupLine($"[red]Pull failed for:[/] {repoRoot.EscapeMarkup()}");
				AnsiConsole.MarkupLine($"[red]{pullMessage.EscapeMarkup()}[/]");
				AnsiConsole.MarkupLine("[yellow]Skipping push to avoid non-fast-forward; resolve conflicts manually.[/]");
				return false;
			}
		}

		ProcessResult push = await processService.RunAsync("git", BuildPushArguments(branchName), repoRoot, ct).ConfigureAwait(false);
		if (push.ExitCode == 0)
		{
			AnsiConsole.MarkupLine($"[green]Successfully pushed:[/] {repoRoot.EscapeMarkup()}");
			return true;
		}

		string pushMessage = push.Errors.Count > 0 ? string.Join('\n', push.Errors) : string.Join('\n', push.Output);
		AnsiConsole.MarkupLine($"[red]Error pushing:[/] {pushMessage.EscapeMarkup()}");
		return false;
	}

	/// <summary>
	/// Converts a byte array hash to a hexadecimal string.
	/// </summary>
	/// <param name="array">The byte array to convert.</param>
	/// <returns>A hexadecimal string representation of the hash.</returns>
	internal static string HashToString(byte[] array)
	{
		StringBuilder builder = new();
		for (int i = 0; i < array.Length; i++)
		{
			_ = builder.Append(array[i].ToString("X2", CultureInfo.InvariantCulture));
		}

		return builder.ToString();
	}

	/// <summary>
	/// Checks if a directory path is inside a nested git repository (a repo inside another repo).
	/// </summary>
	/// <param name="directoryPath">The directory path to check.</param>
	/// <param name="scanRoot">
	/// The scan root the directory was found under. Only repositories at or below it count, so a repository
	/// above the workspace (a dotfiles repo at the home directory, say) does not make every repository in it
	/// nested. When null, the walk goes up to the filesystem root.
	/// </param>
	/// <returns>True if the directory is inside a nested git repo.</returns>
	internal static bool IsRepoNested(AbsoluteDirectoryPath directoryPath, string? scanRoot = null)
	{
		string? boundary = scanRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(scanRoot));
		AbsoluteDirectoryPath checkDir = directoryPath;
		bool foundFirstRepo = false;

		while (!checkDir.IsRoot)
		{
			// A .git file marks a submodule or a worktree, which is a repository of its own.
			string gitPath = Path.Join(checkDir.ToString(), ".git");
			if (Directory.Exists(gitPath) || File.Exists(gitPath))
			{
				if (foundFirstRepo)
				{
					return true;
				}

				foundFirstRepo = true;
			}

			if (boundary is not null && PathComparer.Equals(Path.TrimEndingDirectorySeparator(checkDir.ToString()), boundary))
			{
				break;
			}

			checkDir = checkDir.Parent;
		}

		return false;
	}
}
