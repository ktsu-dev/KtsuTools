// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Infrastructure;

using System.Linq;
using KtsuTools.Commands;
using Spectre.Console.Cli;

/// <summary>
/// Refuses an option the command does not declare, before the command runs.
/// </summary>
/// <remarks>
/// Spectre parses leniently: an undeclared option is parked in
/// <see cref="CommandContext.Remaining"/> instead of being refused, and a command that never reads
/// it runs as though the option had not been given. A typo of a safety flag then reverses its
/// effect: <c>sync --brach x --auto-push</c> commits to and pushes whatever branch is checked out,
/// and <c>packages update --whatif</c> rewrites every project for real.
/// <para>
/// Strict parsing would refuse these too, but it would also turn <c>ktools git status --short</c>
/// into a bare "unknown option" error, losing <see cref="GitCommand"/>'s guidance to put git flags
/// after a <c>--</c>. So <c>git</c> is left to report its own, and every other command is refused
/// here. Tokens after a <c>--</c> reach <see cref="IRemainingArguments.Raw"/> as well as
/// <see cref="IRemainingArguments.Parsed"/>, and are not options the user meant for ktools, so
/// only what appears in <c>Parsed</c> alone is refused.
/// </para>
/// </remarks>
internal sealed class UnknownOptionInterceptor : ICommandInterceptor
{
	/// <inheritdoc/>
	public void Intercept(CommandContext context, CommandSettings settings)
	{
		Ensure.NotNull(context);

		if (settings is GitCommand.Settings)
		{
			return;
		}

		string[] unknown = UnknownOptions(context.Remaining);
		if (unknown.Length > 0)
		{
			string noun = unknown.Length == 1 ? "option" : "options";
			throw new InvalidOperationException(
				$"Unknown {noun} for '{context.Name}': {string.Join(", ", unknown)}. Run with --help to see the options it takes.");
		}
	}

	/// <summary>
	/// The options Spectre claimed but no command declared: those in
	/// <see cref="IRemainingArguments.Parsed"/> that were not passed through after a <c>--</c>.
	/// </summary>
	/// <param name="remaining">The remaining arguments of the parsed command line.</param>
	/// <returns>The unknown options, in the order Spectre lists them.</returns>
	internal static string[] UnknownOptions(IRemainingArguments remaining)
	{
		Ensure.NotNull(remaining);

		HashSet<string> rawTokens = new(StringComparer.Ordinal);
		foreach (string token in remaining.Raw)
		{
			rawTokens.Add(token);
			int equals = token.IndexOf('=', StringComparison.Ordinal);
			if (equals > 0)
			{
				rawTokens.Add(token[..equals]);
			}
		}

		return [.. remaining.Parsed.Select(group => group.Key).Where(key => !rawTokens.Contains(key))];
	}
}
