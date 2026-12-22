// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KtsuTools.Commands;
using KtsuTools.Core.Services.Settings;
using KtsuTools.Merge;
using KtsuTools.Sync;
using Moq;
using Spectre.Console.Cli;

/// <summary>
/// A saved merge batch or sync configuration is meant to be run from anywhere, so a relative
/// directory given when saving must be resolved against the directory it was saved from, not
/// against whichever directory it is later run from.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SavedPathResolutionTests
{
	private string savedFrom = string.Empty;
	private string createdDirectory = string.Empty;
	private string originalDirectory = string.Empty;

	[TestInitialize]
	public void EnterSaveDirectory()
	{
		createdDirectory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ktsu-saved-path-" + Guid.NewGuid().ToString("N")));
		Directory.CreateDirectory(createdDirectory);
		originalDirectory = Environment.CurrentDirectory;
		Environment.CurrentDirectory = createdDirectory;

		// Read back rather than reused: on macOS the temp folder sits behind the /var -> /private/var
		// symlink, and the current directory reports the resolved form that a relative path resolves to.
		savedFrom = Environment.CurrentDirectory;
	}

	[TestCleanup]
	public void LeaveSaveDirectory()
	{
		Environment.CurrentDirectory = originalDirectory;
		Directory.Delete(createdDirectory, recursive: true);
	}

	private static CommandContext Context(string name) => new([], new NoRemainingArguments(), name, data: null);

	private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

	[TestMethod]
	public async Task MergeBatchSaveStoresTheAbsoluteDirectoryItWasSavedFrom()
	{
		using MergeBatchSettings store = new();
		Mock<ISettingsService> settings = new();
		settings.Setup(s => s.LoadOrCreate<MergeBatchSettings>()).Returns(store);
		settings.Setup(s => s.SaveAsync(It.IsAny<MergeBatchSettings>())).Returns(Task.CompletedTask);
		MergeBatchService service = new(settings.Object);
		ICommand<MergeBatchSaveCommand.Settings> command = new MergeBatchSaveCommand(service);

		_ = await ConsoleCapture.CaptureAsync(() => command.ExecuteAsync(
			Context("save"),
			new MergeBatchSaveCommand.Settings { Name = "here", Directory = ".", Filename = "f.txt" },
			CancellationToken.None)).ConfigureAwait(false);

		MergeBatchEntry? saved = service.Get("here");
		Assert.IsNotNull(saved);
		Assert.IsTrue(Path.IsPathFullyQualified(saved.Directory), saved.Directory);
		Assert.AreEqual(Normalize(savedFrom), Normalize(saved.Directory));
	}

	[TestMethod]
	public async Task SyncConfigSaveStoresTheAbsolutePathItWasSavedFrom()
	{
		using SyncConfigSettings store = new();
		Mock<ISettingsService> settings = new();
		settings.Setup(s => s.LoadOrCreate<SyncConfigSettings>()).Returns(store);
		settings.Setup(s => s.SaveAsync(It.IsAny<SyncConfigSettings>())).Returns(Task.CompletedTask);
		SyncConfigService service = new(settings.Object);
		ICommand<SyncConfigSaveCommand.Settings> command = new SyncConfigSaveCommand(service);

		_ = await ConsoleCapture.CaptureAsync(() => command.ExecuteAsync(
			Context("save"),
			new SyncConfigSaveCommand.Settings { Name = "here", Path = ".", Filename = ["f.txt"] },
			CancellationToken.None)).ConfigureAwait(false);

		SyncConfigEntry? saved = service.Get("here");
		Assert.IsNotNull(saved);
		Assert.IsTrue(Path.IsPathFullyQualified(saved.Path), saved.Path);
		Assert.AreEqual(Normalize(savedFrom), Normalize(saved.Path));
	}
}
