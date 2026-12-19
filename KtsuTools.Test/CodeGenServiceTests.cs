// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using ktsu.Coder.Ast;
using ktsu.Coder.Languages;
using ktsu.Semantics.Paths;
using KtsuTools.CodeGen;

/// <summary>
/// What the <c>codegen</c> command does with a document, now that the AST, the reader and every
/// generator belong to <c>ktsu.Coder</c>.
/// </summary>
/// <remarks>
/// These no longer test a generator — that package tests its own, across every language and far
/// more thoroughly than a copy here ever did. What is left to test is the part this module still
/// owns: that a document reaches a generator, that the right one is chosen, and that a document
/// which describes nothing is reported rather than thrown.
/// </remarks>
[TestClass]
public class CodeGenServiceTests
{
	/// <summary>A function, in the shape Coder's reader expects.</summary>
	private const string SampleYaml =
		"""
		functionDeclaration:
		  name: Add
		  returnType: int
		  parameters:
		    - name: a
		      type: int
		    - name: b
		      type: int
		""";

	/// <summary>
	/// The document reaches an AST rather than a bespoke parser's idea of one.
	/// </summary>
	[TestMethod]
	public void ADocumentIsReadAsAnAst()
	{
		Assert.IsTrue(CodeGenService.TryRead(SampleYaml, out AstNode? node));

		FunctionDeclaration function = (FunctionDeclaration)node!;

		Assert.AreEqual("Add", function.Name);
		Assert.HasCount(2, function.Parameters);
	}

	/// <summary>
	/// A document that is well-formed YAML and describes no node is an error to report, not an
	/// exception to let out of a command.
	/// </summary>
	[TestMethod]
	public void ADocumentDescribingNoNodeIsReported() =>
		Assert.IsFalse(CodeGenService.TryRead("somethingElse: 3", out _));

	/// <summary>
	/// A document that is not YAML at all is the same kind of answer.
	/// </summary>
	[TestMethod]
	public void ADocumentThatIsNotYamlIsReported() =>
		Assert.IsFalse(CodeGenService.TryRead("\t- : :\n  bad", out _));

	/// <summary>
	/// Every generator <c>ktsu.Coder</c> ships is offered, by its own language id. The list is read
	/// from Coder's assembly rather than written out here, so a language Coder adds fails this test
	/// until the command offers it, instead of the test going stale alongside the command.
	/// </summary>
	[TestMethod]
	public void EveryLanguageCoderHasIsOffered()
	{
		string[] shipped = [.. typeof(ILanguageGenerator).Assembly.GetTypes()
			.Where(type => type is { IsClass: true, IsAbstract: false }
				&& typeof(ILanguageGenerator).IsAssignableFrom(type)
				&& type.GetConstructor(Type.EmptyTypes) is not null)
			.Select(type => ((ILanguageGenerator)Activator.CreateInstance(type)!).LanguageId)
			.Order(StringComparer.Ordinal)];

		Assert.IsGreaterThanOrEqualTo(7, shipped.Length, $"Coder ships at least seven generators, found: {string.Join(", ", shipped)}");
		CollectionAssert.AreEquivalent(shipped, CodeGenService.Languages.ToArray());
	}

	/// <summary>
	/// C, Rust and Go were in the pinned Coder package but not offered: <c>--lang rust</c> printed
	/// "Unknown language" and exited 1 (ktsu-dev/KtsuTools#280).
	/// </summary>
	/// <param name="language">The language asked for.</param>
	/// <param name="expected">Text the generated function must contain.</param>
	[TestMethod]
	[DataRow("c", "Add(")]
	[DataRow("rust", "fn Add(a: i32, b: i32)")]
	[DataRow("go", "func Add")]
	public async Task GeneratingCRustAndGoWritesTheOutputFile(string language, string expected)
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "add.yaml");
			string output = Path.Combine(directory, $"add.{language}.txt");
			await File.WriteAllTextAsync(input, SampleYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int exit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				language,
				AbsoluteFilePath.Create<AbsoluteFilePath>(output),
				TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			Assert.AreEqual(0, exit);
			Assert.Contains(expected, await File.ReadAllTextAsync(output, TestContext.CancellationTokenSource.Token).ConfigureAwait(false));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// End to end: a file in, a file out, in the language asked for.
	/// </summary>
	[TestMethod]
	public async Task GeneratingWritesTheRequestedLanguageToTheOutputFile()
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "add.yaml");
			string output = Path.Combine(directory, "add.hpp");
			await File.WriteAllTextAsync(input, SampleYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int exit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				"cpp",
				AbsoluteFilePath.Create<AbsoluteFilePath>(output),
				TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			Assert.AreEqual(0, exit);
			Assert.Contains("int Add(int a, int b)", await File.ReadAllTextAsync(output, TestContext.CancellationTokenSource.Token).ConfigureAwait(false));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// A language nobody has a generator for is an exit code and a list, not a crash.
	/// </summary>
	[TestMethod]
	public async Task AnUnknownLanguageIsRefused()
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "add.yaml");
			await File.WriteAllTextAsync(input, SampleYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int exit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				"cobol",
				ct: TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			Assert.AreEqual(1, exit);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// An output folder that does not exist yet is made, rather than the write failing after the
	/// code has been generated.
	/// </summary>
	[TestMethod]
	public async Task GeneratingIntoAMissingFolderCreatesIt()
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "add.yaml");
			string output = Path.Combine(directory, "gen", "nested", "add.hpp");
			await File.WriteAllTextAsync(input, SampleYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int exit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				"cpp",
				AbsoluteFilePath.Create<AbsoluteFilePath>(output),
				TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			Assert.AreEqual(0, exit);
			Assert.Contains("int Add(int a, int b)", await File.ReadAllTextAsync(output, TestContext.CancellationTokenSource.Token).ConfigureAwait(false));
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// An output path that names an existing folder cannot be written, which is an exit code and
	/// a message, not an exception out of the command.
	/// </summary>
	[TestMethod]
	public async Task GeneratingOntoAnExistingFolderIsRefused()
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "add.yaml");
			string output = Path.Combine(directory, "taken");
			Directory.CreateDirectory(output);
			await File.WriteAllTextAsync(input, SampleYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int exit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				"cpp",
				AbsoluteFilePath.Create<AbsoluteFilePath>(output),
				TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			Assert.AreEqual(1, exit);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>Gets or sets the context the test platform supplies.</summary>
	public TestContext TestContext { get; set; } = null!;
}
