// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Markdown;

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

using Spectre.Console;

internal static partial class MarkdownLint
{
	private static readonly ConcurrentDictionary<string, string?> ConfigPathCache = new();
	private static readonly ConcurrentDictionary<string, Dictionary<string, JsonElement>> ParsedConfigCache = new();
	private static readonly ConcurrentDictionary<string, byte> WarnedConfigPaths = new();
	private static readonly string[] ConfigFileNames = [".markdownlint.json", ".markdownlint.jsonc"];

	// markdownlint reads both .markdownlint.json and .markdownlint.jsonc as JSONC.
	private static readonly JsonSerializerOptions ConfigJsonOptions = new()
	{
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true,
	};

	internal static string? FindNearestConfigPath(string filePath)
	{
		string? directory = Path.GetDirectoryName(filePath);
		if (string.IsNullOrEmpty(directory))
		{
			return null;
		}

		if (ConfigPathCache.TryGetValue(directory, out string? cached))
		{
			return cached;
		}

		string? currentDir = directory;
		while (!string.IsNullOrEmpty(currentDir))
		{
			foreach (string configFileName in ConfigFileNames)
			{
				string configPath = Path.Combine(currentDir, configFileName);
				if (File.Exists(configPath))
				{
					ConfigPathCache[directory] = configPath;
					return configPath;
				}

				string githubConfigPath = Path.Combine(currentDir, ".github", configFileName);
				if (File.Exists(githubConfigPath))
				{
					ConfigPathCache[directory] = githubConfigPath;
					return githubConfigPath;
				}
			}

			DirectoryInfo? parent = Directory.GetParent(currentDir);
			currentDir = parent?.FullName;
		}

		ConfigPathCache[directory] = null;
		return null;
	}

	internal static bool TryParseMarkdownLintConfig(string configPath, out Dictionary<string, JsonElement>? config)
	{
		if (ParsedConfigCache.TryGetValue(configPath, out config))
		{
			return true;
		}

		try
		{
			string content = File.ReadAllText(configPath);

			config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(content, ConfigJsonOptions);
			if (config is not null)
			{
				ParsedConfigCache[configPath] = config;
				return true;
			}

			WarnConfigIgnored(configPath, "it holds null rather than an object.");
		}
		catch (JsonException ex)
		{
			WarnConfigIgnored(configPath, ex.Message);
		}
		catch (IOException ex)
		{
			WarnConfigIgnored(configPath, ex.Message);
		}

		config = null;
		return false;
	}

	private static void WarnConfigIgnored(string configPath, string reason)
	{
		if (WarnedConfigPaths.TryAdd(configPath, 0))
		{
			AnsiConsole.MarkupLine($"[yellow]Warning: ignoring markdownlint config '{configPath.EscapeMarkup()}', which could not be read: {reason.EscapeMarkup()} Every rule runs with its defaults.[/]");
		}
	}

	internal static string FormatMarkdown(string content, string? configPath)
	{
		Dictionary<string, JsonElement>? config = null;
		if (configPath is not null)
		{
			_ = TryParseMarkdownLintConfig(configPath, out config);
		}

		string result = content;
		result = FixLineEndings(result);
		result = FixConsecutiveBlankLines(result, config);
		result = FixHeadingSpacing(result, config);
		result = FixListMarkers(result, config);
		result = FixTrailingWhitespace(result, config);
		result = EnsureFinalNewline(result);
		return result;
	}

	private static string FixLineEndings(string content) => content.ReplaceLineEndings(Environment.NewLine);

	private static string FixConsecutiveBlankLines(string content, Dictionary<string, JsonElement>? config)
	{
		if (!IsRuleEnabled(config, "MD012"))
		{
			return content;
		}

		int maximum = GetConfigInt(config, "MD012", "maximum", 1);

		string[] lines = content.Split(Environment.NewLine);
		bool[] fenced = FindFencedLines(lines);
		List<string> result = [];
		int consecutiveBlank = 0;

		for (int i = 0; i < lines.Length; i++)
		{
			string line = lines[i];
			if (!fenced[i] && string.IsNullOrWhiteSpace(line))
			{
				consecutiveBlank++;
				if (consecutiveBlank <= maximum)
				{
					result.Add(line);
				}
			}
			else
			{
				consecutiveBlank = 0;
				result.Add(line);
			}
		}

		return string.Join(Environment.NewLine, result);
	}

