// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Commands;

using System.ComponentModel;
using System.IO;
using ktsu.Semantics.Paths;
using KtsuTools.Core.UI;
using KtsuTools.Packages;
using Spectre.Console.Cli;

public sealed class PackagesMigrateCpmCommand(PackagesService packagesService) : AsyncCommand<PackagesMigrateCpmCommand.Settings>
{
	private readonly PackagesService packagesService = packagesService;

	public sealed class Settings : CommandSettings
	{
		[CommandOption("--path <PATH>", isRequired: true)]
		[Description("Path to the project, solution or directory to migrate")]
		public required string Path { get; init; }
	}

	public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
	{
		Ensure.NotNull(settings);
		using CtrlCScope scope = new();
		string fullPath = Path.GetFullPath(settings.Path);
		return File.Exists(fullPath)
			? await packagesService.MigrateToCpmAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(fullPath),
				scope.Token).ConfigureAwait(false)
			: await packagesService.MigrateToCpmAsync(
				AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(fullPath),
				scope.Token).ConfigureAwait(false);
	}
}
