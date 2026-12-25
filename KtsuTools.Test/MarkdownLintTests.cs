// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using KtsuTools.Markdown;

[TestClass]
public class MarkdownLintTests
{
	[TestMethod]
	public void FormatMarkdownEnsuresFinalNewline()
	{
		string result = MarkdownLint.FormatMarkdown("# Title", configPath: null);
		Assert.IsTrue(result.EndsWith(Environment.NewLine, StringComparison.Ordinal));
	}

	[TestMethod]
	public void FormatMarkdownAddsSpaceAfterHeadingMarker()
	{
		string input = "##Heading" + Environment.NewLine;
		string result = MarkdownLint.FormatMarkdown(input, configPath: null);
		StringAssert.Contains(result, "## Heading");
	}

	[TestMethod]
	public void FormatMarkdownCollapsesConsecutiveBlankLines()
	{
		string input = string.Join(Environment.NewLine, ["Line 1", string.Empty, string.Empty, string.Empty, "Line 2"]);
		string result = MarkdownLint.FormatMarkdown(input, configPath: null);
		Assert.IsFalse(result.Contains(Environment.NewLine + Environment.NewLine + Environment.NewLine, StringComparison.Ordinal),
			"Expected MD012 to collapse 3+ blank lines down to the configured maximum.");
	}

	[TestMethod]
	public void FormatMarkdownTrimsTrailingWhitespace()
	{
		string input = "Line with trailing space   " + Environment.NewLine;
		string result = MarkdownLint.FormatMarkdown(input, configPath: null);
		Assert.IsFalse(result.Contains(" " + Environment.NewLine, StringComparison.Ordinal),
			"Expected trailing whitespace to be removed.");
	}
	[TestMethod]
	[DataRow("```", "```")]
	[DataRow("```csharp", "```")]
	[DataRow("~~~", "~~~")]
	[DataRow("````md", "````")]
	public void FormatMarkdownLeavesFencedCodeUnchanged(string openingFence, string closingFence)
	{
		string input = Lines(
			"# Sample",
			string.Empty,
			openingFence,
			"#!/usr/bin/env python",
			"#include<stdio.h>",
			"#pragma once",
			"#region Setup",
			"def first():",
			"    pass",
			string.Empty,
			string.Empty,
			string.Empty,
			"def second():",
			"    pass",
			"/**",
			" * Doc comment",
			" + not a list",
			" */",
			"-old  ",
			"+new\t",
			"keep three   ",
			closingFence);

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownKeepsShorterFenceInsideLongerFence()
	{
		string input = Lines(
			"````md",
			"```",
			"#include<stdio.h>",
			"```",
			"#pragma once",
			"````");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownResumesFixingAfterAFenceCloses()
	{
		string input = Lines(
			"```",
			"#include<stdio.h>",
			"```",
			"##Heading",
			"* item");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(Lines("```", "#include<stdio.h>", "```", "## Heading", "* item"), result);
	}

	[TestMethod]
	[DataRow("* * *")]
	[DataRow("- - -")]
	[DataRow("_ _ _")]
	[DataRow("***")]
	public void FormatMarkdownPreservesThematicBreaks(string thematicBreak)
	{
		string input = Lines("Above", string.Empty, thematicBreak, string.Empty, "Below");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownKeepsATwoSpaceHardLineBreakWithNoConfig()
	{
		string input = Lines("Line one  ", "Line two");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownTrimsTrailingSpacesThatAreNotAHardLineBreak()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("One space ", "Three spaces   ", "Tab\t"), configPath: null);

		Assert.AreEqual(Lines("One space", "Three spaces", "Tab"), result);
	}

	[TestMethod]
	[DataRow("{ \"MD009\": { \"br_spaces\": 3 } }", "Line one   ", "Line one   ")]
	[DataRow("{ \"MD009\": { \"br_spaces\": 3 } }", "Line one  ", "Line one")]
	[DataRow("{ \"MD009\": { \"br_spaces\": 1 } }", "Line one ", "Line one")]
	[DataRow("{ \"MD009\": { \"br_spaces\": 0 } }", "Line one  ", "Line one")]
	[DataRow("{ \"MD009\": { \"strict\": false } }", "Line one  ", "Line one  ")]
	public void FormatMarkdownHonoursAConfiguredHardLineBreakWidth(string config, string line, string expected)
	{
		string configPath = Path.Join(Path.GetTempPath(), $"ktsu_mdlint_{Guid.NewGuid():N}.json");
		File.WriteAllText(configPath, config);
		try
		{
			string result = MarkdownLint.FormatMarkdown(Lines(line, "Line two"), configPath);

			Assert.AreEqual(Lines(expected, "Line two"), result);
		}
		finally
		{
			File.Delete(configPath);
		}
	}

	[TestMethod]
	[DataRow("1. ", "   ")]
	[DataRow("10. ", "    ")]
	[DataRow("1) ", "   ")]
	public void FormatMarkdownKeepsABulletNestedUnderAnOrderedItemInsideIt(string orderedMarker, string contentIndent)
	{
		string input = Lines(
			$"{orderedMarker}first",
			$"{contentIndent}- nested",
			$"{contentIndent}  - deeper",
			string.Empty,
			$"{contentIndent}- after a blank line",
			"2. second");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownStillNormalizesAnOrderedItemsBulletMarker()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("- top", string.Empty, "Text", string.Empty, "1. first", "   * nested"), configPath: null);

		Assert.AreEqual(Lines("- top", string.Empty, "Text", string.Empty, "1. first", "   - nested"), result);
	}

	[TestMethod]
	public void FormatMarkdownReindentsABulletListAfterAnOrderedListEnds()
	{
		string input = Lines(
			"1. first",
			string.Empty,
			"Paragraph",
			string.Empty,
			"- top",
			"   - nested");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(Lines("1. first", string.Empty, "Paragraph", string.Empty, "- top", "  - nested"), result);
	}

	[TestMethod]
	public void FormatMarkdownReindentsBulletsNestedOnlyUnderBullets()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("- top", "   - nested", "     - deeper"), configPath: null);