	private static string FixHeadingSpacing(string content, Dictionary<string, JsonElement>? config)
	{
		// MD018 adds the missing space after the hashes and MD019 collapses several into one, so each
		// rule's config governs only its own half of the fix.
		bool addMissingSpace = IsRuleEnabled(config, "MD018");
		bool collapseSpaces = IsRuleEnabled(config, "MD019");
		if (!addMissingSpace && !collapseSpaces)
		{
			return content;
		}

		string[] lines = content.Split(Environment.NewLine);
		bool[] fenced = FindFencedLines(lines);
		for (int i = 0; i < lines.Length; i++)
		{
			if (!fenced[i])
			{
				lines[i] = NormalizeHeadingLine(lines[i], addMissingSpace, collapseSpaces);
			}
		}

		return string.Join(Environment.NewLine, lines);
	}

	private static string NormalizeHeadingLine(string line, bool addMissingSpace, bool collapseSpaces)
	{
		string trimmed = line.TrimStart();
		if (!trimmed.StartsWith('#'))
		{
			return line;
		}

		// CommonMark allows an ATX heading at most three spaces of indentation. A line indented
		// further, or by a tab, is indented code (or a list item's continuation), where "#include"
		// and "#!/bin/sh" must stay as written.
		string leading = line[..(line.Length - trimmed.Length)];
		if (leading.Length > 3 || leading.Contains('\t', StringComparison.Ordinal))
		{
			return line;
		}

		int hashCount = 0;
		while (hashCount < trimmed.Length && trimmed[hashCount] == '#')
		{
			hashCount++;
		}

		if (hashCount is < 1 or > 6)
		{
			return line;
		}

		string afterHashes = trimmed[hashCount..];
		string rest = afterHashes.TrimStart();
		if (string.IsNullOrEmpty(rest))
		{
			return line;
		}

		int spaces = afterHashes.Length - rest.Length;
		bool fix = spaces == 0 ? addMissingSpace : spaces > 1 && collapseSpaces;
		return fix ? $"{leading}{new string('#', hashCount)} {rest}" : line;
	}

	private static string FixListMarkers(string content, Dictionary<string, JsonElement>? config)
	{
		if (!IsRuleEnabled(config, "MD004"))
		{
			return content;
		}

		ListMarkerStyle markerStyle = new(GetConfigString(config, "MD004", "style", "consistent"));
		int indent = GetConfigInt(config, "MD007", "indent", 2);

		string[] lines = content.Split(Environment.NewLine);
		bool[] fenced = FindFencedLines(lines);
		// The list items enclosing the current line, by their original indentation. MD007 only
		// re-indents a bullet whose enclosing items are all unordered, as markdownlint does: a bullet
		// nested under "1. " must stay indented to that item's content, or it leaves the item.
		List<(int Indent, bool Ordered)> enclosing = [];
		for (int i = 0; i < lines.Length; i++)
		{
			if (!fenced[i])
			{
				lines[i] = FixListMarker(lines[i], markerStyle, indent, enclosing);
			}
		}

		return string.Join(Environment.NewLine, lines);
	}

	/// <summary>
	/// Normalises one line's bullet marker and, when every list item enclosing it is unordered, its
	/// indentation, updating <paramref name="enclosing"/> for the lines that follow.
	/// </summary>
	private static string FixListMarker(string line, ListMarkerStyle markerStyle, int indent, List<(int Indent, bool Ordered)> enclosing)
	{
		string trimmed = line.TrimStart();
		int leadingLength = line.Length - trimmed.Length;
		int leadingSpaces = LeadingColumn(line, leadingLength);
		bool bullet = trimmed.Length > 1 && trimmed[1] == ' ' && (trimmed[0] is '*' or '+' or '-')
			&& !ThematicBreakRegex().IsMatch(line);
		bool ordered = OrderedListItemRegex().IsMatch(trimmed);

		if (!bullet && !ordered)
		{
			// A paragraph or heading at the left margin ends every list; blank and indented
			// continuation lines stay inside the items around them.
			if (trimmed.Length > 0 && leadingSpaces == 0)
			{
				enclosing.Clear();
			}

			return line;
		}

		enclosing.RemoveAll(item => item.Indent >= leadingSpaces);
		bool underOrderedItem = enclosing.Exists(item => item.Ordered);
		// MD004 sublist counts every enclosing list, ordered or not, as markdownlint does: a bullet
		// under "1. " is one level deeper than a bullet at the margin.
		int nesting = enclosing.Count;
		enclosing.Add((leadingSpaces, ordered));

		if (!bullet)
		{
			return line;
		}

		char marker = markerStyle.Resolve(trimmed[0], nesting);
		// The new indent comes from the bullet's nesting level, not from dividing its column by the
		// configured indent: a child indented less than that (one tab, or two spaces under an indent
		// of 4) would otherwise land at column 0 and become its parent's sibling.
		string newIndent = underOrderedItem ? line[..leadingLength] : new(' ', nesting * indent);
		return $"{newIndent}{marker} {trimmed[2..]}";
	}

