// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Commands;

using System.ComponentModel;
using System.IO;
using ktsu.Semantics.Paths;
using KtsuTools.Core.UI;
using KtsuTools.FileDedupe;
using Spectre.Console;
using Spectre.Console.Cli;

public sealed class DedupDeleteCommand(FileDedupeService dedupeService) : AsyncCommand<DedupDeleteCommand.Settings>
{
	private readonly FileDedupeService dedupeService = dedupeService;

	public sealed class Settings : DedupSettings
	{
		[CommandOption("-y|--yes")]
		[Description("Skip confirmation prompt")]
		[DefaultValue(false)]
		public bool AssumeYes { get; init; }
	}

	public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
	{
		Ensure.NotNull(settings);
		using CtrlCScope scope = new();

		AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(Path.GetFullPath(settings.Path));

		if (!ExistingDirectory.ExistsOrReport(path.ToString()))
		{
			return 1;
		}

		AnsiConsole.MarkupLine($"[bold]Dedup delete[/] - {path.ToString().EscapeMarkup()}");

		DedupePlan plan = await dedupeService.PlanAsync(path, scope.Token).ConfigureAwait(false);

		if (plan.Removals.Count == 0)
		{
			AnsiConsole.MarkupLine("[green]Nothing to delete.[/]");
			return 0;
		}

		AnsiConsole.MarkupLine($"[yellow]Will delete {plan.Removals.Count} file(s); shortest-filename winners are kept.[/]");

		if (!settings.AssumeYes)
		{
			bool ok = await AnsiConsole.ConfirmAsync("Proceed with deletion?", defaultValue: false, scope.Token).ConfigureAwait(false);
			if (!ok)
			{
				AnsiConsole.MarkupLine("[dim]Cancelled.[/]");
				return 0;
			}
		}

		DedupeDeletion result = dedupeService.DeleteRedundant(plan);
		if (result.Failed.Count == 0)
		{
			AnsiConsole.MarkupLine($"[green]Deleted {result.Deleted} file(s).[/]");
			return 0;
		}

		AnsiConsole.MarkupLine($"[red]Deleted {result.Deleted} of {result.Planned} file(s); {result.Failed.Count} could not be deleted.[/]");
		return 1;
	}
}
