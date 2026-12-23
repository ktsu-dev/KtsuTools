// Copyright (c) 2023-2026 ktsu-dev contributors

namespace KtsuTools.Test;

using DiffPlex.DiffBuilder.Model;
using KtsuTools.Project;

/// <summary>
/// The comparison behind <c>project</c> → Compare Files. Two files that differ only in whitespace
/// are different files, and must not be shown as identical (#347).
/// </summary>
[TestClass]
public class ProjectCompareFilesTests
{
	[TestMethod]
	public void TrailingWhitespaceIsADifference()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("a = 1\nb = 2\n", "a = 1   \nb = 2\n");

		Assert.AreNotEqual(ChangeType.Unchanged, diff.OldText.Lines[0].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.NewText.Lines[0].Type);
		Assert.AreEqual(ChangeType.Unchanged, diff.OldText.Lines[1].Type);
	}

	[TestMethod]
	public void IndentationIsADifference()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("key:\n  child: 1\n", "key:\n    child: 1\n");

		Assert.AreEqual(ChangeType.Unchanged, diff.OldText.Lines[0].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.OldText.Lines[1].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, diff.NewText.Lines[1].Type);
	}

	[TestMethod]
	public void IdenticalFilesHaveNoChangedLines()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("a = 1\n", "a = 1\n");

		Assert.IsTrue(diff.OldText.Lines.All(line => line.Type == ChangeType.Unchanged));
		Assert.IsTrue(diff.NewText.Lines.All(line => line.Type == ChangeType.Unchanged));
	}
	[TestMethod]
	public void TheTableHasARowForEveryLineOfAShortComparison()
	{
		SideBySideDiffModel diff = ProjectService.BuildComparison("a = 1\nb = 2\n", "a = 1   \nb = 2\n");

		Spectre.Console.Table table = ProjectService.BuildComparisonTable("a = 1\nb = 2\n", "a = 1   \nb = 2\n", "left.txt", "right.txt");

		Assert.AreEqual(2, table.Columns.Count);
		Assert.AreEqual(Math.Max(diff.OldText.Lines.Count, diff.NewText.Lines.Count), table.Rows.Count);
		Assert.IsNull(table.Caption, "A short comparison shows every line, so it needs no caption.");
	}

	[TestMethod]
	public void TheTableShowsTheFirstHundredLinesAndSaysHowManyThereAre()
	{
		string longFile = string.Concat(Enumerable.Range(1, 150).Select(i => $"line {i}\n"));

		Spectre.Console.Table table = ProjectService.BuildComparisonTable(longFile, longFile + "extra\n", "left.txt", "right.txt");

		Assert.AreEqual(100, table.Rows.Count);
		Assert.IsNotNull(table.Caption);
	}
}