	/// <summary>
	/// The column the first non-whitespace character of <paramref name="line"/> starts at, with a tab
	/// advancing to the next multiple of 4 as CommonMark specifies.
	/// </summary>
	private static int LeadingColumn(string line, int leadingLength)
	{
		const int TabStop = 4;
		int column = 0;
		for (int i = 0; i < leadingLength; i++)
		{
			column = line[i] == '\t' ? ((column / TabStop) + 1) * TabStop : column + 1;
		}

		return column;
	}

	/// <summary>
	/// Marks every line that belongs to a fenced code block, including the opening and closing fences,
	/// and every line of a leading front-matter block.
	/// </summary>
	/// <remarks>
	/// A fence opens with three or more backticks or tildes and closes on a line holding only the same
	/// character, repeated at least as many times. A fence that never closes runs to the end of the
	/// document, as CommonMark specifies. Code is never rewritten, the same way markdownlint's own
	/// MD004, MD012 and MD018 leave code blocks alone. Front matter is skipped for the same reason
	/// markdownlint skips it: it is YAML, TOML or JSON, and a Markdown fix such as turning <c>- item</c>
	/// into <c>* item</c> makes it invalid.
	/// </remarks>
	private static bool[] FindFencedLines(string[] lines)
	{
		bool[] fenced = new bool[lines.Length];
		char fenceChar = '\0';
		int fenceLength = 0;

		int frontMatterLines = CountFrontMatterLines(lines);
		Array.Fill(fenced, true, 0, frontMatterLines);

		for (int i = frontMatterLines; i < lines.Length; i++)
		{
			string trimmed = lines[i].Trim();

			if (fenceLength == 0)
			{
				int runLength = CountLeadingRun(trimmed);
				if (runLength >= 3 && !(trimmed[0] == '`' && trimmed[runLength..].Contains('`', StringComparison.Ordinal)))
				{
					fenceChar = trimmed[0];
					fenceLength = runLength;
					fenced[i] = true;
				}

				continue;
			}

			fenced[i] = true;
			if (trimmed.Length >= fenceLength && trimmed[0] == fenceChar
				&& CountLeadingRun(trimmed) == trimmed.Length)
			{
				fenceLength = 0;
			}
		}

		return fenced;
	}

	/// <summary>
	/// Counts the lines of the front-matter block the document starts with, delimiters included.
	/// </summary>
	/// <remarks>
	/// Follows markdownlint's own front-matter pattern: YAML between <c>---</c> lines, TOML opened by
	/// <c>+++</c> and closed by <c>+++</c> or <c>...</c>, or JSON between <c>{</c> and <c>}</c>, each
	/// starting on the first line. An opening delimiter with no closing one is not front matter.
	/// </remarks>
	/// <param name="lines">The document's lines.</param>
	/// <returns>The number of lines the block spans, or 0 when the document has none.</returns>
	private static int CountFrontMatterLines(string[] lines)
	{
		if (lines.Length == 0)
		{
			return 0;
		}

		string[] closers = lines[0].TrimEnd() switch
		{
			"---" => ["---"],
			"+++" => ["+++", "..."],
			"{" => ["}"],
			_ => [],
		};

		for (int i = 1; i < lines.Length && closers.Length > 0; i++)
		{
			if (closers.Contains(lines[i].TrimEnd(), StringComparer.Ordinal))
			{
				return i + 1;
			}
		}

		return 0;
	}

