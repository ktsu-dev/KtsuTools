// Copyright (c) 2023-2026 ktsu-dev contributors

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ktsu.KtsuTools.Test")]

namespace KtsuTools.CodeGen;

using ktsu.Coder;
using ktsu.Coder.Ast;
using ktsu.Coder.Languages;
using ktsu.Coder.Serialization;
using ktsu.Semantics.Paths;

using Microsoft.Extensions.DependencyInjection;

using Spectre.Console;

/// <summary>
/// Generates source from a YAML description of an abstract syntax tree.
/// </summary>
/// <remarks>
/// The AST, the YAML on both sides of it and every generator come from
/// <see href="https://github.com/ktsu-dev/Coder">ktsu.Coder</see>. This module used to carry its own
/// — an <c>IAstNode</c>, five node types, a hand-written YAML reader and a C# and a Python emitter,
/// all of which that package already had along with C++, JavaScript, a round trip back to YAML, and
/// a test suite. What is left here is what a command-line front end is actually for: finding the
/// file, choosing the generator, and putting the result somewhere.
/// </remarks>
public class CodeGenService
{
	/// <summary>
	/// Every generator ktsu.Coder registers, found by the language id a caller asks for.
	/// </summary>
	/// <remarks>
	/// The generators come from Coder's own registration rather than a list kept here, so a language
	/// Coder adds is offered without a change to this command. A hand-kept list offered four of
	/// Coder's seven languages long after C, Rust and Go shipped.
	/// </remarks>
	private static readonly ILanguageGeneratorResolver Resolver = CreateResolver();

	/// <summary>
	/// Gets the languages this command can generate.
	/// </summary>
	public static IEnumerable<string> Languages => Resolver.Generators.Select(generator => generator.LanguageId);

	/// <summary>
	/// Generates code from a YAML AST definition file.
	/// </summary>
	/// <param name="inputFile">Absolute path to the YAML AST input file.</param>
	/// <param name="language">Target language identifier (e.g. "csharp", "cpp").</param>
	/// <param name="outputFile">Optional absolute path to write generated code to. If null, the code is written to stdout exactly as generated, with nothing around it.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>Exit code (0 for success).</returns>
	/// <remarks>
	/// CA1822 and S2325 are the same complaint from two analyzers, and the answer to both is that
	/// this service is a singleton injected into <c>CodeGenCommand</c>'s constructor: a static
	/// method here would leave the command holding a dependency it takes and never uses.
	/// </remarks>
#pragma warning disable CA1822, S2325 // Mark members as static
	public async Task<int> GenerateAsync(AbsoluteFilePath inputFile, string language, AbsoluteFilePath? outputFile = null, CancellationToken ct = default)
#pragma warning restore CA1822, S2325
	{
		Ensure.NotNull(inputFile);
		Ensure.NotNull(language);

		string fullPath = inputFile.ToString();

		if (!File.Exists(fullPath))
		{
			AnsiConsole.MarkupLine($"[red]Error: Input file '{fullPath.EscapeMarkup()}' does not exist.[/]");
			return 1;
		}

		if (!Resolver.TryGetByLanguageId(language, out ILanguageGenerator? generator))
		{
			AnsiConsole.MarkupLine($"[red]Error: Unknown language '{language.EscapeMarkup()}'.[/]");
			AnsiConsole.MarkupLine($"[blue]Supported languages: {string.Join(", ", Languages).EscapeMarkup()}[/]");
			return 1;
		}

		string yaml = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);

		if (!TryRead(yaml, out AstNode? node))
		{
			return 1;
		}

		// A generator says whether it can write a node rather than throwing partway through one, so
		// a file naming something the target has no form for is reported here instead of arriving
		// as half a file.
		if (!generator.CanGenerate(node!))
		{
			AnsiConsole.MarkupLine(
				$"[red]Error: {generator.DisplayName.EscapeMarkup()} cannot generate a {node!.GetNodeTypeName().EscapeMarkup()}.[/]");
			return 1;
		}

		string generated = generator.Generate(node!);

		// Without --output the code goes to stdout exactly as generated, with no banner or panel, so
		// `codegen ... > out.py` and pipes get usable source. A panel wraps long lines to the terminal
		// width, and with no terminal at all it renders as an empty box and the code is lost.
		if (outputFile is null)
		{
			await Console.Out.WriteAsync(generated.AsMemory(), ct).ConfigureAwait(false);
			await Console.Out.FlushAsync(ct).ConfigureAwait(false);
			return 0;
		}

		string outputPath = outputFile.ToString();
		AnsiConsole.MarkupLine($"[bold]Code Generation[/] - {generator.DisplayName}");

		// The output folder is made if it is not there yet, and a path that cannot be written —
		// an existing folder, a read-only file — is reported rather than thrown after the work is done.
		try
		{
			string? outputDirectory = Path.GetDirectoryName(outputPath);
			if (!string.IsNullOrEmpty(outputDirectory))
			{
				Directory.CreateDirectory(outputDirectory);
			}

			await File.WriteAllTextAsync(outputPath, generated, ct).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			AnsiConsole.MarkupLine($"[red]Error: Cannot write output to '{outputPath.EscapeMarkup()}': {ex.Message.EscapeMarkup()}[/]");
			return 1;
		}

		AnsiConsole.MarkupLine($"[green]Generated code written to: {outputPath.EscapeMarkup()}[/]");
		return 0;
	}

	/// <summary>
	/// Builds the resolver Coder registers over every generator it ships.
	/// </summary>
	/// <returns>The resolver.</returns>
	private static ILanguageGeneratorResolver CreateResolver()
	{
		using ServiceProvider provider = new ServiceCollection().AddLanguageGenerators().BuildServiceProvider();
		return provider.GetRequiredService<ILanguageGeneratorResolver>();
	}

	/// <summary>
	/// Reads the AST a document describes, reporting rather than throwing when it describes none.
	/// </summary>
	/// <param name="yaml">The document.</param>
	/// <param name="node">The AST it described.</param>
	/// <returns><see langword="true"/> when one was read.</returns>
	internal static bool TryRead(string yaml, out AstNode? node)
	{
		node = null;

		try
		{
			node = new YamlDeserializer().Deserialize(yaml);
		}
		catch (Exception ex) when (ex is YamlDotNet.Core.YamlException or InvalidCastException or ArgumentException or InvalidDataException)
		{
			AnsiConsole.MarkupLine($"[red]Error: could not read the document: {ex.Message.EscapeMarkup()}[/]");
			return false;
		}

		if (node is null)
		{
			AnsiConsole.MarkupLine("[red]Error: the document does not describe an AST node.[/]");
			return false;
		}

		return true;
	}
}
