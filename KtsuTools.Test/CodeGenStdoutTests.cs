// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using ktsu.Semantics.Paths;
using KtsuTools.CodeGen;

/// <summary>
/// What <c>codegen</c> prints when it is not given <c>--output</c>: the generated code, and nothing
/// else, so <c>codegen ... &gt; out.py</c> and pipes get usable source.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CodeGenStdoutTests
{
	/// <summary>A function whose signature is longer than 80 columns in every language.</summary>
	private const string LongSignatureYaml =
		"""
		functionDeclaration:
		  name: CombineEveryParameterIntoOneResult
		  returnType: int
		  parameters:
		    - name: firstParameterWithALongName
		      type: int
		    - name: secondParameterWithALongName
		      type: int
		    - name: thirdParameterWithALongName
		      type: int
		""";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow("python")]
	[DataRow("csharp")]
	public async Task StdoutIsExactlyTheCodeWrittenToAFile(string language)
	{
		string directory = Path.Combine(Path.GetTempPath(), $"codegen-stdout-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);

		try
		{
			string input = Path.Combine(directory, "long.yaml");
			string output = Path.Combine(directory, "long.out");
			await File.WriteAllTextAsync(input, LongSignatureYaml, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int fileExit = await new CodeGenService().GenerateAsync(
				AbsoluteFilePath.Create<AbsoluteFilePath>(input),
				language,
				AbsoluteFilePath.Create<AbsoluteFilePath>(output),
				TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
			string expected = await File.ReadAllTextAsync(output, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

			int stdoutExit = -1;
			string stdout = await ConsoleCapture.CaptureAsync(async () =>
				stdoutExit = await new CodeGenService().GenerateAsync(
					AbsoluteFilePath.Create<AbsoluteFilePath>(input),
					language,
					ct: TestContext.CancellationTokenSource.Token).ConfigureAwait(false)).ConfigureAwait(false);

			Assert.AreEqual(0, fileExit);
			Assert.AreEqual(0, stdoutExit);
			Assert.IsTrue(expected.Split('\n').Any(line => line.Length > 80), "The sample must produce a line longer than 80 columns.");
			Assert.AreEqual(expected, stdout);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}
}
