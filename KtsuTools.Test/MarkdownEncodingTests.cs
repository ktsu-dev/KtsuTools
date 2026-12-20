// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using System.Text;

using ktsu.Semantics.Paths;

using KtsuTools.Markdown;

/// <summary>
/// <c>markdown clean</c> and <c>markdown lint</c> write a file back in the encoding it was read in,
/// and leave a file that isn't valid in any encoding they can detect alone (#344).
/// </summary>
[TestClass]
[DoNotParallelize]
public class MarkdownEncodingTests
{
	private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

	public static IEnumerable<object[]> Commands => [["clean"], ["lint"]];

	private static async Task RunAsync(string command, string root)
	{
		AbsoluteDirectoryPath path = AbsoluteDirectoryPath.Create<AbsoluteDirectoryPath>(root);
		_ = await ConsoleCapture.CaptureAsync(() => command == "clean"
			? new MarkdownService().CleanAsync(path, applyLinting: true, standardizeLineEndings: false, CancellationToken.None)
			: new MarkdownService().LintAsync(path, CancellationToken.None)).ConfigureAwait(false);
	}

	private static async Task<byte[]> RoundTripAsync(string command, byte[] original)
	{
		string root = Path.Combine(Path.GetTempPath(), "ktsu-markdown-enc-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try
		{
			string file = Path.Combine(root, "README.md");
			await File.WriteAllBytesAsync(file, original).ConfigureAwait(false);
			await RunAsync(command, root).ConfigureAwait(false);
			return await File.ReadAllBytesAsync(file).ConfigureAwait(false);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DynamicData(nameof(Commands))]
	public async Task KeepsAUtf8ByteOrderMark(string command)
	{
		byte[] result = await RoundTripAsync(command, [.. Utf8Bom, .. Encoding.UTF8.GetBytes("##café\n")]).ConfigureAwait(false);

		CollectionAssert.AreEqual(Utf8Bom, result.Take(3).ToArray(), "The byte order mark was dropped.");
		Assert.AreEqual("## café", Encoding.UTF8.GetString(result, 3, result.Length - 3).TrimEnd());
	}

	[TestMethod]
	[DynamicData(nameof(Commands))]
	public async Task AddsNoByteOrderMarkToAFileWithoutOne(string command)
	{
		byte[] result = await RoundTripAsync(command, Encoding.UTF8.GetBytes("##café\n")).ConfigureAwait(false);

		Assert.AreEqual("## café", Encoding.UTF8.GetString(result).TrimEnd());
		CollectionAssert.AreNotEqual(Utf8Bom, result.Take(3).ToArray(), "A byte order mark was added.");
	}

	[TestMethod]
	[DynamicData(nameof(Commands))]
	public async Task KeepsUtf16WithItsByteOrderMark(string command)
	{
		UnicodeEncoding utf16 = new(bigEndian: false, byteOrderMark: true);
		byte[] result = await RoundTripAsync(command, [.. utf16.GetPreamble(), .. utf16.GetBytes("##café\n")]).ConfigureAwait(false);

		CollectionAssert.AreEqual(utf16.GetPreamble(), result.Take(2).ToArray(), "The file is no longer UTF-16.");
		Assert.AreEqual("## café", utf16.GetString(result, 2, result.Length - 2).TrimEnd());
	}

	[TestMethod]
	[DynamicData(nameof(Commands))]
	public async Task LeavesAFileThatIsNotValidUtf8ByteForByte(string command)
	{
		// "##café" in Windows-1252: 0xE9 is not valid UTF-8 on its own.
		byte[] original = [.. Encoding.ASCII.GetBytes("##caf"), 0xE9, (byte)'\n'];

		byte[] result = await RoundTripAsync(command, original).ConfigureAwait(false);

		CollectionAssert.AreEqual(original, result, "A file that isn't valid UTF-8 was rewritten.");
	}
}
