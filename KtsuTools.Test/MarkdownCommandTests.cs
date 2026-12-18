// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using KtsuTools.Commands;
using KtsuTools.Infrastructure;
using KtsuTools.Markdown;

using Microsoft.Extensions.DependencyInjection;

using Spectre.Console.Cli;

/// <summary>
/// Runs the <c>markdown</c> verbs through a real <see cref="CommandApp"/>, the way <c>Program</c>
/// wires them, to check what they report and return for a <c>--path</c> they cannot scan.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MarkdownCommandTests : IDisposable
{
	private readonly string root = Path.Join(Path.GetTempPath(), "ktsutools-markdown-cmd-" + Guid.NewGuid().ToString("N"));

	public MarkdownCommandTests()
	{
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Join(root, "README.md"), "# Title\n\nText.\n");
	}

	public void Dispose()
	{
		if (Directory.Exists(root))
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow("lint")]
	[DataRow("clean")]
	public async Task EachVerbExitsNonZeroForAPathThatDoesNotExist(string verb)
	{
		(int exit, string output) = await RunAsync("markdown", verb, "--path", Path.Join(root, "nope")).ConfigureAwait(false);

		Assert.AreEqual(1, exit);
		StringAssert.Contains(output, "does not exist", StringComparison.Ordinal);
		Assert.DoesNotContain("Done.", output);
	}

	[TestMethod]
	[DataRow("lint")]
	[DataRow("clean")]
	public async Task EachVerbRejectsAFileAsThePath(string verb)
	{
		(int exit, string output) = await RunAsync("markdown", verb, "--path", Path.Join(root, "README.md")).ConfigureAwait(false);

		Assert.AreEqual(1, exit);
		StringAssert.Contains(output, "--path takes a directory", StringComparison.Ordinal);
		Assert.DoesNotContain("Done.", output);
	}

	[TestMethod]
	[DataRow("lint")]
	[DataRow("clean")]
	public async Task EachVerbSucceedsForAnExistingDirectory(string verb)
	{
		(int exit, string output) = await RunAsync("markdown", verb, "--path", root).ConfigureAwait(false);

		Assert.AreEqual(0, exit);
		StringAssert.Contains(output, "Done.", StringComparison.Ordinal);
	}

	private static async Task<(int Exit, string Output)> RunAsync(params string[] args)
	{
		ServiceCollection services = new();
		services.AddSingleton<MarkdownService>();

		CommandApp app = new(new TypeRegistrar(services));
		app.Configure(config =>
		{
			config.PropagateExceptions();
			config.AddBranch("markdown", md =>
			{
				md.AddCommand<MarkdownLintCommand>("lint");
				md.AddCommand<MarkdownCleanCommand>("clean");
			});
		});

		int exit = 0;
		string output = await ConsoleCapture.CaptureAsync(async () =>
			exit = await app.RunAsync(args).ConfigureAwait(false)).ConfigureAwait(false);

		return (exit, output);
	}
}