		Assert.AreEqual(Lines("- top", "  - nested", "    - deeper"), result);
	}

	[TestMethod]
	public void FormatMarkdownKeepsTheNestingOfTabIndentedBullets()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("- parent", "\t- child", "\t\t- grandchild", "- sibling"), configPath: null);

		Assert.AreEqual(Lines("- parent", "  - child", "    - grandchild", "- sibling"), result);
	}

	[TestMethod]
	public void FormatMarkdownKeepsTheNestingOfBulletsIndentedLessThanTheConfiguredIndent()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD007\": { \"indent\": 4 } }");

		string result = MarkdownLint.FormatMarkdown(Lines("- parent", "  - child", "    - grandchild"), configPath);

		Assert.AreEqual(Lines("- parent", "    - child", "        - grandchild"), result);
	}

	[TestMethod]
	[DataRow("asterisk")]
	[DataRow("plus")]
	public void FormatMarkdownLeavesYamlFrontMatterUnchanged(string style)
	{
		string configPath = WriteConfig(".markdownlint.json", $"{{ \"MD004\": {{ \"style\": \"{style}\" }} }}");
		string frontMatter = Lines("---", "title: Notes", "#comment: kept", "tags:", "  - alpha", "  - beta", string.Empty, string.Empty, "summary: ends with spaces   ", "---");

		string result = MarkdownLint.FormatMarkdown(frontMatter + Lines("# Notes", string.Empty, "- item"), configPath);

		char marker = style == "plus" ? '+' : '*';
		Assert.AreEqual(frontMatter + Lines("# Notes", string.Empty, $"{marker} item"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesTomlFrontMatterUnchanged()
	{
		string frontMatter = Lines("+++", "title = \"Notes\"", "#comment = true", string.Empty, string.Empty, "+++");

		string result = MarkdownLint.FormatMarkdown(frontMatter + Lines("#Notes"), configPath: null);

		Assert.AreEqual(frontMatter + Lines("# Notes"), result);
	}

	[TestMethod]
	public void FormatMarkdownTreatsAnUnclosedLeadingRuleAsMarkdown()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("---", string.Empty, string.Empty, "#Heading", "* item"), configPath: null);

		Assert.AreEqual(Lines("---", string.Empty, "# Heading", "* item"), result);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("{ \"MD004\": { \"style\": \"consistent\" } }")]
	[DataRow("{ \"MD004\": true }")]
	public void FormatMarkdownLeavesAConsistentAsteriskListUnchanged(string? config)
	{
		string input = Lines("* one", "* two", "  * nested");
		string? configPath = config is null ? null : WriteConfig(".markdownlint.json", config);

		string result = MarkdownLint.FormatMarkdown(input, configPath);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("{ \"MD004\": { \"style\": \"consistent\" } }")]
	public void FormatMarkdownMakesBulletsMatchTheDocumentsFirstMarker(string? config)
	{
		string? configPath = config is null ? null : WriteConfig(".markdownlint.json", config);

		string result = MarkdownLint.FormatMarkdown(Lines("+ one", "* two", "  - nested", string.Empty, "Text", string.Empty, "- three"), configPath);

		Assert.AreEqual(Lines("+ one", "+ two", "  + nested", string.Empty, "Text", string.Empty, "+ three"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesAValidSublistDocumentUnchanged()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": { \"style\": \"sublist\" } }");
		string input = Lines("* one", "  + nested", "    - deeper", "  + nested two", "* two");

		string result = MarkdownLint.FormatMarkdown(input, configPath);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownAlternatesSublistMarkersByNestingLevel()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": { \"style\": \"sublist\" } }");

		string result = MarkdownLint.FormatMarkdown(Lines("* one", "  * nested", "    * deeper", "  - nested two", "- two"), configPath);

		Assert.AreEqual(Lines("* one", "  - nested", "    * deeper", "  - nested two", "* two"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesASublistUnderAnOrderedItemUnchangedWhenItDiffersFromItsParentLevel()
	{
		// markdownlint counts the ordered item as a nesting level, so "- a" is at level 1 and only
		// has to differ from level 0's "*".
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": { \"style\": \"sublist\" } }");
		string input = Lines("* x", string.Empty, "1. one", "   - a");

		string result = MarkdownLint.FormatMarkdown(input, configPath);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownCountsAnOrderedItemAsASublistNestingLevel()
	{
		// "- a" sits at level 1 under "1. one" and repeats level 0's "-", so it moves on to "+",
		// the marker markdownlint's own fix picks.
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": { \"style\": \"sublist\" } }");

		string result = MarkdownLint.FormatMarkdown(Lines("- x", string.Empty, "1. one", "   - a"), configPath);

		Assert.AreEqual(Lines("- x", string.Empty, "1. one", "   + a"), result);
	}

	[TestMethod]
	[DataRow('-', '+')]
	[DataRow('+', '*')]
	[DataRow('*', '-')]
	public void FormatMarkdownMovesARepeatedSublistMarkerOnAsMarkdownlintDoes(char parent, char expected)
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": { \"style\": \"sublist\" } }");

		string result = MarkdownLint.FormatMarkdown(Lines($"{parent} one", $"  {parent} nested"), configPath);

		Assert.AreEqual(Lines($"{parent} one", $"  {expected} nested"), result);
	}

	[TestMethod]
	[DataRow("dash", '-')]
	[DataRow("asterisk", '*')]
	[DataRow("plus", '+')]
	public void FormatMarkdownAppliesAFixedMarkerStyle(string style, char marker)
	{
		string configPath = WriteConfig(".markdownlint.json", $"{{ \"MD004\": {{ \"style\": \"{style}\" }} }}");

		string result = MarkdownLint.FormatMarkdown(Lines("* one", "+ two", "  - nested"), configPath);

		Assert.AreEqual(Lines($"{marker} one", $"{marker} two", $"  {marker} nested"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesIndentedCodeUnchanged()
	{
		string input = Lines(
			"Paragraph",
			string.Empty,
			"    #include <stdio.h>",
			"    #!/bin/sh",
			"    #region Foo",
			"\t#pragma once",
			"     ##  Indented five",
			string.Empty,
			"Text");

		string result = MarkdownLint.FormatMarkdown(input, configPath: null);

		Assert.AreEqual(input, result);
	}

	[TestMethod]
	public void FormatMarkdownStillFixesAHeadingIndentedUpToThreeSpaces()
	{
		string result = MarkdownLint.FormatMarkdown(Lines("   ##Heading", " #  Title"), configPath: null);

		Assert.AreEqual(Lines("   ## Heading", " # Title"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesAHashtagAloneWhenMd018IsDisabled()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD018\": false }");

		string result = MarkdownLint.FormatMarkdown(Lines("#tag", string.Empty, "##  Heading"), configPath);

		Assert.AreEqual(Lines("#tag", string.Empty, "## Heading"), result);
	}

	[TestMethod]
	public void FormatMarkdownLeavesMultipleSpacesAloneWhenMd019IsDisabled()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD019\": false }");

		string result = MarkdownLint.FormatMarkdown(Lines("##  Heading", string.Empty, "#Heading"), configPath);

		Assert.AreEqual(Lines("##  Heading", string.Empty, "# Heading"), result);
	}

	[TestMethod]
	public void FormatMarkdownHonoursAJsonConfigWithComments()
	{
		string configPath = WriteConfig(".markdownlint.json", """
			{
				// Keep the asterisk bullets this repository uses
				"MD004": false, // list marker style
				/* block comments are JSONC too */
				"MD012": { "maximum": 1 }
			}
			""");

		string result = MarkdownLint.FormatMarkdown(Lines("* item"), configPath);

		Assert.AreEqual(Lines("* item"), result);
	}

	[TestMethod]
	public void FormatMarkdownHonoursAJsoncConfigWithASchemaUrl()
	{
		string configPath = WriteConfig(".markdownlint.jsonc", """
			{
				"$schema": "https://raw.githubusercontent.com/DavidAnson/markdownlint/main/schema/markdownlint-config-schema.json",
				"MD004": false,
			}
			""");

		string result = MarkdownLint.FormatMarkdown(Lines("* item"), configPath);

		Assert.AreEqual(Lines("* item"), result);
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task FormatMarkdownWarnsWhenItCannotParseTheConfig()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"MD004\": false");

		string output = await ConsoleCapture.CaptureAsync(() =>
		{
			_ = MarkdownLint.FormatMarkdown(Lines("* item"), configPath);
			return Task.CompletedTask;
		}).ConfigureAwait(false);

		StringAssert.Contains(output, "ignoring markdownlint config");
		StringAssert.Contains(output.ReplaceLineEndings(string.Empty), Path.GetFileName(Path.GetDirectoryName(configPath)!));
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task FormatMarkdownWarnsWhenTheConfigIsJsonNull()
	{
		string configPath = WriteConfig(".markdownlint.json", "null");

		string output = await ConsoleCapture.CaptureAsync(() =>
		{
			string result = MarkdownLint.FormatMarkdown(Lines("- one", "* two"), configPath);
			Assert.AreEqual(Lines("- one", "- two"), result);
			return Task.CompletedTask;
		}).ConfigureAwait(false);

		StringAssert.Contains(output.ReplaceLineEndings(string.Empty), "holds null rather than an object.");
	}

	[TestMethod]
	[DoNotParallelize]
	public async Task FormatMarkdownWarnsWhenTheConfigCannotBeRead()
	{
		string configPath = Path.Combine(Path.GetTempPath(), "ktsu-markdownlint-" + Guid.NewGuid().ToString("N"), ".markdownlint.json");

		string output = await ConsoleCapture.CaptureAsync(() =>
		{
			string result = MarkdownLint.FormatMarkdown(Lines("- one", "* two"), configPath);
			Assert.AreEqual(Lines("- one", "- two"), result);
			return Task.CompletedTask;
		}).ConfigureAwait(false);

		StringAssert.Contains(output.ReplaceLineEndings(string.Empty), "ignoring markdownlint config");
	}

	// markdownlint names a rule by ID, alias, any letter case, or a tag that covers it, and the fixer
	// recognised only the exact upper-case ID, so the rest ran the rule anyway (ktsu-dev/KtsuTools#314).
	[TestMethod]
	[DataRow("{ \"no-trailing-spaces\": false }", "MD009")]
	[DataRow("{ \"md009\": false }", "MD009")]
	[DataRow("{ \"whitespace\": false }", "MD009")]
	[DataRow("{ \"NO-TRAILING-SPACES\": false }", "MD009")]
	[DataRow("{ \"no-multiple-blanks\": false }", "MD012")]
	[DataRow("{ \"md012\": false }", "MD012")]
	[DataRow("{ \"whitespace\": false }", "MD012")]
	[DataRow("{ \"blank_lines\": false }", "MD012")]
	[DataRow("{ \"ul-style\": false }", "MD004")]
	[DataRow("{ \"md004\": false }", "MD004")]
	[DataRow("{ \"bullet\": false }", "MD004")]
	[DataRow("{ \"ul\": false }", "MD004")]
	[DataRow("{ \"no-missing-space-atx\": false }", "MD018")]
	[DataRow("{ \"md018\": false }", "MD018")]
	[DataRow("{ \"headings\": false }", "MD018")]
	[DataRow("{ \"atx\": false }", "MD018")]
	[DataRow("{ \"spaces\": false }", "MD018")]
	[DataRow("{ \"no-multiple-space-atx\": false }", "MD019")]
	[DataRow("{ \"md019\": false }", "MD019")]
	[DataRow("{ \"headings\": false }", "MD019")]
	[DataRow("{ \"atx\": false }", "MD019")]
	[DataRow("{ \"spaces\": false }", "MD019")]
	[DataRow("{ \"DEFAULT\": false }", "MD009")]
	public void FormatMarkdownLeavesARuleDisabledByAliasLowercaseIdOrTagAlone(string config, string rule)
	{
		string input = TriggeringInput(rule);

		Assert.AreEqual(input, MarkdownLint.FormatMarkdown(input, WriteConfig(".markdownlint.json", config)),
			$"{config} should turn {rule} off.");
	}

	[TestMethod]
	[DataRow("{ \"whitespace\": false, \"MD009\": true }", "MD009")]
	[DataRow("{ \"MD009\": true, \"whitespace\": false }", "MD009")]
	[DataRow("{ \"default\": false, \"whitespace\": true }", "MD012")]
	[DataRow("{ \"headings\": false, \"no-missing-space-atx\": true }", "MD018")]
	public void FormatMarkdownLetsARulesOwnEntryOverrideItsTagAndATagOverrideTheDefault(string config, string rule)
	{
		string input = TriggeringInput(rule);

		Assert.AreNotEqual(input, MarkdownLint.FormatMarkdown(input, WriteConfig(".markdownlint.json", config)),
			$"{config} should leave {rule} on.");
	}

	[TestMethod]
	[DataRow("{ \"no-multiple-blanks\": { \"maximum\": 2 } }")]
	[DataRow("{ \"md012\": { \"maximum\": 2 } }")]
	public void FormatMarkdownReadsMaximumBlankLinesGivenUnderAnAlias(string config)
	{
		string input = Lines("a", string.Empty, string.Empty, "b");

		Assert.AreEqual(input, MarkdownLint.FormatMarkdown(input, WriteConfig(".markdownlint.json", config)));
	}

	[TestMethod]
	public void FormatMarkdownReadsTheListStyleGivenUnderAnAlias()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"ul-style\": { \"style\": \"asterisk\" } }");

		Assert.AreEqual(Lines("* one", "* two"), MarkdownLint.FormatMarkdown(Lines("- one", "- two"), configPath));
	}

	[TestMethod]
	public void FormatMarkdownReadsTheHardBreakWidthGivenUnderAnAlias()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"no-trailing-spaces\": { \"br_spaces\": 3 } }");

		Assert.AreEqual(Lines("Line one   ", "Line two"), MarkdownLint.FormatMarkdown(Lines("Line one   ", "Line two"), configPath));
	}

	[TestMethod]
	public void FormatMarkdownReadsTheListIndentGivenUnderAnAlias()
	{
		string configPath = WriteConfig(".markdownlint.json", "{ \"ul-indent\": { \"indent\": 4 } }");

		Assert.AreEqual(Lines("- one", "    - two"), MarkdownLint.FormatMarkdown(Lines("- one", "  - two"), configPath));
	}

	private static string TriggeringInput(string rule) => rule switch
	{
		"MD009" => Lines("Line one   ", "Line two"),
		"MD012" => Lines("a", string.Empty, string.Empty, string.Empty, "b"),
		"MD004" => Lines("- one", "* two"),
		"MD018" => Lines("#Heading"),
		"MD019" => Lines("##  Heading"),
		_ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "No triggering input for this rule."),
	};

	private static string WriteConfig(string fileName, string content)
	{
		string directory = Path.Combine(Path.GetTempPath(), "ktsu-markdownlint-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		string configPath = Path.Combine(directory, fileName);
		File.WriteAllText(configPath, content);
		return configPath;
	}

	private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines) + Environment.NewLine;
}