	private static int CountLeadingRun(string text)
	{
		if (text.Length == 0 || text[0] is not ('`' or '~'))
		{
			return 0;
		}

		int length = 1;
		while (length < text.Length && text[length] == text[0])
		{
			length++;
		}

		return length;
	}

	/// <summary>
	/// The bullet marker MD004 expects for each list item, following markdownlint's styles.
	/// </summary>
	/// <remarks>
	/// <c>consistent</c>, markdownlint's default, takes the document's first bullet marker.
	/// <c>sublist</c> takes the first marker seen at each nesting level, counting ordered and
	/// unordered lists alike. When that would repeat the parent level's marker it moves on the way
	/// markdownlint's own fix does, <c>-</c> to <c>+</c>, <c>+</c> to <c>*</c>, <c>*</c> to <c>-</c>,
	/// so this fix and <c>markdownlint --fix</c> pick the same marker for the same input. A style
	/// markdownlint does not define is treated as <c>consistent</c>, so it never rewrites a
	/// document into a style nobody configured.
	/// </remarks>
	private sealed class ListMarkerStyle(string style)
	{
		private readonly Dictionary<int, char> markersByNesting = [];
		private char? documentMarker;

		internal char Resolve(char original, int nesting) => style switch
		{
			"asterisk" => '*',
			"plus" => '+',
			"dash" => '-',
			"sublist" => ResolveSublist(original, nesting),
			_ => documentMarker ??= original,
		};

		private char ResolveSublist(char original, int nesting)
		{
			if (!markersByNesting.TryGetValue(nesting, out char marker))
			{
				marker = markersByNesting.TryGetValue(nesting - 1, out char parent) && parent == original
					? NextMarker(original)
					: original;
				markersByNesting[nesting] = marker;
			}

			return marker;
		}

		private static char NextMarker(char marker) => marker switch
		{
			'-' => '+',
			'+' => '*',
			_ => '-',
		};
	}

	private static string GetConfigString(Dictionary<string, JsonElement>? config, string rule, string property, string defaultValue)
	{
		if (FindRuleOptions(config, rule) is JsonElement element && element.TryGetProperty(property, out JsonElement prop))
		{
			return prop.GetString() ?? defaultValue;
		}

		return defaultValue;
	}

	private static int GetConfigInt(Dictionary<string, JsonElement>? config, string rule, string property, int defaultValue)
	{
		if (FindRuleOptions(config, rule) is JsonElement element && element.TryGetProperty(property, out JsonElement prop))
		{
			return prop.GetInt32();
		}

		return defaultValue;
	}

	private static string FixTrailingWhitespace(string content, Dictionary<string, JsonElement>? config)
	{
		if (!IsRuleEnabled(config, "MD009"))
		{
			return content;
		}

		// markdownlint keeps a two-space hard line break unless br_spaces says otherwise, and treats a
		// br_spaces below 2 as "no hard breaks allowed".
		int brSpaces = 2;
		if (FindRuleOptions(config, "MD009") is JsonElement md009
			&& md009.TryGetProperty("br_spaces", out JsonElement brProp) && brProp.ValueKind == JsonValueKind.Number)
		{
			brSpaces = brProp.GetInt32();
		}

		if (brSpaces < 2)
		{
			brSpaces = 0;
		}

		string[] lines = content.Split(Environment.NewLine);
		bool[] fenced = FindFencedLines(lines);
		for (int i = 0; i < lines.Length; i++)
		{
			// Trailing white space is significant in code, such as a diff or a patch.
			if (fenced[i])
			{
				continue;
			}

			string trimmed = lines[i].TrimEnd();
			if (brSpaces > 0)
			{
				int trailingCount = lines[i].Length - trimmed.Length;
				if (trailingCount == brSpaces)
				{
					continue;
				}
			}

			lines[i] = trimmed;
		}

		return string.Join(Environment.NewLine, lines);
	}

	private static string EnsureFinalNewline(string content)
	{
		if (!content.EndsWith(Environment.NewLine, StringComparison.Ordinal))
		{
			content += Environment.NewLine;
		}

		return content;
	}

