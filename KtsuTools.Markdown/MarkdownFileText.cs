// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Markdown;

using System.Text;

/// <summary>
/// Reads a markdown file's text together with the encoding it was stored in, and writes text back in
/// that same encoding, byte order mark included (#344).
/// </summary>
/// <remarks>
/// A file with no byte order mark is read as strict UTF-8. One that isn't valid UTF-8, such as a
/// Windows-1252 file, can't be read without guessing its encoding, and decoding it anyway would
/// write U+FFFD over every byte that didn't decode, so such a file is reported as unreadable instead.
/// </remarks>
internal static class MarkdownFileText
{
	/// <summary>
	/// Reads <paramref name="path"/>, or returns <see langword="null"/> when its bytes aren't valid in
	/// the encoding its byte order mark names, or in UTF-8 when it has none.
	/// </summary>
	/// <param name="path">The file to read.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The decoded text and the encoding to write it back in.</returns>
	internal static async Task<(string Text, Encoding Encoding)?> ReadAsync(string path, CancellationToken ct)
	{
		byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
		Encoding encoding = DetectEncoding(bytes);
		int preambleLength = encoding.GetPreamble().Length;

		try
		{
			return (encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength), encoding);
		}
		catch (DecoderFallbackException)
		{
			return null;
		}
	}

	/// <summary>
	/// Writes <paramref name="text"/> to <paramref name="path"/> in <paramref name="encoding"/>,
	/// preceded by its byte order mark when it has one.
	/// </summary>
	/// <param name="path">The file to write.</param>
	/// <param name="text">The text to write.</param>
	/// <param name="encoding">The encoding <see cref="ReadAsync"/> returned for the file.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that completes when the file is written.</returns>
	internal static async Task WriteAsync(string path, string text, Encoding encoding, CancellationToken ct)
	{
		Ensure.NotNull(encoding);
		byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
		await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
	}

	/// <summary>
	/// Picks the encoding a file's byte order mark names, or UTF-8 without one. Each encoding throws
	/// on invalid bytes rather than replacing them.
	/// </summary>
	private static Encoding DetectEncoding(byte[] bytes) => bytes switch
	{
		[0xEF, 0xBB, 0xBF, ..] => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
		[0xFF, 0xFE, 0x00, 0x00, ..] => new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
		[0x00, 0x00, 0xFE, 0xFF, ..] => new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
		[0xFF, 0xFE, ..] => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
		[0xFE, 0xFF, ..] => new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
		_ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
	};
}
