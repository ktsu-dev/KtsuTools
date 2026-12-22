// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.IO;
using System.Threading.Tasks;
using KtsuTools.Core.Services;
using KtsuTools.FileDedupe;
using KtsuTools.Sync;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Spectre parses leniently, so an option a command does not declare is parked in the remaining
/// arguments rather than refused. A typo of a safety flag such as <c>--branch</c> or
/// <c>--what-if</c> would otherwise be dropped and the command would run without it (#318).
/// </summary>
[TestClass]
[DoNotParallelize]
public class UnknownOptionTests
{
	[TestMethod]
	public async Task AnUnknownOptionFailsAndIsNamed()
	{
		using TempDirectory directory = new();

		(int exit, string output) = await RunAsync(["dedup", "scan", "--path", directory.Path, "--bogus", "value"]).ConfigureAwait(false);

		Assert.AreNotEqual(0, exit);
		StringAssert.Contains(output, "--bogus");
		Assert.IsFalse(output.Contains("No duplicate groups found", StringComparison.Ordinal), "The command must not run.");
	}

	[TestMethod]
	public async Task AMistypedSyncBranchFailsBeforeTouchingAnyRepository()
	{
		using TempDirectory directory = new();
		await File.WriteAllTextAsync(Path.Combine(directory.Path, ".editorconfig"), "root = true\n").ConfigureAwait(false);

		(int exit, string output) = await RunAsync(["sync", "--path", directory.Path, "--filename", ".editorconfig", "--brach", "sync/x"]).ConfigureAwait(false);

		Assert.AreNotEqual(0, exit);
		StringAssert.Contains(output, "--brach");
		Assert.IsFalse(output.Contains("Scanning for", StringComparison.Ordinal), "Sync must not start scanning.");
	}

	[TestMethod]
	public async Task AKnownOptionStillRuns()
	{
		using TempDirectory directory = new();

		(int exit, string output) = await RunAsync(["dedup", "scan", "--path", directory.Path]).ConfigureAwait(false);

		Assert.AreEqual(0, exit, output);
	}

	private static async Task<(int Exit, string Output)> RunAsync(string[] args)
	{
		ServiceCollection services = new();
		services.AddCoreServices();
		services.AddSingleton<FileDedupeService>();
		services.AddSingleton<SyncService>();
		services.AddSingleton<SyncConfigService>();

		int exit = int.MinValue;
		string output = await ConsoleCapture.CaptureAsync(() =>
		{
			exit = Program.Run(args, services);
			return Task.CompletedTask;
		}).ConfigureAwait(false);

		return (exit, output);
	}

	private sealed class TempDirectory : IDisposable
	{
		public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ktools-318-" + Guid.NewGuid().ToString("N"));

		public TempDirectory() => Directory.CreateDirectory(Path);

		public void Dispose() => Directory.Delete(Path, recursive: true);
	}
}