	/// <summary>
	/// The aliases and tags markdownlint accepts for each rule this fixer implements, besides its ID.
	/// </summary>
	private static readonly Dictionary<string, (string[] Aliases, string[] Tags)> RuleNames = new(StringComparer.OrdinalIgnoreCase)
	{
		["MD004"] = (["ul-style"], ["bullet", "ul"]),
		["MD007"] = (["ul-indent"], ["bullet", "ul", "indentation"]),
		["MD009"] = (["no-trailing-spaces"], ["whitespace"]),
		["MD012"] = (["no-multiple-blanks"], ["whitespace", "blank_lines"]),
		["MD018"] = (["no-missing-space-atx"], ["headings", "atx", "spaces"]),
		["MD019"] = (["no-multiple-space-atx"], ["headings", "atx", "spaces"]),
	};

	/// <summary>
	/// Finds the config entries that govern a rule, matching keys case-insensitively as markdownlint
	/// does: the rule's own entry (its ID or an alias), the entry of a tag that covers it, and
	/// <c>default</c>. Where a config repeats one of these, the later entry wins.
	/// </summary>
	/// <param name="config">The parsed config.</param>
	/// <param name="rule">The rule's ID, such as <c>MD009</c>.</param>
	/// <returns>The entries found, each <see langword="null"/> when the config has none.</returns>
	private static (JsonElement? Rule, JsonElement? Tag, JsonElement? Default) FindRuleEntries(Dictionary<string, JsonElement> config, string rule)
	{
		(string[] aliases, string[] tags) = RuleNames[rule];
		JsonElement? ruleEntry = null;
		JsonElement? tagEntry = null;
		JsonElement? defaultEntry = null;
		foreach ((string key, JsonElement value) in config)
		{
			if (string.Equals(key, rule, StringComparison.OrdinalIgnoreCase) || aliases.Contains(key, StringComparer.OrdinalIgnoreCase))
			{
				ruleEntry = value;
			}
			else if (tags.Contains(key, StringComparer.OrdinalIgnoreCase))
			{
				tagEntry = value;
			}
			else if (string.Equals(key, "default", StringComparison.OrdinalIgnoreCase))
			{
				defaultEntry = value;
			}
		}

		return (ruleEntry, tagEntry, defaultEntry);
	}

	/// <summary>
	/// Finds the options object configured for a rule, under its ID, an alias, or a tag that covers it.
	/// </summary>
	/// <param name="config">The parsed config, or <see langword="null"/> when there is none.</param>
	/// <param name="rule">The rule's ID, such as <c>MD009</c>.</param>
	/// <returns>The options object, or <see langword="null"/> when the rule has none.</returns>
	private static JsonElement? FindRuleOptions(Dictionary<string, JsonElement>? config, string rule)
	{
		if (config is null)
		{
			return null;
		}

		(JsonElement? ruleEntry, JsonElement? tagEntry, _) = FindRuleEntries(config, rule);
		return (ruleEntry ?? tagEntry) is JsonElement entry && entry.ValueKind == JsonValueKind.Object ? entry : null;
	}

	/// <summary>
	/// Whether a rule runs. A rule's own entry, by ID or alias, wins over a tag that covers it, and a
	/// tag wins over <c>default</c> (ktsu-dev/KtsuTools#314).
	/// </summary>
	/// <param name="config">The parsed config, or <see langword="null"/> when there is none.</param>
	/// <param name="ruleName">The rule's ID, such as <c>MD009</c>.</param>
	/// <returns><see langword="false"/> only when the governing entry is <c>false</c>.</returns>
	private static bool IsRuleEnabled(Dictionary<string, JsonElement>? config, string ruleName)
	{
		if (config is null)
		{
			return true;
		}

		(JsonElement? ruleEntry, JsonElement? tagEntry, JsonElement? defaultEntry) = FindRuleEntries(config, ruleName);
		return (ruleEntry ?? tagEntry ?? defaultEntry) is not JsonElement entry || entry.ValueKind != JsonValueKind.False;
	}

	[GeneratedRegex(@"^ {0,3}([-*_])( *\1){2,} *$")]
	private static partial Regex ThematicBreakRegex();

	[GeneratedRegex(@"^\d{1,9}[.)]( |$)")]
	private static partial Regex OrderedListItemRegex();
}
